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
            private static bool Operate(DuelView view,Contact actor,FieldOp op,int target,
                Func<int,Directive,bool> apply) =>
                RidgeActions.Need(view,actor,op,target).Length==0 &&
                apply(view.Seat,new Directive(Maneuver.Operate,actor.Id,(int)op,target));

            private static bool TrySweep(DuelView view,Contact actor,Contact enemy,Func<int,Directive,bool> apply)
            {
                if (actor.State==Work.Idle) return Operate(view,actor,FieldOp.Sweep,enemy.Id,apply);
                // Finish the current approach. Reacquire and check the arc
                // again on the next report before ordering an actual pass.
                return actor.State is Work.Move or Work.Attack &&
                    RidgeActions.SweepNeed(new RuleQuery(view),actor,enemy.Id).Length==0 &&
                    apply(view.Seat,new Directive(Maneuver.Stop,actor.Id));
            }

            private static bool OnDeck(Contact actor,RidgeMap map,int span) =>
                RidgeStats.Mobile(actor.Kind) && !RidgeStats.Marine(actor.Kind) &&
                map.OnFailedSection(span,actor.X,actor.Y);

            // Spot a used field deck from safety. An expired sighting is
            // never grounds for keeping a scout, or firing, at that site.
            private static bool WatchCrossing(Decision plan,Contact scout,Contact[] seen,
                Func<int,Directive,bool> apply)
            {
                var view=plan.View;
                var map=view.Layout;
                for (int i=0;i<view.Passages.Length;i++)
                {
                    if (!RidgeBridgePermit.IsField(i) || !map.Open(i) || !view.Passages[i].Seen ||
                        Distance(scout,map.SpanX(i),map.SpanY(i))>Squared(RidgeTactics.Sight(view,scout,map.SpanX(i),map.SpanY(i))) ||
                        !map.FireLine(scout.X,scout.Y,map.SpanX(i),map.SpanY(i)) ||
                        !seen.Any(c=>OnDeck(c,map,i))) continue;
                    // Exposure is independent of the crossing. Check it
                    // once, only when the scout could take a watch.
                    if (plan.UnderFire(scout.X,scout.Y)) break;
                    if (scout.Detail.Deployed) return true;
                    if (scout.State==Work.Move) return apply(view.Seat,new Directive(Maneuver.Stop,scout.Id));
                    return Operate(view,scout,FieldOp.Service,0,apply);
                }
                return scout.Detail.Deployed && Operate(view,scout,FieldOp.StandDown,0,apply);
            }

            private static bool DenyCrossing(DuelView view,Contact gun,Contact[] seen,
                Func<int,Directive,bool> apply)
            {
                if (gun.Rounds==0 || seen.Length<2) return false;
                var map=view.Layout;
                for (int i=0;i<view.Passages.Length;i++)
                {
                    if (!RidgeBridgePermit.IsField(i) || !map.Open(i) ||
                        !RidgeTargeting.GunRange(view,gun).Within(view.Config,map,gun.X,gun.Y,
                            new RidgeShotLine(gun.X,gun.Y,map.SpanX(i),map.SpanY(i))) ||
                        !RidgeBridgePermit.Target(view,i) || view.Units.Any(c=>!view.Hostile(c.Seat) && OnDeck(c,map,i)) ||
                        seen.Count(c=>OnDeck(c,map,i))<2) continue;
                    return gun.State==Work.Breach && gun.Span==i ||
                        apply(view.Seat,new Directive(Maneuver.Breach,gun.Id,i));
                }
                return false;
            }

            // A stationary rig can be quoted the same remote stand several
            // times in one plan, then again at the next inspection. Cache only
            // the static route answer, per seat and observed terrain. Never
            // retain contacts, reservations, sight, threat or permit results.
            // One front and rig pose bound the keys to the surveyed proposals.
            private sealed class BridgeAccess
            {
                private WeakReference<RidgeMap>? terrain;
                private (Hull Kind,int X,int Y,int Heading,int Front) origin;
                private readonly Dictionary<(int X,int Y),bool> reached=new();

                internal bool Reaches(RidgeMap map,Contact rig,int front,int x,int y)
                {
                    var pose=(rig.Kind,rig.X,rig.Y,rig.Heading,front);
                    if(pose!=origin || terrain==null || !terrain.TryGetTarget(out var prior) || prior!=map)
                    {
                        origin=pose;
                        if(terrain==null) terrain=new WeakReference<RidgeMap>(map);
                        else terrain.SetTarget(map);
                        reached.Clear();
                    }
                    if(!reached.TryGetValue((x,y),out var open))
                        reached[(x,y)]=open=RidgeConvoy.Plan(map,rig.Kind,rig.X,rig.Y,x,y,heading:rig.Heading)!=null;
                    return open;
                }
            }

            private readonly BridgeAccess bridgeAccess=new();

            // Unbuilt span slots can all quote the same physical bank.
            // A fitting stand for the reel says nothing about its surveyor's
            // way there. Check the actual hull before interrupting a haul.
            // The map retains only exact static misses. Reconsider live
            // refusals, changed ground and other stands on the next report.
            internal static bool SendSurveyor(DuelView view,Contact hand,int x,int y,
                ref HashSet<(int Id,int X,int Y)>? checkedStands,Func<int,Directive,bool> apply)
            {
                checkedStands??=new();
                if((x,y)!=(hand.X,hand.Y))
                {
                    if(!checkedStands.Add((hand.Id,x,y))) return false;
                    var map=BridgeTravel(view,hand);
                    int heading=RidgeConvoy.Bearing(hand.FaceX,hand.FaceY);
                    if(map.PickupApproach(null,hand.Kind,hand.X,hand.Y,x,y,heading)==null) return false;
                    if(hand.State==Work.Idle)
                        return apply(view.Seat,new Directive(Maneuver.March,hand.Id,x,y));
                }
                if(!checkedStands.Add((hand.Id,hand.X,hand.Y))) return false;
                return hand.State==Work.Gather ? apply(view.Seat,new Directive(Maneuver.Stop,hand.Id)) :
                    Operate(view,hand,FieldOp.Survey,0,apply);
            }

            private sealed partial class SupplyMap
            {
                private bool Crossing(BridgeAccess routes,Contact rig,ref int alloy,out Contact? surveyor,Func<int,Directive,bool> apply)
                {
                    surveyor=null;
                    if (!view.Layout.FreePlacement || Front==null || view.Config.OuterLimit==0 ||
                        ours.Any(c=>c.State==Work.Engineer)) return false;
                    var map=view.Layout;
                    int bank=rig.X<map.MainCourse(rig.Y) ? 0 : 1;
                    if (!HomeBank(map,bank,Front.X,Front.Y)) return false;
                    // A single open flanking route is enough. Prefer restoring
                    // known foundations. The public map supplies the candidate
                    // geography, current sightings can veto either landing.
                    var spans=Enumerable.Range(0,view.Passages.Length).Where(RidgeBridgePermit.IsField);
                    if (spans.Any(i=>view.Passages[i].Open && view.Passages[i].Warning<=0)) return false;
                    var travel=BridgeTravel(view,rig);
                    HashSet<(int Id,int X,int Y)>? checkedStands=null;
                    foreach (int i in spans.OrderByDescending(i=>view.Passages[i].Built))
                    {
                        var permit=RidgeBridgePermit.Preview(view,i);
                        if (permit.Assigned || permit.LimitReached || map.Open(i)) continue;
                        int x=map.BridgeAnchor(i,bank).X;
                        int y=0,west=0,east=0;
                        (int X,int Y) stand=default;
                        bool accessible=false;
                        // A built field span is locked to both surveyed shoes.
                        // Reusing its midpoint would send a rig or surveyor
                        // to a different latitude on an oblique crossing.
                        int proposals=permit.ChooseSite ? 5 : 1;
                        for(int offset=0;offset<proposals && !accessible;offset++)
                        {
                            int preference=Front.Y+(offset%2==0 ? 1 : -1)*((offset+1)/2)*view.Config.ScanRadius;
                            if (!map.TryBridgeSite(i,preference,out int candidate)) continue;
                            west=permit.ChooseSite ? candidate : map.SpanNearY(i);
                            east=permit.ChooseSite ? candidate : map.SpanFarY(i);
                            if(plan.UnderFire(map.BridgeAnchor(i,0).X,west) ||
                                plan.UnderFire(map.BridgeAnchor(i,1).X,east)) continue;
                            y=bank==0 ? west : east;
                            for(int face=0;face<RidgeBridgePermit.BridgeFaces;face++)
                            {
                                stand=RidgeBridgePermit.BridgeFace(map,i,bank,west,east,rig.Kind,face);
                                if(!routes.Reaches(travel,rig,Front.Y,stand.X,stand.Y)) continue;
                                accessible=!plan.UnderFire(stand.X,stand.Y);
                                break;
                            }
                        }
                        if (!accessible) continue;
                        if (rig.Kind==Hull.Cradle && !rig.Detail.Fitted)
                        {
                            var hall=ours.FirstOrDefault(c=>c.Kind==Hull.Hall && c.BuildTicks==0);
                            if (hall==null) return false;
                            return Operate(view,rig,FieldOp.BridgeKit,hall.Id,apply) ||
                                Approach(rig,ReportedSite(view,hall),apply);
                        }
                        if (rig.Kind==Hull.Shuttle && !RidgeBridgePermit.SurveyPair(map,i,bank,west,east,view,
                            (v,a,b)=>RidgeActions.Surveyed(v,a,b)))
                        {
                            if (!view.HomeWorks.Online) return false;
                            if (ours.Any(c=>c.Kind==Hull.Thimble && (c.Detail.Mode==FieldOp.Survey ||
                                c.State==Work.Move && c.Detail.Mode==FieldOp.None &&
                                Squared(c.TargetX-x)+Squared(c.TargetY-y)<=Squared(view.Config.ScanRadius)))) return true;
                            foreach (var hand in ours.Where(c=>c.Kind==Hull.Thimble && c.Detail.Mode==FieldOp.None &&
                                c.State is Work.Idle or Work.Gather && c.BoardingId==0 && c.Cargo==0 &&
                                RidgeBridgePermit.BankOf(map,i,c.X,c.Y)==bank).OrderBy(c=>c.State!=Work.Idle).ThenBy(c=>Distance(c,x,y)))
                            {
                                int px=RidgeBridgePermit.BridgeFace(map,i,bank,west,east,hand.Kind,0).X;
                                // Leave the reel's full turning circle free.
                                // A survey may be taken alongside the stand.
                                int gap=view.Layout.Scale.Radius(hand.Kind)+view.Layout.Scale.Radius(rig.Kind)+Clearance;
                                if (Distance(hand,x,y)<=Squared(view.Config.ScanRadius) &&
                                    Distance(hand,stand.X,stand.Y)>=Squared(gap) &&
                                    SendSurveyor(view,hand,hand.X,hand.Y,ref checkedStands,apply))
                                { surveyor=hand; return true; }
                                for (int sign=-1;sign<=1;sign+=2)
                                {
                                    int py=stand.Y+sign*gap;
                                    if (Squared(px-x)+Squared(py-y)>Squared(view.Config.ScanRadius) ||
                                        plan.UnderFire(px,py) || !RidgeConvoy.Fits(map,hand.Kind,px,py)) continue;
                                    if (SendSurveyor(view,hand,px,py,ref checkedStands,apply))
                                    { surveyor=hand; return true; }
                                }
                            }
                            continue;
                        }
                        var order=permit.ChooseSite ? new Directive(Maneuver.SiteBridge,rig.Id,i,y) :
                            new Directive(Maneuver.Engineer,rig.Id,i);
                        if (alloy<permit.Alloy) return true;
                        if (permit.UnavailableAtBank(rig) ||
                            !RidgeBridgePermit.Allows(view,order)) continue;
                        if (apply(view.Seat,order)) { alloy-=permit.Alloy; return true; }
                    }
                    return false;
                }

                private HashSet<int>? patients;
                private bool FreeForDuty(Contact actor) => patients?.Contains(actor.Id)!=true;
                private bool Treat(Contact provider,FieldOp action,Contact patient,Func<int,Directive,bool> apply)
                {
                    if (!FreeForDuty(patient) || !Operate(view,provider,action,patient.Id,apply)) return false;
                    (patients??=new()).Add(patient.Id);
                    return true;
                }

                // Use the commander's own report and ordinary orders. A
                // human, allied unit, busy crew or hostile can still deny the
                // site. Do not push a body, expose an enemy or waive the cost.
                private HashSet<int>? YieldSites(Func<int,Directive,bool> apply)
                {
                    HashSet<int>? moved=null;
                    foreach(var hand in ours)
                    {
                        if(!hand.Placement || hand.FoundationId!=0 || !hand.RouteHeld) continue;
                        var site=RidgeSiting.Site(view.Layout,0,view.Seat,hand.PlannedKind,
                            hand.PlannedX,hand.PlannedY,hand.PlannedHeading,view.BankOf(view.Seat));
                        GuardBerths? berths=null;
                        foreach(var c in ours)
                        {
                            if(c.State!=Work.Idle || !RidgeStats.Mobile(c.Kind) || RidgeStats.Marine(c.Kind) ||
                                c.Kind is Hull.Mover or Hull.Procession || c.BoardingId!=0 || c.HoldPost ||
                                c.Flags!=OrderFlags.None || c.OrderInputs.Length!=0 || c.Duty!=Duty.Off ||
                                c.Cargo!=0 || c.Scrap!=0 || c.AmmoPack!=0 || c.EscortId!=0 || c.RouteHeld ||
                                c.FiringAt>0 || c.AttackId>0 || c.Detail.Mode is not (FieldOp.None or FieldOp.Deploy) ||
                                !FreeForDuty(c) || moved?.Contains(c.Id)==true ||
                                !BlocksFoundation(site,view.Own,c.Kind,c.X,c.Y,c.Heading)) continue;
                            berths??=new GuardBerths(view,true);
                            if(berths.YieldSite(c,site,apply)) (moved??=new()).Add(c.Id);
                        }
                    }
                    return moved;
                }

                // These jobs are issued before idle hands return to their ore
                // lanes. A crew assigned here may not take a second order from
                // the same report. Ongoing actions retain their own targets.
                internal void FieldOrders(BridgeAccess routes,Contact[] seen,ref Contact[] workers,ref Contact[] army,
                    ref Contact[] scouts,ref int alloy,ref RidgeRecruitment roster,Func<int,Directive,bool> apply)
                {
                    foreach (var c in ours)
                        if (c.Kind is Hull.Cradle or Hull.Workshop or Hull.Procession &&
                            c.Detail.Mode is FieldOp.Service or FieldOp.Recover && c.Detail.Target>0)
                            (patients??=new()).Add(c.Detail.Target);
                    var yielding=YieldSites(apply);
                    if(yielding!=null)
                    {
                        workers=Array.FindAll(workers,c=>!yielding.Contains(c.Id));
                        army=Array.FindAll(army,c=>!yielding.Contains(c.Id));
                        scouts=Array.FindAll(scouts,c=>!yielding.Contains(c.Id));
                    }
                    if (view.Own==Side.Custodians)
                    {
                        foreach (var clinic in ours)
                            if (clinic.Kind==Hull.Clinic && clinic.BuildTicks==0)
                            {
                                var hand=Staff(clinic,workers,apply);
                                if (hand!=null) workers=Array.FindAll(workers,c=>c!=hand);
                            }
                    }
                    else if (!roster.Full && view.HomeWorks.Phase is SitePhase.Cold or SitePhase.Moving or SitePhase.Disabled &&
                        !Present(Hull.Thimble))
                    {
                        var home=ours.FirstOrDefault(c=>c.Kind==Hull.Base && c.BuildTicks==0);
                        if (home!=null && Operate(view,home,FieldOp.Recover,0,apply)) roster.AddJob(Hull.Thimble);
                    }

                    Contact? surveyor=null;
                    var rig=ours.FirstOrDefault(c=>c.Kind is Hull.Cradle or Hull.Shuttle && c.State==Work.Idle &&
                        c.Detail.Mode==FieldOp.None && c.BoardingId==0);
                    bool bridging=rig!=null && Crossing(routes,rig,ref alloy,out surveyor,apply);
                    var caller=ours.FirstOrDefault(c=>c.Kind==Hull.Sifter && c.Cargo>0 && c.Detail.Mode==FieldOp.None);
                    Contact? carrier=null;
                    if (caller!=null)
                    {
                        foreach (var hand in ours.Where(c=>c!=surveyor && c.Kind==Hull.Thimble &&
                            c.Cargo==0 && c.State is Work.Idle or Work.Gather && c.Detail.Mode==FieldOp.None)
                            .OrderBy(c=>c.State!=Work.Idle).ThenBy(c=>Distance(c,caller.X,caller.Y)))
                            if (hand.State==Work.Gather ? apply(view.Seat,new Directive(Maneuver.Stop,hand.Id)) :
                                Operate(view,caller,FieldOp.Transfer,hand.Id,apply))
                            { carrier=hand; break; }
                    }
                    foreach (var actor in ours)
                    {
                        if (!RidgeDesigns.Added(actor.Kind) || actor.BuildTicks!=0 || actor.BoardingId!=0 ||
                            actor==surveyor || actor==carrier || actor==rig && bridging || actor.State!=Work.Idle ||
                            yielding?.Contains(actor.Id)==true || !FreeForDuty(actor) ||
                            actor.Detail.Mode!=FieldOp.None && actor.Kind is not (Hull.Procession or Hull.Mover))
                            continue;
                        switch (actor.Kind)
                        {
                            case Hull.Sluice:
                            case Hull.Sifter:
                            case Hull.Thimble:
                                Collect(actor,apply);
                                break;
                            case Hull.Ward:
                                Operate(view,actor,FieldOp.Deploy,0,apply);
                                break;
                            case Hull.Parasol:
                                Canopy(actor,apply);
                                break;
                            case Hull.Cradle:
                                Rescue(actor,apply);
                                break;
                            case Hull.Bailiff:
                                Dislodge(actor,seen,apply);
                                break;
                            case Hull.Workshop:
                                foreach (var patient in plan.Damaged)
                                    if (Treat(actor,FieldOp.Service,patient,apply)) break;
                                break;
                            case Hull.Procession:
                                if (actor.Detail.Mode==FieldOp.None)
                                    Operate(view,actor,FieldOp.Service,0,apply);
                                else if (Front!=null && Distance(actor,Front.X,Front.Y)>Squared(view.Config.RelaySight+
                                    view.Layout.Scale.Radius(actor.Kind))) Approach(actor,ReportedSite(view,Front),apply);
                                break;
                            case Hull.Mover:
                                MoveShop(actor,apply);
                                break;
                        }
                    }

                    // A repair is interrupted by a new march or ore job.
                    // Reserve a patch and the actual patient, never a class
                    // of units or an extra production slot.
                    if (patients!=null)
                    {
                        workers=Array.FindAll(workers,FreeForDuty);
                        army=Array.FindAll(army,FreeForDuty);
                        scouts=Array.FindAll(scouts,FreeForDuty);
                        alloy=Math.Max(0,alloy-view.Config.RepairCost*patients.Count);
                    }
                }

                private long repairTests;
                private InfluenceField? repairField;

                private bool NeedsRepair(Contact clinic)
                {
                    var damaged=plan.Damaged;
                    if(repairField==null && repairTests>=2L*damaged.Length)
                        repairField=writer.Prepare(columns?.Repair,view,damaged,Influence.Repair);
                    bool EligiblePatient(Contact c) => c!=clinic && c.BuildTicks==0 &&
                        RidgeActions.CivicReach(view.Layout,new RidgeSite(clinic),new RidgeSite(c),
                            view.Config.RelaySight) && c.Crew.Members>=CrewInfo.Complement(c.Kind);
                    if(repairField==null)
                    {
                        foreach(var c in damaged)
                        {
                            repairTests++;
                            if(EligiblePatient(c)) return true;
                        }
                    }
                    else
                    {
                        var local=repairField.At(clinic.X,clinic.Y);
                        for(int i=local.Next();i>=0;i=local.Next())
                        {
#if CROSSING_CHECKS
                            repairField.Refined++;
#endif
                            if(EligiblePatient(damaged[i])) return true;
                        }
                    }
                    return false;
                }

                private Contact? Staff(Contact clinic,Contact[] workers,Func<int,Directive,bool> apply)
                {
                    if (clinic.Detail.Mode!=FieldOp.None)
                    {
                        if (workers.Length<2) Operate(view,clinic,FieldOp.StandDown,0,apply);
                        else if (clinic.Detail.Deployed)
                        {
                            var shift=NeedsRepair(clinic) ? FieldOp.Repair : FieldOp.Treat;
                            if (clinic.Detail.Mode!=shift) Operate(view,clinic,shift,0,apply);
                        }
                        return null;
                    }
                    if (workers.Length<SlotCount || plan.UnderFire(clinic.X,clinic.Y)) return null;
                    foreach (var hand in workers.Where(c=>Eligible(c) && FreeForDuty(c) && c.Cargo==0 &&
                        c.State is Work.Idle or Work.Gather).OrderBy(c=>c.State!=Work.Idle)
                        .ThenBy(c=>Distance(c,clinic.X,clinic.Y)))
                    {
                        if (hand.State==Work.Idle ? Operate(view,clinic,FieldOp.Service,hand.Id,apply) :
                            apply(view.Seat,new Directive(Maneuver.Stop,hand.Id))) return hand;
                    }
                    return null;
                }

                private bool Approach(Contact actor,RidgeSite site,Func<int,Directive,bool> apply,bool axial=false)
                {
                    foreach (var door in Enumerable.Range(0,axial ? 4 : RidgeSite.ExitCount)
                        .Select(i=>RidgeConvoy.Door(site,actor.Kind,i)).OrderBy(p=>Distance(actor,p.X,p.Y)))
                    {
                        if (plan.UnderFire(door.X,door.Y) || !RidgeConvoy.Fits(view.Layout,actor.Kind,door.X,door.Y) ||
                            ours.Any(c=>c!=actor && RidgeStats.Mobile(c.Kind) &&
                                TargetOverlap(actor.Kind,door.X,door.Y,c.Kind,c.TargetX,c.TargetY,view.Layout.Scale))) continue;
                        if (Distance(actor,door.X,door.Y)<Squared(Clearance)) return true;
                        if (apply(view.Seat,new Directive(Maneuver.March,actor.Id,door.X,door.Y))) return true;
                    }
                    return false;
                }

                private void Rescue(Contact actor,Func<int,Directive,bool> apply)
                {
                    if (actor.Detail.Fitted)
                    {
                        var hall=ours.FirstOrDefault(c=>c.Kind==Hull.Hall && c.BuildTicks==0);
                        if (hall!=null && !Operate(view,actor,FieldOp.BridgeKit,hall.Id,apply))
                            Approach(actor,ReportedSite(view,hall),apply);
                        return;
                    }
                    foreach (var host in ours.Where(c=>c.Kind is Hull.Depot or Hull.Base && !c.HoldPost &&
                        view.Residents.Any(r=>r.Host==c.Id && !r.Leaving) && (c.BlockedExit || plan.UnderFire(c.X,c.Y))))
                        if (Operate(view,actor,FieldOp.Evacuate,host.Id,apply) || Approach(actor,ReportedSite(view,host),apply)) return;
                    foreach (var patient in plan.Damaged.Where(c=>RidgeActions.RescueHull(c.Kind) && FreeForDuty(c) &&
                        c.State==Work.Idle && c.Detail.Mode==FieldOp.None && !plan.UnderFire(c.X,c.Y))
                        .OrderBy(c=>Distance(actor,c.X,c.Y)))
                    {
                        if (Treat(actor,FieldOp.Recover,patient,apply)) return;
                        int r=view.Layout.Scale.Radius(patient.Kind);
                        if (Approach(actor,new RidgeSite(patient.Id,patient.Seat,patient.Kind,patient.X,patient.Y,r,r,scale:view.Layout.Scale,bank:view.BankOf(patient.Seat)),apply)) return;
                    }
                }

                private void Dislodge(Contact actor,Contact[] seen,Func<int,Directive,bool> apply)
                {
                    foreach (var enemy in seen.Where(e=>RidgeActions.DislodgeTarget(view.Hostile(e.Seat),e.Kind,e.Health,e.BuildTicks))
                        .OrderBy(e=>Distance(actor,e.X,e.Y)))
                    {
                        if (Operate(view,actor,FieldOp.Dislodge,enemy.Id,apply)) return;
                        if (!ours.Any(c=>c.BuildTicks==0 && RidgeActions.CivicExit(view.Layout,c.Kind,c.X,c.Y,
                            enemy.Kind,enemy.X,enemy.Y,c.Queued>0 ? c.Next : Hull.Worker,c.Heading))) continue;
                        int r=view.Layout.Scale.Radius(enemy.Kind);
                        if (Approach(actor,new RidgeSite(enemy.Id,enemy.Seat,enemy.Kind,enemy.X,enemy.Y,r,r,scale:view.Layout.Scale,bank:view.BankOf(enemy.Seat)),apply)) return;
                    }
                }

                private void Collect(Contact actor,Func<int,Directive,bool> apply)
                {
                    bool thimble=actor.Kind==Hull.Thimble;
                    var home=view.HomeWorks;
                    if (thimble && home.Phase is SitePhase.Disabled or SitePhase.Cold or SitePhase.Moving)
                    {
                        bool restart=home.Phase==SitePhase.Disabled && home.Committed && actor.CargoKind==0 &&
                            actor.Cargo>=view.Config.Load(false);
                        if (restart || actor.Health<actor.Maximum)
                        {
                            if (!Operate(view,actor,restart ? FieldOp.Recover : FieldOp.Repair,0,apply))
                                Approach(actor,home.Footprint(view.Seat,view.Own),apply,true);
                            return;
                        }
                    }
                    if (actor.Cargo>0)
                    {
                        if (actor.Kind!=Hull.Sifter) Operate(view,actor,FieldOp.Unload,0,apply);
                        return;
                    }
                    if (thimble && !actor.Detail.Deployed && Operate(view,actor,FieldOp.Survey,0,apply)) return;
                    if (thimble && home.Phase!=SitePhase.Disabled &&
                        ours.Any(c=>c.Kind==Hull.Sifter && c.Detail.Partner==0)) return;
                    foreach (var id in seams.Where(i=>!IsRare(view.Layout.Site(i).Type))
                        .OrderBy(i=>Distance(actor,view.Layout.Site(i).X,view.Layout.Site(i).Y)))
                    {
                        if (RidgeActions.HarvestAccess(view,actor,id) &&
                            apply(view.Seat,new Directive(Maneuver.Gather,actor.Id,id))) return;
                    }
                }

                private void Canopy(Contact actor,Func<int,Directive,bool> apply)
                {
                    var home=view.HomeWorks;
                    bool cool=home.Online && ours.Count(c=>c.Queued>0 && RidgeActions.FarHot(c.Next))>
                        RidgeActions.FarCooling(view);
                    if (actor.Detail.Deployed)
                    {
                        if (cool && !actor.Detail.Fitted || actor.Detail.Fitted && !home.Online)
                            Operate(view,actor,FieldOp.Pack,0,apply);
                        return;
                    }
                    if (cool!=actor.Detail.Fitted)
                    {
                        var yard=ours.FirstOrDefault(c=>c.Kind==Hull.Radiator && c.BuildTicks==0 && !c.Detail.Offline);
                        if (yard!=null && (Operate(view,actor,cool ? FieldOp.Cooling : FieldOp.Cover,yard.Id,apply) ||
                            Approach(actor,ReportedSite(view,yard),apply))) return;
                    }
                    if (actor.Detail.Fitted && !RidgeActions.AtFarShop(view.Layout,view.Seat,home,
                        actor.X,actor.Y,view.Config.CanopyRadius) && Approach(actor,home.Footprint(view.Seat,view.Own),apply)) return;
                    Operate(view,actor,FieldOp.Deploy,0,apply);
                }

                private void MoveShop(Contact mover,Func<int,Directive,bool> apply)
                {
                    var d=mover.Detail;
                    if (d.Load>0)
                    {
                        if (d.Offline && !Operate(view,mover,FieldOp.Unload,0,apply) &&
                            !Operate(view,mover,FieldOp.Return,0,apply))
                            foreach (var crane in ours)
                                if (crane.Kind==Hull.Crane && !plan.UnderFire(crane.X,crane.Y) &&
                                    Operate(view,mover,FieldOp.Relocate,crane.Id,apply)) break;
                        return;
                    }
                    if (d.Mode!=FieldOp.None) return;
                    foreach (var lot in ours.Where(c=>c.Kind==Hull.Workshop && c.Queued==0 && c.BuildTicks==0))
                    {
                        var pair=RidgeActions.CranePair(view,lot.X,lot.Y);
                        var origin=plan.Own(pair.Origin);
                        var away=plan.Own(pair.Away);
                        if (origin==null || away==null || FrontDistance(away)>=FrontDistance(origin) ||
                            plan.UnderFire(away.X,away.Y)) continue;
                        if (Operate(view,mover,FieldOp.MoveShop,lot.Id,apply)) return;
                    }
                }
            }
        }
    }
}
