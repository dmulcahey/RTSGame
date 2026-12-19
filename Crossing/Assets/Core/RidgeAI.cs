#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;

namespace Crossing
{
    public sealed partial class Duel
    {
        private readonly RidgeOpponent?[] opponents = new RidgeOpponent?[2];

        private void RidgeThink(DuelView view)
        {
            var opponent = opponents[view.Seat] ??= new RidgeOpponent();
#if CROSSING_PROBE
            Probe.Audit?.Decision(view);
#endif
            // A shared tick runs one plan. An intervening patrol check cannot
            // spend stock, update raid memory or move the planning clock.
            if (view.Config.ReactionTicks != 0 && !view.Config.PlanDue(view.Tick))
                RidgeOpponent.React(view, BotOrder);
            else opponent.Think(view, BotOrder);
            // React and Think may change memory even when no order was issued.
            recording?.Decision(view.Seat);
        }

        // One per solo seat. The only match inputs are the same filtered
        // snapshot and command validator used by a player. No live Unit refs.
        private sealed partial class RidgeOpponent
        {
            private readonly int[] inspected = new int[RidgeLayout.PadCount];
            private readonly bool[] lastOccupied = new bool[RidgeLayout.PadCount];
            private readonly bool[] exhausted = new bool[RidgeLayout.MaxSites];
            private bool advancing;

            // Two distinct reported intruders per producer suffice. Never use
            // a remembered enemy as a target or a reason to keep chasing.
            private struct Watch
            {
                internal int First, Second, Last;
                internal bool Heavy;
            }
            private readonly Dictionary<int, Watch> watches = new Dictionary<int, Watch>();
            private const int AlertRange=16000;
            private Contact? Threatened(DuelView view,Contact[] ours,Contact[] seen)
            {
                Contact? candidate=null;
                int newest=-1;
                if(view.Config.AIMemory==0) { watches.Clear(); return null; }
                // A replacement on the same ground has no inherited sightings.
                if (watches.Count != 0)
                    foreach (var id in watches.Keys.ToArray())
                        if (!ours.Any(c => c.Id == id)) watches.Remove(id);
                foreach(var baseUnit in ours)
                {
                    if(baseUnit.BuildTicks!=0 || !RidgeStanding.Producer(baseUnit.Kind)) continue;
                    watches.TryGetValue(baseUnit.Id, out var watch);
                    if(view.Tick<watch.Last) watch=default;
                    bool present=false;
                    foreach(var enemy in seen)
                    {
                        if(enemy.Health<=0 || !RidgeStanding.Armed(enemy.Kind) || !RidgeStats.Mobile(enemy.Kind) ||
                           CombatGap(enemy,baseUnit)>Squared(AlertRange)) continue;
                        if(!present && view.Tick-watch.Last>view.Config.AIMemory) watch=default;
                        present=true;
                        watch.Last=view.Tick;
                        if(watch.First==0) watch.First=enemy.Id;
                        else if(watch.First!=enemy.Id) watch.Second=enemy.Id;
                        if(enemy.Kind==Hull.Heavy) watch.Heavy=true;
                    }
                    if(!present && view.Tick-watch.Last>=view.Config.AIMemory) watch=default;
                    if (watch.First != 0) watches[baseUnit.Id] = watch;
                    else watches.Remove(baseUnit.Id);
                    if(watch.Second!=0 && watch.Last>newest)
                    {
                        candidate=baseUnit;
                        newest=watch.Last;
                    }
                }
                return candidate;
            }

            // Tactical policy. Do not extend visibility, even when an ally
            // designates a target. A defence may pursue for two seconds past
            // its own sight. Carriers favour jobs within a short local haul.
            private const int ChaseSeconds=FrontierCampus.ReactionSeconds, LocalHaulSeconds=17;
            private static long Squared(long n) => n*n;
            private static long Distance(Contact unit, int x, int y)
            {
                long dx = unit.X - x, dy = unit.Y - y;
                return dx * dx + dy * dy;
            }

            private static long CombatGap(Contact a,Contact b) =>
                a.WorldScale ? RidgeTargeting.Line(a,b).Square : Distance(a,b.X,b.Y);

            private static bool UnderFire(DuelView v,int x,int y,int buffer=0)
            {
                foreach(var c in v.Units)
                {
                    if(c.Seat==v.Seat || c.BuildTicks!=0 || v.Config.Damage(c.Kind)<=0) continue;
                    var shot=RidgeTargeting.PointLine(c,x,y);
                    if(shot.Square<=Squared(v.Config.Reach(c.Kind)+buffer) &&
                        (buffer>0 || v.Layout.FireLine(shot.X,shot.Y,x,y))) return true;
                }
                return false;
            }

            private static bool HomeBank(int seat, int x) =>
                seat == 0 ? x < RidgeLayout.OriginX : x > RidgeLayout.OriginX;

            private static bool HomePatrol(int seat, Contact unit) =>
                unit.Seat == seat && unit.Kind == Hull.Patrol && HomeBank(seat, unit.X) &&
                unit.BoardingId == 0 && unit.EscortId == 0 && unit.Duty == Duty.Off &&
                unit.Detail.Mode == FieldOp.None && unit.Fire == FirePolicy.Free &&
                (unit.State is Work.Idle or Work.Attack ||
                    unit.State == Work.Move && HomeBank(seat, unit.TargetX));

            internal static void React(DuelView view, Func<int, Directive, bool> apply)
            {
                int seat = view.Seat;
                var intruders = Array.FindAll(view.Units, c => c.Seat != seat && HomeBank(seat, c.X) &&
                    RidgeStats.Mobile(c.Kind) && RidgeStanding.Armed(c.Kind) && !RidgeStats.Marine(c.Kind));
                if (intruders.Length == 0) return;
                foreach (var unit in view.Units)
                {
                    if (!HomePatrol(seat, unit)) continue;
                    var foe = Target(unit, intruders, true, view);
                    if (foe != null && unit.AttackId != foe.Id)
                        apply(seat, new Directive(Maneuver.Attack, unit.Id, foe.Id));
                }
            }

            internal void Think(DuelView view, Func<int, Directive, bool> apply)
            {
                int seat = view.Seat;
                Contact[] ours = Array.FindAll(view.Units, c => c.Seat == seat);
                Contact[] seen = Array.FindAll(view.Units, c => c.Seat != seat);
                var threatened=Threatened(view,ours,seen);
                bool free = view.Layout.FreePlacement;
                if (free) ObservePickups(ours);
                if (free) apply = ClearBlockedBays(view,ours,apply);
                bool Available(Contact c) => c.BoardingId == 0 && c.State != Work.Board;
                Contact[] workers = Array.FindAll(ours, c => c.Kind == Hull.Worker && Available(c) &&
                    c.Detail.Mode==FieldOp.None &&
                    c.State != Work.Engineer && c.State != Work.Commission && c.State!=Work.Fell &&
                    !(c.Placement && c.PlannedKind==Hull.Dock) &&
                    !(view.Layout.Frontier && c.RouteHeld && c.NodeId>=0));
                Contact[] scouts = Array.FindAll(ours, c => c.Kind == Hull.Scout && Available(c));
                Contact[] army = Array.FindAll(ours, c => Available(c) && RidgeStats.Mobile(c.Kind) &&
                    !RidgeStats.Marine(c.Kind) && view.Config.Damage(c.Kind) > 0);
                bool OnBank(Contact c) => HomeBank(seat, c.X);
                bool severed = view.Layout.OpenMask == 0;
                bool Across(Contact c, int x) => severed &&
                    (c.X < RidgeLayout.OriginX) != (x < RidgeLayout.OriginX);
                bool Fighting(Contact c) => view.Config.Damage(c.Kind) > 0 && c.BuildTicks == 0;
                bool raid = seen.Any(c => Fighting(c) && (OnBank(c) && !RidgeStats.Marine(c.Kind) || free &&
                    ours.Any(u => RidgeStanding.Producer(u.Kind) && CombatGap(c,u)<=Squared(AlertRange))));
                bool Exposed(int x,int y,int buffer=0)=>UnderFire(view,x,y,buffer);
                bool ReadyWorks(Contact c) => c.BuildTicks == 0 && RidgeStanding.Producer(c.Kind);
                void Prioritise(int category)
                {
                    if (view.GridPriority != category) apply(seat, new Directive(Maneuver.Grid, 0, category));
                }
                bool canPowerStudy = view.PowerSupply >= view.Config.StudyPower &&
                    view.ComputeSupply >= view.Config.StudyCompute;
                bool canPowerTower = view.PowerSupply >= view.Config.TowerPower;
                var recruitment = RidgeRecruitment.From(view);
                int workforce = recruitment.LiveWorkers;
                // Only refund an impossible project when its occupied lab is
                // the last source of workers. Any other shortage can recover
                // without destroying paid progress.
                if (view.Research != 0 && !canPowerStudy && workforce == 0 && ours.Count(ReadyWorks) == 1 &&
                    recruitment.Queued == 0 &&
                    apply(seat, new Directive(Maneuver.CancelResearch, view.ResearchSite)))
                {
                    Prioritise(RidgeGrid.Production);
                    return;
                }

                // A targeted evacuation leaves other reservations intact.
                // Keep workers inside until the local doors are out of fire.
                bool DoorsSafe(Contact works, int clearance = 0)
                {
                    int count = free ? RidgeSite.ExitCount : RidgeLayout.SlotCount;
                    for (int i = 0; i < count; ++i)
                    {
                        var exit = free ? new RidgeSite(works).Exit(i) : view.Layout.ExitAt(works.Pad,i);
                        if (free && view.Layout.Blocked(exit.X,exit.Y)) continue;
                        if (Exposed(exit.X, exit.Y, clearance)) return false;
                    }
                    return true;
                }
                foreach (var resident in view.Residents)
                {
                    if (resident.Leaving) continue;
                    var host = Array.Find(ours, c => c.Id == resident.Host);
                    if (host != null && host.Kind!=Hull.Ferry && !host.HoldPost && !Exposed(host.X, host.Y) &&
                        DoorsSafe(host, view.Config.Speed(resident.Kind, view.Own) * ChaseSeconds))
                        apply(seat, new Directive(Maneuver.Evacuate, host.Id, resident.Id));
                }
                if (raid)
                {
                    // Protect one exposed empty crew per decision. The same
                    // snapshot still shows it outside until the next update.
                    foreach (var w in workers)
                    {
                        if (w.Cargo != 0 || w.State is Work.Build or Work.Repair or Work.Salvage ||
                            !Exposed(w.X, w.Y)) continue;
                        var refuge = ours.Where(c => ReadyWorks(c) && !c.HoldPost && !c.Evacuating && !c.BlockedExit &&
                            c.Health * 100 >= c.Maximum * view.Config.EvacPercent &&
                            Distance(w, c.X, c.Y) <= Squared(RidgeAdvance.Sight(view,w.Kind)) &&
                            !Exposed(c.X, c.Y) && DoorsSafe(c) &&
                            view.Residents.Count(r => r.Host == c.Id) + ours.Count(a => a.BoardingId == c.Id) < view.Config.Bunks)
                            .OrderBy(c => Distance(w, c.X, c.Y)).FirstOrDefault();
                        if (refuge == null || !apply(seat, new Directive(Maneuver.Shelter, w.Id, refuge.Id))) continue;
                        workers = Array.FindAll(workers, c => c != w);
                        break;
                    }
                }
                bool OverrunAt(int x, int y)
                {
                    int attackers = seen.Count(c => Fighting(c) && RidgeTargeting.PointLine(c,x,y).Square <=
                        Squared(view.Config.Reach(c.Kind) + view.Config.Speed(c.Kind,view.Rival)*ChaseSeconds));
                    return attackers > 0 && attackers >= army.Count(c => Distance(c,x,y) <= Squared(RidgeAdvance.Sight(view,c.Kind)));
                }
                bool Overrun(int pad)
                {
                    var p = view.Layout.Pad(pad);
                    return OverrunAt(p.X,p.Y);
                }
                bool siege = army.Any(c => c.Kind == Hull.Heavy);
                bool escort = army.Any(c => c.Kind != Hull.Lead);

                int alloy = view.Stock, rare = view.Rare;
                // These are player orders. The same reported availability, sight and
                // Treasury must cover the subsequent construction and training pass.
                var site=view.HomeWorks;
                bool shop=view.Own==Side.FarShore;
                bool hasRack=site.HasNorthernOre(view.Own);
                bool needsCrew=site.Phase==SitePhase.Disabled || hasRack;
                bool Eligible(Contact w) => CampusReport.EmptyWorker(w.Kind,w.Cargo,w.Scrap,w.AmmoPack) &&
                    w.Duty==Duty.Off && w.WorkTicks==0 && !w.RouteHeld && OnBank(w) &&
                    (w.State==Work.Idle || w.State==Work.Gather);

                // Known gun envelopes only. A crew can cross unscouted ground
                // on its own bank. Never consult hidden contacts or parked units.
                bool SafeApproach(Contact w,(int X,int Y) goal)
                {
                    if(view.Layout.Frontier) return FrontierCampus.TryPlan(view,w,goal)!=null;
                    if(!raid) return true;
                    var route=view.Layout.Route(w.X,w.Y,goal.X,goal.Y);
                    return route!=null && FrontierCampus.Safe(view,w.Speed,w.X,w.Y,route);
                }
                bool SendCrew(WorksAction action,int fee,bool localOnly=false)
                {
                    if(alloy<fee) return false;
                    var goal=site.CrewGoal(view.Layout,seat,action);
                    if(Exposed(goal.X,goal.Y)) return false;
                    if(action==WorksAction.Harvest)
                    {
                        var door=site.Door(view.Layout,seat,true);
                        if(Exposed(door.X,door.Y)) return false;
                    }
                    foreach(var w in workers.Where(Eligible)
                        .OrderBy(c=>c.State!=Work.Idle).ThenBy(c=>Distance(c,goal.X,goal.Y)).ThenBy(c=>c.Id))
                    {
                        if(localOnly && Distance(w,goal.X,goal.Y)>Squared(w.Speed*LocalHaulSeconds)) continue;
                        if(!SafeApproach(w,goal) || !apply(seat,new Directive(Maneuver.Found,w.Id,(int)action))) continue;
                        alloy-=fee;
                        workers=Array.FindAll(workers,c=>c!=w);
                        return true;
                    }
                    return false;
                }
                bool ChooseWorks(bool rich)
                {
                    // Commissioning and free relocation share their preview with
                    // the panel. Do not budget a worker twice in this decision.
                    bool SiteOrder(int worker)
                    {
                        if (!CampusReport.TryDestination(view,worker,rich,out int x,out int y) ||
                            Exposed(x,y) || CampusReport.Preview(view,worker,x,y).Length!=0) return false;
                        return apply(seat,new Directive(Maneuver.SiteWorks,worker,x,y));
                    }
                    if (shop) return SiteOrder(0);
                    int price=view.Config.WorksBuildPrice;
                    if (alloy<price) return false;
                    foreach (var worker in workers.Where(Eligible).OrderBy(c=>c.State!=Work.Idle).ThenBy(c=>c.Id))
                    {
                        if (!SiteOrder(worker.Id)) continue;
                        workers=Array.FindAll(workers,c=>c!=worker);
                        alloy-=price;
                        return true;
                    }
                    return false;
                }
                void Commission()
                {
                    if(site.Builder!=0 || site.Busy || site.Phase==SitePhase.None || !ours.Any(ReadyWorks) ||
                        free && site.Pending) return;
                    var cfg=view.Config;
                    if(site.Phase==SitePhase.Disabled)
                    {
                        // A cold wreck has no paid installation to replace. Hold a
                        // repair quote while an empty hand finishes unloading.
                        int fee=site.RecoveryCost(cfg);
                        if(!SendCrew(WorksAction.Rebuild,fee) && !raid && workers.Any(c=>c.Cargo>0 || c.WorkTicks>0))
                            alloy=Math.Max(0,alloy-fee);
                        return;
                    }
                    if(site.Phase!=SitePhase.Cold) return;
                    int defence=cfg.Price(Hull.Tower);
                    if(shop)
                    {
                        // A stopped or disabled crawler can be between anchor bays.
                        if(!free && !site.AtBerth)
                        {
                            bool outer=RidgeMap.BayOuter-site.Radial<=site.Radial-RidgeMap.BayInner;
                            var action=outer?WorksAction.Reverse:WorksAction.TravelOrBuild;
                            apply(seat,new Directive(Maneuver.Found,0,(int)action));
                            return;
                        }
                        // Cold processing holds all receipts. Only a well supplied
                        // defensive opening can cover a depot and a local screen.
                        bool improve=cfg.AIStyle==2 && !raid && workers.Length>=2 &&
                            cfg.WorksPrime>cfg.WorksStock && alloy>=cfg.Price(Hull.Depot)+defence+cfg.Price(Hull.Patrol);
                        if (free)
                        {
                            if (improve && !CampusReport.PrimeAt(view.Layout,site.X,site.Y) && ChooseWorks(true)) return;
                            if (CampusReport.AnchorPreview(view).Length!=0) { ChooseWorks(false); return; }
                        }
                        else if (improve && site.Radial==RidgeMap.BayOuter &&
                            apply(seat,new Directive(Maneuver.Found,0,(int)WorksAction.TravelOrBuild))) return;
                    }
                    else if(!raid && workers.Length>=2)
                    {
                        int demand=view.PowerDemand+cfg.TowerPower+cfg.TrainPower+cfg.StudyPower;
                        int output=view.PowerSupply+cfg.WorksPower;
                        bool brownout=cfg.WorksReserve>cfg.WorksPower;
                        bool useful=cfg.WorksReserve>0 && demand>output-cfg.WorksReserve;
                        if(brownout || (cfg.AIStyle==2 && useful && alloy>=cfg.WorksBuildPrice+defence))
                        {
                            if(free ? ChooseWorks(true) : SendCrew(WorksAction.TravelOrBuild,cfg.WorksBuildPrice)) return;
                        }
                    }
                    apply(seat,new Directive(Maneuver.Found,0,(int)WorksAction.Commission));
                }
                Commission();

                // One worker at a time. Exclude a paid courier and its gun from
                // other decisions before selecting new construction or attacks.
                var courier=workers.FirstOrDefault(c=>c.State==Work.Resupply);
                int serviceGun=courier?.ResupplyId??0;
                if(courier==null && workers.Length>=3)
                {
                    foreach(var gun in army.Where(c=>c.Kind==Hull.Heavy && c.Rounds*2<=view.Config.Magazine)
                        .OrderBy(c=>c.Rounds).ThenBy(c=>c.Id))
                    {
                        if(gun.State==Work.Move || gun.State==Work.Attack)
                        {
                            if(gun.Rounds==0) { apply(seat,new Directive(Maneuver.Stop,gun.Id));serviceGun=gun.Id; }
                            if(serviceGun!=0) break;
                            continue;
                        }
                        var carrier=workers.Where(c=>c.Cargo==0 && c.State!=Work.Build && c.State!=Work.Salvage &&
                            c.State!=Work.Repair && c.WorkTicks==0)
                            .OrderByDescending(c=>c.AmmoPack>0).ThenBy(c=>c.State!=Work.Idle)
                            .ThenBy(c=>Distance(c,gun.X,gun.Y)).FirstOrDefault();
                        if(carrier==null || !apply(seat,new Directive(Maneuver.Resupply,carrier.Id,gun.Id))) continue;
                        if(carrier.AmmoPack==0) alloy=Math.Max(0,alloy-view.Config.PackCost);
                        courier=carrier;
                        serviceGun=gun.Id;
                        break;
                    }
                }
                if(courier!=null) workers=Array.FindAll(workers,c=>c!=courier);
                if(serviceGun>0) army=Array.FindAll(army,c=>c.Id!=serviceGun);
                bool CanPay(Hull kind) => alloy >= view.Config.Price(kind) && rare >= view.Config.RareCost(kind);
                void Spend(Hull kind)
                {
                    alloy -= view.Config.Price(kind);
                    rare -= view.Config.RareCost(kind);
                }

                // Finish an interrupted paid site before buying another one.
                // Preserve incoming loads. A builder can leave an empty ore lane.
                Contact? builder = Array.Find(workers, c => c.State == Work.Build);
                var baseWorks = Array.Find(ours, c => c.Kind == Hull.Base);
                var depot = Array.Find(ours, c => c.Kind == Hull.Depot);
                int yard = free ? -1 : RidgeLayout.Yard(seat), mine = free ? -1 : RidgeLayout.Mine(seat);
                bool Occupied(int pad) => ours.Any(c => c.Pad == pad && !RidgeStats.Mobile(c.Kind));
                bool Operational(int pad) => ours.Any(c => c.Pad == pad && c.Kind == Hull.Depot && c.BuildTicks == 0);
                var unfinished = Array.Find(ours, c => !RidgeStats.Mobile(c.Kind) && c.BuildTicks > 0);
                // A seam seen empty stays empty when vision lapses. An unseen
                // enemy deposit is never a reason to send a harvest convoy.
                for (int i = 0; i < view.Layout.SiteTotal; i++)
                    if (view.Observed(i)) exhausted[i] = view.Remaining[i] == 0;
                // A free survey uses actual receivers, never an inferred building
                // or a privileged opponent start. Old test boards retain pad orders.
                var logistics = free ? new SupplyMap(view, ours, exhausted, OverrunAt, reconsider) : null;
                int home = view.HomePad, homeNode = free ? -1 : RidgeLayout.HomeNode(home);
                int homePost = free ? -1 : RidgeLayout.HomePost(home);
                int reserve = free ? -1 : seat * 3 + 1, mineral = reserve + 1;
                bool ScoutedOre(int id)
                {
                    if (view.Layout.WetNode(id) || view.Remaining[id] <= 0) return false;
                    var node = view.Layout.Site(id);
                    return node.Seat != seat && !RidgeLayout.IsRare(node.Type);
                }
                bool homeOre = !free && !exhausted[homeNode];
                bool inland = !free && !exhausted[mine], reserves = !free && !exhausted[reserve];
                // The new sites share the inland budget. Use only this seat's
                // survey and last confirmed depletion. Preserve opening lanes.
                var extra=free ? Array.Empty<int>() : Enumerable.Range(RidgeLayout.SiteCount,view.Layout.SiteTotal-RidgeLayout.SiteCount)
                    .Where(id=>!view.Layout.WetNode(id) && view.Layout.Site(id).Seat==seat &&
                        view.Remaining[id]>0 && !exhausted[id])
                    .ToArray();
                bool source = logistics?.LocalAlloy ?? (homeOre || inland || reserves ||
                    extra.Any(id=>!RidgeLayout.IsRare(view.Layout.Site(id).Type)));
                var remoteOre = !source ? Enumerable.Range(0, view.Layout.SiteTotal)
                    .Where(ScoutedOre).OrderBy(id => Math.Abs(view.Layout.Site(id).X - RidgeLayout.OriginX))
                    .ToArray() : Array.Empty<int>();
                bool remote = remoteOre.Length != 0;
                bool yardOpen = !free && Operational(yard), frontOpen = !free && Operational(reserve);
                bool holdYard = yardOpen && !Overrun(yard);
                bool holdFront = frontOpen && !Overrun(reserve);
                // The finite northern deposit pays at the works door. Give it
                // a nearby hand, a surplus lane or the last available ore crew.
                if(hasRack && site.Builder==0 && (!raid || view.Layout.Frontier))
                {
                    bool spare=workers.Length>RidgeLayout.SlotCount && alloy<view.Config.Price(Hull.Depot);
                    SendCrew(WorksAction.Harvest,0,source && !spare);
                }
                if (free && view.Layout.Coast is RidgeCoast coast)
                {
                    // One treasury and population ledger. A hired hand or
                    // boarding guard must not get a second order this pass.
                    var embarked=FleetOrders(view,coast,ours,seen,army,apply);
                    if (embarked!=null) army=Array.FindAll(army,c=>c!=embarked);
                    if (ours.Any(ReadyWorks) && workforce>=3 && !raid)
                    {
                        bool dock=RidgeSiting.Count(view,Hull.Dock)>0;
                        bool invest=dock || logistics!.Mills>0 || severed ||
                            alloy>=view.Config.Price(Hull.Depot)+view.Config.Price(Hull.Dock);
                        if (invest)
                        {
                            var hand=BeachWork(view,coast,workers,dock,CanPay(Hull.Dock),apply,out bool paid);
                            if (hand!=null) workers=Array.FindAll(workers,c=>c!=hand);
                            if (paid) Spend(Hull.Dock);
                            else if (!dock && view.Config.BuildingLimit(Hull.Dock)>0 && !CanPay(Hull.Dock) &&
                                workers.Any(c=>c.Cargo>0 || c.NodeId>=0) && logistics!.Mills>0)
                                alloy=Math.Max(0,alloy-view.Config.Price(Hull.Dock));
                            var ship=OrderShip(view,ours,army,recruitment,alloy,rare,apply,out int shipReserve);
                            if (ship.HasValue)
                            {
                                Spend(ship.Value);
                                recruitment.AddJob(ship.Value);
                            }
                            else if(shipReserve>0 && workers.Any(c=>c.Cargo>0 || c.NodeId>=0))
                                alloy=Math.Max(0,alloy-shipReserve);
                        }
                    }
                }
                if (logistics!=null)
                    logistics.FieldOrders(seen,ref workers,ref army,ref scouts,ref alloy,ref recruitment,apply);
                // Only the seat's last observed losses justify diverting a
                // crew. Leave a working economy, a rebuilding HQ and every
                // active job intact. An idle worker on either bank can mend
                // an original span from its own approach.
                bool bridgeRecruit = false;
                if (severed && baseWorks != null && baseWorks.BuildTicks == 0 && unfinished == null &&
                    workers.Length > 0 && !ours.Any(c => c.State == Work.Engineer))
                {
                    int fee = view.Config.BridgePrice(view.Own, false);
                    bool OriginalLost(int i) => (RidgeMap.OriginalPassages & (1 << i)) != 0 &&
                        !view.Passages[i].Open && view.Passages[i].LastSeen >= 0;
                    var lost = Enumerable.Range(0, view.Passages.Length).Where(OriginalLost).ToArray();
                    if (lost.Aggregate(0, (bits, i) => bits | (1 << i)) == RidgeMap.OriginalPassages &&
                        lost.All(i => view.Passages[i].Builder == 0))
                    {
                        bool Free(Contact c) => c.State == Work.Idle && c.Duty == Duty.Off &&
                            c.Cargo == 0 && c.NodeId < 0 && c.WorkTicks == 0;
                        // Repairs still win ties. On free surveys a worker can also
                        // restore a local field deck or lay one where it has sight.
                        // Compare the walk and quoted work, without remote probing.
                        Contact? fitter = null;
                        Directive bridge = default;
                        double best = double.PositiveInfinity;
                        int quoted = 0;
                        foreach (var worker in workers)
                        {
                            if (!Free(worker) || worker.Speed<=0 || Exposed(worker.X,worker.Y)) continue;
                            int bank=RidgeBridgePermit.BankOf(worker.X);
                            for (int i=0; i<view.Passages.Length; i++)
                            {
                                bool field=RidgeBridgePermit.IsField(i);
                                if (field && !free && !view.Layout.Wilds || view.Passages[i].Builder!=0) continue;
                                var quote=RidgeBridgePermit.Preview(view,i);
                                if (alloy<quote.Alloy || !quote.CanSelect(worker)) continue;
                                var point=view.Layout.Approach(i,bank);
                                if (quote.ChooseSite)
                                {
                                    if (free)
                                    {
                                        if (!view.Layout.TryBridgeSite(i,worker.Y,out int y)) continue;
                                        point.Y=y;
                                    }
                                    else
                                    {
                                        var band=view.Layout.BridgeBand(i);
                                        point.Y=Math.Max(band.Min,Math.Min(band.Max,worker.Y));
                                    }
                                }
                                if (Exposed(point.X,point.Y)) continue;
                                if (field && (quote.UnavailableAtBank(worker) ||
                                    !RidgeVision.Current(view,RidgeLayout.OriginX,point.Y) ||
                                    !view.Layout.Clear(worker.X,worker.Y,point.X,point.Y))) continue;
                                var order=quote.ChooseSite ? new Directive(Maneuver.SiteBridge,worker.Id,i,point.Y)
                                                           : new Directive(Maneuver.Engineer,worker.Id,i);
                                if (!RidgeBridgePermit.Allows(view,order)) continue;
                                double walk=Math.Sqrt(Distance(worker,point.X,point.Y));
                                double score=free || view.Layout.Wilds ? walk*Rate/worker.Speed+quote.Ticks : walk;
                                if (score>best || score==best && fitter!=null &&
                                    (i>bridge.X || i==bridge.X && worker.Id>=fitter.Id)) continue;
                                best=score;
                                bridge=order;
                                quoted=quote.Alloy;
                                fitter=worker;
                            }
                        }
                        if (workers.Length>1 && fitter!=null && apply(seat,bridge))
                        {
                            alloy-=quoted;
                            workers=Array.FindAll(workers,c=>c!=fitter);
                        }
                        else if (!raid && (workers.Length == 1 || !workers.Any(Free)))
                        {
                            // Keep the quote available while a paid worker is
                            // queued, including behind another job or blocked.
                            bool pending = ours.Any(c => c.Jobs.Any(j => j.Kind == Hull.Worker && !j.Returning));
                            bridgeRecruit = !pending && alloy >= fee + view.Config.Price(Hull.Worker);
                            if (pending || bridgeRecruit) alloy = Math.Max(0, alloy - fee);
                        }
                    }
                }
                Hull? desired = null;
                if (logistics != null)
                {
                    // Only a visible owner plan or a committed foundation can
                    // tie up this turn. An interrupted job resumes by identity.
                    if (builder == null)
                    {
                        desired = logistics.Plan(workers, threatened, raid, canPowerTower, out var focus);
                        if (desired is Hull role && (focus.Resume != 0 || CanPay(role)))
                        {
                            builder = logistics.Dispatch(role, focus, workers, apply);
                            if (builder != null && focus.Resume == 0) Spend(role);
                            if (builder == null && logistics.CanAssign(workers)) desired = null;
                        }
                    }
                }
                else
                {
                    int need = -1;
                    // A mill returns the inland ore locally. A second works can
                    // contest the richer seam without exposing the entire economy.
                    if (unfinished != null) need = unfinished.Pad;
                    else if (baseWorks == null && !Overrun(home) && (homeOre || !holdYard && !holdFront) &&
                        (depot == null || workers.Length >= 3)) need = home;
                    else if (!Occupied(yard) && !Overrun(yard) && (inland || !exhausted[mine + 1]) &&
                        (workers.Length >= 4 || !homeOre)) need = yard;
                    else if (canPowerTower && !Occupied(yard + 1) && holdYard && (raid || workers.Length >= 7)) need = yard + 1;
                    else if (!Occupied(reserve) && !Overrun(reserve) && (reserves || !exhausted[mineral]) &&
                        (workers.Length >= 8 || !inland && !homeOre)) need = reserve;
                    else if (canPowerTower && !Occupied(mineral) && !Overrun(mineral) && frontOpen && (raid || workers.Length >= 9)) need = mineral;
                    else if (canPowerTower && !Occupied(homePost) && !Overrun(homePost) && baseWorks != null && (raid || workers.Length >= 10)) need = homePost;
                    desired = need >= 0 && RidgeLayout.Allowed(seat, home, need) ? RidgeLayout.Structure(need) : (Hull?)null;
                    if (desired is Hull building && builder == null && (unfinished != null || CanPay(building)))
                    {
                        int pad = need;
                        var goal = view.Layout.Pad(pad);
                        var candidate = workers.Where(c => c.State != Work.Repair && c.State != Work.Salvage &&
                            (c.Cargo == 0 || (baseWorks == null && depot == null)))
                            .OrderBy(c => c.State != Work.Idle && c.State != Work.Move)
                            .ThenBy(c => Distance(c, goal.X, goal.Y))
                            .ThenBy(c => c.Id).FirstOrDefault();
                        if (candidate != null && apply(seat, new Directive(Maneuver.Build, candidate.Id, pad, (int)building)))
                        {
                            builder = candidate;
                            if (unfinished == null) Spend(building);
                        }
                    }
                }

                // One engineer can protect a damaged production site without
                // pulling a laden carrier or the last ore crew off its route.
                var engineer = Array.Find(workers, c => c.State == Work.Repair);
                if (engineer == null && workers.Length >= 3 && alloy >= view.Config.RepairCost)
                {
                    var structure = ours.Where(c => !RidgeStats.Mobile(c.Kind) && c.BuildTicks == 0 &&
                        c.Maximum - c.Health >= Math.Min(view.Config.RepairAmount, c.Maximum / 4))
                        .OrderBy(c => c.Kind == Hull.Tower).ThenBy(c => (double)c.Health / c.Maximum)
                        .FirstOrDefault();
                    if (structure != null)
                    {
                        var helper = workers.Where(c => c != builder && c.State != Work.Salvage && c.Cargo == 0)
                            .OrderBy(c => c.State != Work.Idle && c.State != Work.Move)
                            .ThenBy(c => Distance(c, structure.X, structure.Y)).FirstOrDefault();
                        if (helper != null && apply(seat, new Directive(Maneuver.Repair, helper.Id, structure.Id)))
                            engineer = helper;
                    }
                }
                // Repairs charge on the server's patch cycle, not on assignment.
                // Keep one patch available before considering a new queue item.
                if (engineer != null) alloy = Math.Max(0, alloy - view.Config.RepairCost);

                // Give each occupied lane one owner. A repeated decision must
                // not interrupt a pickup, a delivery or a paid build.
                int[] assigned = new int[view.Layout.SiteTotal];
                foreach (var c in workers)
                    if (c != builder && c != engineer && c.NodeId >= 0) assigned[c.NodeId]++;
                // Keep the outer starting lanes in place. Send the workers
                // closest to the expansion to build and work the north bank.
                if (free) ObserveReturns(ours, view.Tick);
                bool clearedDelivery = false;
                var expansion = logistics?.Forward ?? view.Layout.Expansion(seat);
                foreach (var worker in workers.OrderByDescending(c => Distance(c, expansion.X, expansion.Y)))
                {
                    int oreHands = logistics?.AlloyHands(assigned) ?? (assigned[homeNode] + assigned[reserve] + assigned[mine]);
                    bool rareWorker = free ? worker.NodeId >= 0 && RidgeLayout.IsRare(view.Layout.Site(worker.NodeId).Type)
                        : worker.NodeId == mineral || worker.NodeId == mine + 1;
                    bool restoreOre = oreHands == 0 && source && rareWorker && worker.Cargo == 0;
                    if (worker == builder || worker == engineer || (!restoreOre && worker.State != Work.Idle &&
                        worker.State != Work.Move)) continue;
                    bool Assign(int node, int limit)
                    {
                        if (assigned[node] >= limit || exhausted[node] || view.Remaining[node] <= 0) return false;
                        // A loaded worker can always request a delivery-only trip.
                        if (free && worker.Cargo == 0 && !HasPickup(view.Layout, ours, worker, node, assigned[node]))
                            return false;
                        // The two northern faces share the same set of unload lanes.
                        if (!free && (node == reserve || node == mineral) && worker.NodeId != mineral &&
                            assigned[reserve] + assigned[mineral] >= RidgeLayout.SlotCount) return false;
                        if (!free && (node == mine || node == mine + 1) && worker.NodeId != mine + 1 &&
                            assigned[mine] + assigned[mine + 1] >= RidgeLayout.SlotCount) return false;
                        if (!apply(seat, new Directive(Maneuver.Gather, worker.Id, node))) return false;
                        if (worker.NodeId >= 0) assigned[worker.NodeId]--;
                        assigned[node]++;
                        return true;
                    }

                    if (logistics != null)
                    {
                        if (logistics.Assign(worker, assigned, oreHands, Assign)) continue;
                        // A final load can outlive its source or all five
                        // pickup slots. Let delivery-only duty find a face.
                        if (worker.Cargo>0 && worker.Duty==Duty.Off && worker.AmmoPack==0 &&
                            apply(seat,new Directive(Maneuver.Duty,worker.Id,
                                (int)(worker.CargoKind==0 ? Duty.Alloy : Duty.Rare)))) continue;
                    }
                    else
                    {
                        bool Near(int pad) => Distance(worker, view.Layout.Pad(pad).X, view.Layout.Pad(pad).Y) < Squared(worker.Speed*LocalHaulSeconds);
                        bool Local(int node, int seam) =>
                            (oreHands >= 3 && Assign(seam, assigned[mineral] + assigned[mine + 1] == 0 ? 2 : 1)) ||
                            Assign(node, RidgeLayout.SlotCount);
                        if (holdFront && Near(reserve) && Local(reserve, mineral)) continue;
                        if (holdYard && Near(yard) && Local(mine, mine + 1)) continue;
                        if (homeOre && Near(home) && Assign(homeNode, RidgeLayout.SlotCount)) continue;
                        if (holdYard && Local(mine, mine + 1) || holdFront && Local(reserve, mineral) ||
                            Assign(homeNode, RidgeLayout.SlotCount) || Assign(mine, RidgeLayout.SlotCount) ||
                            Assign(reserve, RidgeLayout.SlotCount)) continue;
                        if(extra.Length>0 && OnBank(worker) && extra
                            .OrderBy(id=>RidgeLayout.IsRare(view.Layout.Site(id).Type) && oreHands==0)
                            .ThenBy(id=>Distance(worker,view.Layout.Site(id).X,view.Layout.Site(id).Y))
                            .Any(id=>Assign(id,RidgeLayout.SlotCount))) continue;
                    }
                    // Only spare, empty crews recover scrap. Require a clear
                    // approach within this worker's own sight, a local receiver
                    // and enough clearance from every visible weapon to cover
                    // the approach. The server arbitrates the actual claim.
                    if (worker.Cargo == 0 && worker.State == Work.Idle && view.Wrecks.Length > 0)
                    {
                        bool recovered = false;
                        foreach (var wreck in view.Wrecks.Where(w=>w.Amount>0).OrderBy(w => Distance(worker, w.X, w.Y)))
                        {
                            long distance = Distance(worker, wreck.X, wreck.Y);
                            if (distance > Squared(RidgeAdvance.Sight(view,worker.Kind)) ||
                                !view.Layout.Clear(worker.X, worker.Y, wreck.X, wreck.Y) ||
                                Exposed(wreck.X, wreck.Y, Math.Max(RepairStand, (int)Math.Ceiling(Math.Sqrt(distance)))) ||
                                !ours.Any(c => ReadyWorks(c) && !Exposed(c.X, c.Y) &&
                                    Distance(c, wreck.X, wreck.Y) <= Squared(RidgeAdvance.Sight(view,c.Kind)) &&
                                    view.Layout.FireLine(c.X, c.Y, wreck.X, wreck.Y))) continue;
                            if (!apply(seat, new Directive(Maneuver.Recover, worker.Id, wreck.Id))) continue;
                            recovered = true;
                            break;
                        }
                        if (recovered) continue;
                    }
                    // Reserve at most one new muster point per report.
                    if (!clearedDelivery && logistics != null)
                        foreach (var waiting in waitingCarriers)
                            if (logistics.ClearDelivery(worker, waiting, apply))
                            {
                                clearedDelivery = true;
                                break;
                            }
                    // Cross only for a scouted seam once local alloy runs dry.
                    if (!free)
                        foreach (int id in remoteOre)
                            if (Assign(id, RidgeLayout.SlotCount)) break;
                }

                // Budget once across all producers. Only add a second job
                // during an actual raid, and never behind a blocked exit.
                // Residents and boarding crews still occupy population and
                // do not need replacing. Only deployed forces can sortie.
                // Staffing forecasts use the next trained worker per site.
                // Every ticket reserves capacity, including later positions.
                int working = workforce + ours.Count(c => c.Queued > 0 && c.Next == Hull.Worker);
                int fielded = recruitment.Live;
                int wanted = logistics?.Wanted ?? (source ? (homeOre ? RidgeLayout.SlotCount : 0) + (inland && (yardOpen || !homeOre) ? RidgeLayout.SlotCount : 0) +
                    (reserves && (frontOpen || !homeOre && !inland) ? RidgeLayout.SlotCount : 0) :
                    (remote ? 2 : 0));
                if(needsCrew) wanted=Math.Max(wanted,1);
                // Small presets must leave room for combatants after replacements.
                wanted = Math.Min(wanted, Math.Max(4, view.Config.Capacity - view.Config.AttackStrength));
                int donor = working == 0 && wanted > 0 ? recruitment.RetrainId : -1;
                if (donor > 0 && ours.Any(c => c.Id == donor && !Available(c))) donor = -1;
                bool emergency = donor > 0;
                bool incoming = workers.Any(c => c.Cargo > 0 && c.CargoKind == 0) ||
                    (logistics?.AlloyHands(assigned) ?? (assigned[homeNode] + assigned[mine] + assigned[reserve])) > 0 ||
                    workers.Any(c => c.NodeId >= 0 && !RidgeLayout.IsRare(view.Layout.Site(c.NodeId).Type));

                // A threatened settlement favors a local defense doctrine.
                // At peace invest in faster freight (FS) or reserve training (CU).
                bool pressure = raid || ours.Any(c => !RidgeStats.Mobile(c.Kind) &&
                    c.BuildTicks == 0 && c.Health * 2 < c.Maximum);
                int doctrine = view.Own == Side.FarShore ? (pressure ? 2 : 1) : (pressure ? 1 : 2);
                int project = view.Doctrine==0 ? doctrine : !view.Siege ? 3 :
                    view.Fit==0 ? (pressure ? RidgeAdvance.Optics : RidgeAdvance.Tools) :
                    view.NetworkReady && !view.NetworkBuilt ? RidgeAdvance.Network : 0;
                int studying = view.ResearchSite;
                bool preparing = false;
                if (canPowerStudy && project>0 && view.Config.Progression && view.Research == 0 && working >= 3 &&
                    view.Delivered >= view.Config.RequiredAlloy(project) &&
                    view.DeliveredRare >= view.Config.RequiredRare(project) &&
                    rare >= view.Config.ProjectRare(project))
                {
                    // Leave the safest mill free for study. Earmark only
                    // resources we can replace. Never buy and study there together.
                    var lab = ours.Where(c => c.Kind == Hull.Depot && c.BuildTicks == 0 && !OverrunAt(c.X,c.Y))
                        .OrderBy(c => c.Queued != 0).ThenBy(c => free ? c != logistics!.Rear : c.Pad != yard).FirstOrDefault();
                    if (lab != null && (!raid || army.Length >= 3))
                    {
                        int fee = view.Config.ProjectAlloy(project);
                        preparing = incoming && (alloy < fee || lab.Queued != 0);
                        if (alloy >= fee && RidgeAdvance.CanStudy(view, lab, project) &&
                            apply(seat, new Directive(Maneuver.Research, lab.Id, project)))
                        {
                            studying = lab.Id;
                            alloy -= fee;
                            rare -= view.Config.ProjectRare(project);
                        }
                    }
                }

                bool needScout = view.Config.Fog && escort && working >= 3 &&
                    !view.Residents.Any(r => r.Kind == Hull.Scout) && !ours.Any(c => c.Kind == Hull.Scout) &&
                    !ours.Any(c => c.Queued > 0 && c.Next == Hull.Scout) &&
                    !seen.Any(c => c.Kind == Hull.Base) && !raid && incoming;
                int specialistSite=0;
                if (logistics!=null && !emergency && !preparing && working>=RidgeLayout.SlotCount &&
                    army.Length>=3 && !recruitment.Full && (desired==null || builder!=null))
                {
                    var role=logistics.Specialist(alloy,rare,studying,raid,incoming,apply,out specialistSite,out preparing);
                    if (role is Hull hired) { Spend(hired); recruitment.AddJob(hired); }
                }
                // Train at the front when possible, keeping home output
                // available under a raid. Heavies need a covering screen.
                foreach (var works in ours.OrderBy(c => logistics?.Priority(c) ??
                    (c.Pad == reserve && holdFront ? 0 : c.Pad == yard && holdYard ? 1 : c.Kind == Hull.Base ? 2 : 3)))
                {
                    if (works.Kind==Hull.Dock || works.Id==specialistSite) continue;
                    recruitment.Plan(alloy, rare, studying);
                    if (!recruitment.Accepting(works, emergency) ||
                        (works.Queued > 0 && (!raid || works.Queued >= 2 || works.QueueTicks == 0))) continue;

                    // From a single worker bootstrap the short home lanes,
                    // then field an escort before sending a builder north.
                    // Rebuild a broken supply line at the surviving works.
                    // A distant incursion must not suppress every replacement.
                    bool localRecovery = raid && !OverrunAt(works.X,works.Y) && army.Length >= 2 &&
                        working < Math.Min(wanted,RidgeLayout.SlotCount * Math.Max(1,logistics?.Mills ?? ((holdYard?1:0)+(holdFront?1:0))));
                    bool recruit = emergency || bridgeRecruit || localRecovery || working < Math.Min(3, wanted) ||
                        (working < wanted && !raid && escort &&
                            (working < 8 || army.Length >= view.Config.AttackStrength - 1));
                    bool save = desired != null && builder == null && unfinished == null &&
                        incoming && working >= 4 && (!raid || army.Length >= 3);
                    if ((save || preparing) && (!recruit || preparing && working >= 3)) continue;

                    Hull product = recruit ? Hull.Worker : Hull.Patrol;
                    if (!recruit && needScout && CanPay(Hull.Scout)) product = Hull.Scout;
                    else if (!recruit && RidgeAdvance.CanTrain(view, works.Kind, Hull.Heavy) &&
                        army.Count(c => c.Kind == Hull.Heavy) * 3 < army.Length &&
                        rare >= view.Config.RareCost(Hull.Heavy) &&
                        (!raid || army.Length >= 3) && (incoming || CanPay(Hull.Heavy)))
                        product = Hull.Heavy;
                    if(!recruit && threatened==works && watches[works.Id].Heavy && CanPay(Hull.Patrol))
                        product=Hull.Patrol;
                    if (product == Hull.Heavy && !CanPay(product) && incoming && (!raid || army.Length >= 5))
                        break; // reserve the quoted purchase, do not spend it on an HQ patrol
                    if (recruitment.Check(works, product, emergency) != Standby.Ready) continue;
                    if (!apply(seat, new Directive(Maneuver.Train, works.Id, (int)product,
                        emergency ? donor : 0))) continue;
                    // An emergency conversion removes the donor immediately.
                    // Resume from a fresh roster at the next decision.
                    if (emergency)
                    {
                        Prioritise(RidgeGrid.Production);
                        return;
                    }
                    Spend(product);
                    if (product == Hull.Worker) { working++; bridgeRecruit = false; }
                    if (product == Hull.Scout) needScout = false;
                    recruitment.AddJob(product);
                }

                // Switch a paid job's allocation without stopping its queue.
                // Defence is useful only with a live target in a tower's arc.
                bool towerContact = canPowerTower && ours.Any(t => t.Kind == Hull.Tower && t.BuildTicks == 0 &&
                    seen.Any(e => free && view.Layout.WorldScale ? RidgeTargeting.Within(view.Layout,t,e,t.Reach) :
                        Distance(t, e.X, e.Y) <= Squared(t.Reach) && view.Layout.FireLine(t.X, t.Y, e.X, e.Y)));
                Prioritise(workforce == 0 && working > 0 ? RidgeGrid.Production :
                    towerContact ? RidgeGrid.Defence :
                    studying > 0 && canPowerStudy ? RidgeGrid.Research : RidgeGrid.Production);

                // Commit a wave by strength, never elapsed time. Losses on the
                // approach do not send the survivors marching back and forth.
                bool producer = baseWorks != null || depot != null;
                // Count armed mobiles, including the lead. In the absence
                // of a siege hull two extra guards fill out the wave.
                int style=view.Config.AIStyle;
                int shift=style==1?-2:style==2?2:0;
                int strength = Math.Max(1,view.Config.AttackStrength + (siege ? 0 : 2)+shift);
                if ((!escort || army.Length <= strength / 2) && incoming) advancing = false;
                if (army.Length >= strength ||
                    fielded >= view.Config.Capacity ||
                    !producer || (!incoming && !CanPay(Hull.Patrol) && !ours.Any(c => c.Queued > 0))) advancing = true;
                Survey(view, seen);
                HashSet<int>? claimed=scouts.Length>1 ? new HashSet<int>() : null;
                foreach (var scout in scouts)
                {
                    if (free && WatchCrossing(view,scout,seen,apply)) continue;
                    int next = Destination(view, scout, claimed);
                    if(next<0) { claimed?.Clear(); next=Destination(view,scout); }
                    if(next<0) continue;
                    claimed?.Add(next);
                    var point = Lookout(view, scout, next, 0);
                    if (!Across(scout, point.X) && (scout.TargetX != point.X || scout.TargetY != point.Y) &&
                        !apply(seat, new Directive(Maneuver.March, scout.Id, point.X, point.Y)) && free)
                        search[next].RetryAfter=view.Tick+view.Config.ThinkTicks;
                }
                int objective = Destination(view, null);
                int reservePad = threatened?.Pad ?? (holdFront ? reserve : holdYard ? yard : home);
                // Keep a screen at the working supply line. A straggler on our
                // bank cannot recall an entire offensive. Prefer nearby guards.
                int localGuardCount = incoming && (raid || army.Length>=strength || threatened!=null)
                    ? Math.Max(0,Math.Min(army.Length/3,(view.Config.AttackStrength+1)/2)+shift) : 0;
                var screenSite = threatened ?? logistics?.Front ?? baseWorks ?? depot;
                bool Screen(Contact u) => u.Kind==Hull.Patrol && (OnBank(u) ||
                    free && screenSite!=null && !OnBank(screenSite));
                if(threatened!=null)
                {
                    int available=army.Count(Screen);
                    localGuardCount=Math.Max(localGuardCount,Math.Min(localGuardCount+2,(available+1)/2));
                }
                var fallback = free ? (X:screenSite?.X ?? expansion.X, Y:screenSite?.Y ?? expansion.Y)
                    : view.Layout.Pad(reservePad);
                var screen = army.Where(Screen)
                    .OrderBy(u=>Distance(u,fallback.X,fallback.Y)).ThenBy(u=>u.Id)
                    .Take(localGuardCount).Select(u=>u.Id).ToArray();
                bool waitForPatrol = view.Config.ReactionTicks != 0 && !view.Config.PatrolDue(view.Tick);
                for (int i = 0; i < army.Length; i++)
                {
                    var unit = army[i];
                    if (unit.Detail.Mode==FieldOp.Sweep) continue;
                    if (free && unit.Kind==Hull.Heavy && DenyCrossing(view,unit,ours,seen,apply)) continue;
                    bool guard = unit.Kind == Hull.Lead && army.Length >= 3 && incoming;
                    bool defend = guard || Array.IndexOf(screen,unit.Id)>=0 || (!advancing && OnBank(unit));
                    // A plan between patrol checks can reposition a guard.
                    // It cannot retarget or cancel its current engagement.
                    bool wait = waitForPatrol && HomePatrol(seat, unit);
                    if (wait && unit.AttackId > 0) continue;
                    var foe = wait ? null : Target(unit, seen, defend, view);
                    if (foe != null)
                    {
                        if (unit.Kind==Hull.Eccentric && TrySweep(view,unit,foe,apply)) continue;
                        if (unit.AttackId != foe.Id)
                            apply(seat, new Directive(Maneuver.Attack, unit.Id, foe.Id));
                        continue;
                    }

                    // A reported industrial target is strictly secondary. Do
                    // not send a weapon there, chase a lost contact or recall
                    // a guard. The host rechecks line, station and ammunition.
                    var rival=view.AwayWorks;
                    if(rival.Health>0 && unit.State==Work.Idle && unit.Fire==FirePolicy.Free &&
                        unit.Duty==Duty.Off && unit.EscortId==0 && !OnBank(unit) &&
                        (unit.Kind!=Hull.Heavy || unit.Rounds>0) && !Exposed(unit.X,unit.Y))
                    {
                        if(RidgeTargeting.WithinWorks(view,unit) &&
                            apply(seat,new Directive(Maneuver.Found,unit.Id,(int)WorksAction.Attack))) continue;
                    }

                    // Form up at both mouths, covering the exposed north haul.
                    // A lead stays near the workshops while replacements exist.
                    var point = !defend ? Lookout(view, unit, objective, i)
                        : free ? GuardPoint(view, unit, guard ? baseWorks ?? screenSite : screenSite, i)
                        : guard ? view.Layout.StartAt(seat, home, 0)
                        : Reserve(view, reservePad, i);
                    if (defend && free && unit.State==Work.Idle && unit.Kind is Hull.Patrol or Hull.Heavy &&
                        unit.TargetX==point.X && unit.TargetY==point.Y && !unit.Detail.Deployed)
                        Operate(view,unit,FieldOp.Deploy,0,apply);
                    if (!Across(unit, point.X) && (unit.TargetX != point.X || unit.TargetY != point.Y))
                        apply(seat, new Directive(Maneuver.March, unit.Id, point.X, point.Y));
                }
            }

            // Every neutral bay has the same public geometry, occupied or not.
            // Remember a building only after a positive sighting. Erase that
            // report only when an observer can see the empty position again.
            internal void Survey(DuelView view, Contact[] seen)
            {
                if (view.Layout.FreePlacement) { ObserveTerrain(view,seen); return; }
                for (int i = 0; i < inspected.Length; i++)
                {
                    if (RidgeLayout.Owner(i) == view.Seat) continue;
                    var p = view.Layout.Pad(i);
                    bool found = seen.Any(c => !RidgeStats.Mobile(c.Kind) && c.X == p.X && c.Y == p.Y);
                    if (!found && !RidgeVision.Current(view,p.X,p.Y)) continue;
                    lastOccupied[i] = found;
                    inspected[i] = view.Tick + 1;
                }
            }

            // Recon checks the least surveyed terrain first, nearest first
            // among unknowns. Combatants investigate observed sites or follow
            // the same sweep if the scout was lost. No opposing start key.
            internal int Destination(DuelView view, Contact? scout,HashSet<int>? claimed=null)
            {
                if (view.Layout.FreePlacement) return ScoutTerrain(scout,claimed);
                int best = -1;
                long shortest = long.MaxValue;
                int oldest = int.MaxValue;
                for (int i = 0; i < inspected.Length; i++)
                {
                    if (RidgeLayout.Owner(i) == view.Seat || claimed?.Contains(i)==true) continue;
                    var p = view.Layout.Pad(i);
                    long distance = scout != null ? Distance(scout, p.X, p.Y)
                        : Math.Abs(p.X - RidgeLayout.OriginX);
                    int age = scout == null && lastOccupied[i] ? -1 : inspected[i];
                    if (age > oldest || age == oldest && distance >= shortest) continue;
                    best = i;
                    shortest = distance;
                    oldest = age;
                }
                return best;
            }

            private static (int X, int Y) Reserve(DuelView view, int pad, int index)
            {
                var p = view.Layout.Pad(pad);
                int x = p.X + (view.Seat == 0 ? 1 : -1) * (9600 + 2100 * (index / 6));
                int y = p.Y + (index % 6 - 2) * 2250;
                return view.Layout.Blocked(x, y) ? view.Layout.Muster(pad, index) : (x, y);
            }

            private (int X, int Y) Lookout(DuelView view, Contact unit, int objective, int index)
            {
                // Public sightlines only. Look from outside a footprint,
                // spread arrivals and use the opposite approach when obstructed.
                if (objective<0) return (unit.X,unit.Y);
                var p = view.Layout.FreePlacement ? search[objective].Point : view.Layout.Pad(objective);
                int dir = view.Seat == 0 ? -1 : 1;
                int sight = RidgeAdvance.Sight(view,unit.Kind);
                int distance = unit.Kind == Hull.Scout ? sight * 4 / 5 : Math.Min(sight - 1000, 5200 + 2150 * (index / 7));
                for (int i = 0; i < 16; i++)
                {
                    // Check the clear centre line first for a lone scout.
                    // End with four close cardinal sightlines for tight bays.
                    int depth = i < 6 ? distance : Math.Min(distance, 4300);
                    int rank = unit.Kind == Hull.Scout ? 3 : index;
                    int offset = i >= 12 ? 0 : ((rank + i / 2) % 7 - 3) * 2150;
                    int x = p.X + (i % 2 == 0 ? dir : -dir) * depth;
                    int y = p.Y + offset;
                    if (i >= 14) (x, y) = (p.X, p.Y + (i == 14 ? depth : -depth));
                    if ((long)depth * depth + (long)offset * offset > (long)sight * sight ||
                        view.Layout.Blocked(x, y) || !view.Layout.FireLine(x, y, p.X, p.Y)) continue;
                    return (x, y);
                }
                if (!view.Layout.FreePlacement) return view.Layout.Berth(1 - view.Seat, index % RidgeLayout.BerthCount);
                if (!view.Layout.Blocked(p.X,p.Y)) return p;
                // A blocked scouting destination is not an empty sighting.
                // Defer this inspection so a different area can be checked.
                search[objective].RetryAfter=view.Tick+view.Config.ThinkTicks;
                return (unit.X,unit.Y);
            }

            private static Contact? Target(Contact unit, Contact[] seen, bool defend, DuelView view)
            {
                int reach = unit.Reach;
                Contact? best = null;
                int bestPriority = int.MaxValue;
                long nearest = long.MaxValue;
                foreach (var enemy in seen)
                {
                    bool local = HomeBank(view.Seat, enemy.X);
                    if (defend && !local && (!view.Layout.FreePlacement ||
                        !view.Units.Any(c=>c.Seat==view.Seat && RidgeStanding.Producer(c.Kind) &&
                            CombatGap(c,enemy)<=Squared(AlertRange)))) continue;
                    bool building = !RidgeStats.Mobile(enemy.Kind);
                    var shot=RidgeTargeting.Line(unit,enemy);
                    long distance = shot.Square;
                    if ((RidgeStats.Marine(enemy.Kind) || enemy.Kind==Hull.Dock) &&
                        (distance>Squared(reach) || !(view.Layout.WorldScale
                            ? view.Layout.FireLine(shot.X,shot.Y,shot.TX,shot.TY)
                            : view.Layout.FireLine(unit.X,unit.Y,enemy.X,enemy.Y)))) continue;
                    if (enemy.Kind == Hull.Scout && distance > (long)reach * reach) continue;
                    if (defend && distance > Squared(RidgeAdvance.Sight(view,unit.Kind)+ChaseSeconds*unit.Speed)) continue;
                    int priority = building && unit.Kind == Hull.Heavy || unit.Kind == Hull.Patrol && enemy.Kind == Hull.Heavy ? 0 :
                        view.Config.Damage(enemy.Kind) > 0 && !building ? 1 : building ? 2 : 3;
                    priority=PriorityTarget(unit,enemy,priority);
                    // Guards can suppress an identified jammer instead of
                    // firing on a closer decoy. Never chase a lost signal.
                    if(unit.Kind==Hull.Patrol && enemy.Kind==Hull.Scout &&
                        view.Units.Any(c=>c.Seat==view.Seat && c.JammerId==enemy.Id)) priority=2;
                    bool canFire = shot.Within(view.Layout,reach);
                    if (canFire) priority -= 4;
                    if (priority > bestPriority || (priority == bestPriority &&
                        (distance > nearest || (distance == nearest && best != null && !WinsTargetTie(enemy,best,canFire))))) continue;
                    best = enemy;
                    bestPriority = priority;
                    nearest = distance;
                }
                return best;
            }
        }
    }
}
