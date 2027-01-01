#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;

namespace Crossing
{
    public static partial class DuelChecks
    {
        private sealed partial class FactionReport
        {
            private readonly Action<DuelView,Func<int,Directive,bool>>? planner;
            private bool Far => side==Side.FarShore;
            private bool Guided => planner!=null;
            private int ExpectedCharter => Far ? (Guided ? 2 : 1) : (Guided ? 1 : 2);
            private int rack, delivered, coldDelivery, carrier, credits, lab;
            private string site="", receipt="", study="", choice="", effect="";
            private bool BranchesComplete => receipt!="" && choice!="" && effect!="";
            private string Branches => $"{site} {receipt} {study} {choice} {effect}";
            internal string Status(DuelView v) => $"{this} works={v.HomeWorks.Phase}/{v.HomeWorks.Rack} " +
                $"stock={v.Stock}/{v.Rare} delivered={v.Delivered}/{v.DeliveredRare} study={v.Research}/{v.Doctrine}";

            // A guided opening must earn sight before choosing the berth.
            // Scouting orders use only the same public indications as AI.
            private readonly HashSet<(int X,int Y)> sentScouts=new();
            private void ExploreAlloy(Duel d,DuelView v)
            {
                var m=v.Layout;
                var w=v.HomeWorks;
                var points=Enumerable.Range(m.FoundingSites,m.DrySites-m.FoundingSites)
                    .Where(id=>!v.KnownSeam(id) && !RidgeLayout.IsRare(m.DepositClass(id).Type) &&
                        v.TryProspect(id,out _))
                    .Select(id=>Duel.ChartTarget(v,id)).Where(p=>p.HasValue)
                    .Select(p=>p!.Value).Distinct().Where(p=>!sentScouts.Contains(p))
                    .OrderBy(p=>Battlefield.Length(w.X-p.X,w.Y-p.Y)).ToArray();
                bool moving=false;
                foreach(var guard in v.Units)
                {
                    if(guard.Seat!=seat || guard.Kind!=Hull.Patrol) continue;
                    if(guard.State==Work.Move) { moving=true; continue; }
                    foreach(var p in points)
                    {
                        if(sentScouts.Contains(p) || !RidgeConvoy.Fits(m,guard.Kind,p.X,p.Y) ||
                            Duel.FieldRoute(guard.X,guard.Y,p.X,p.Y,m,guard.Kind)==null) continue;
                        if(!d.Apply(seat,new Directive(Maneuver.March,guard.Id,p.X,p.Y,
                            flags:OrderFlags.Direct|OrderFlags.Exact))) continue;
                        sentScouts.Add(p);
                        moving=true;
                        break;
                    }
                }
                Require(moving,$"No reachable public survey for seat {seat} after {sentScouts.Count} patrols");
            }

            // The guided planner can see only its own report. Give up early
            // spending to fund a separate works, or drive to a prime seam.
            // Let the usual planner earn eligibility and choose a real lab.
            internal void Guide(Duel d,DuelView v)
            {
                var w=v.HomeWorks;
                if (w.Phase==SitePhase.Cold && !w.Pending)
                {
                    if (Far && !CampusReport.PrimeAt(v.Layout,w.X,w.Y))
                    {
                        if(!CampusReport.TryDestination(v,0,true,out int x,out int y))
                        {
                            ExploreAlloy(d,v);
                            return;
                        }
                        Require(CampusReport.PrimeAt(v.Layout,x,y),$"No surveyed prime berth for seat {seat}");
                        Order(d,seat,Maneuver.SiteWorks,0,x,y);
                        return;
                    }
                    if (!Far)
                    {
                        foreach (var c in v.Units)
                        {
                            if (c.Seat!=seat || c.Kind!=Hull.Worker ||
                                !CampusReport.TryDestination(v,c.Id,true,out int x,out int y)) continue;
                            Order(d,seat,Maneuver.SiteWorks,c.Id,x,y);
                            var placed=d.View(seat);
                            Require(placed.HomeWorks.Builder==c.Id && placed.HomeWorks.Quote==v.Config.WorksBuildPrice &&
                                placed.Stock==v.Stock-v.Config.WorksBuildPrice && v.Delivered>0 &&
                                v.Stock==v.Config.StartAlloy+v.Delivered,"Independent works invoice");
                            site=$"paid {placed.HomeWorks.Quote} from {v.Config.StartAlloy}+{v.Delivered}@{v.Tick}, ";
                            return;
                        }
                        planner!(v,(s,a)=>a.Action==Maneuver.Gather && d.Apply(s,a));
                        return;
                    }
                }
                if (v.Doctrine!=0 && choice=="")
                    Require(!d.Apply(seat,new Directive(Maneuver.Research,lab,3-v.Doctrine)),"Replaced permanent charter");
                planner!(v,(s,a)=>d.Apply(s,a.Action==Maneuver.Research && a.X is 1 or 2
                    ? new Directive(Maneuver.Research,a.Unit,ExpectedCharter) : a));
            }

            // Commission runs before worker returns in the same tick.
            // Reconcile any immediate draws with the committed allotment.
            internal void ObserveCommission(Duel game)
            {
                if (rack!=0) return;
                var (w,credited,drawn)=game.FactionOpeningWorks(seat);
                if (!w.Online)
                {
                    coldDelivery=credited;
                    return;
                }
                var v=game.View(seat);
                var cfg=v.Config;
                bool prime=Far && CampusReport.PrimeAt(v.Layout,w.X,w.Y);
                bool civic=w.LinkedCivic(side);
                int allotted=Guided ? cfg.WorksPrime : cfg.WorksStock;
                Require(w.Committed && (Far ? prime==Guided : civic!=Guided && w.Independent==Guided) &&
                    w.Rack>=0 && drawn>=0 && (long)w.Rack+drawn==allotted &&
                    v.PowerSupply>=cfg.BasePower+cfg.WorksPower &&
                    (!civic || v.PowerUsed>=RidgeActions.HouseholdDemand(cfg,v.Tick)),
                    $"Wrong industrial opening for seat {seat} at {v.Tick}: {w.Phase} rack {w.Rack} drawn {drawn}");
                rack=allotted;
                delivered=credited;
                string path=Far ? (prime ? "prime kiln" : "local kiln") : (civic ? "civic" : "independent");
                site+=$"{path}@{v.Tick} rack={rack}";
                if (!Far && drawn>0)
                {
                    Require(credited>coldDelivery,"Commissioning rack draw did not credit a worker return");
                    receipt=$"rack draw {drawn}@{v.Tick}";
                }
            }

            private void ObserveBranches(DuelView before,DuelView v)
            {
                var cfg=v.Config;
                var w=v.HomeWorks;
                Require(!w.Online || rack!=0,"Missed the industrial commissioning tick");
                if (w.Online && receipt=="" && w.Rack<rack)
                {
                    // A civic rack pays on a worker return. Northern ore
                    // first leaves the rack as cargo and pays at the door.
                    if (!Far && v.Delivered>delivered) receipt=$"rack draw {rack-w.Rack}@{v.Tick}";
                    if (Far && w.Builder!=0)
                    {
                        var worker=v.Units.Single(c=>c.Seat==seat && c.Id==w.Builder);
                        if (carrier==worker.Id && worker.Crew.Credits>credits && v.Delivered>delivered)
                            receipt=$"ore receipt #{carrier}@{v.Tick}";
                        if (worker.Cargo>0) (carrier,credits,delivered)=(worker.Id,worker.Crew.Credits,v.Delivered);
                    }
                }
                if (v.Research is 1 or 2 && before.Research==0)
                {
                    int p=v.Research;
                    Require(p==ExpectedCharter && v.StudyPaidAlloy==cfg.ProjectAlloy(p) && v.StudyPaidRare==cfg.ProjectRare(p) &&
                        v.Delivered>=cfg.RequiredAlloy(p) && v.DeliveredRare>=cfg.RequiredRare(p) &&
                        v.ResearchTotal==cfg.ProjectTicks(p),$"Seat {seat} invalid {RidgeAdvance.Name(side,p)} receipt");
                    lab=v.ResearchSite;
                    study=$"study #{lab} paid {v.StudyPaidAlloy}/{v.StudyPaidRare}@{v.Tick} delivered {v.Delivered}/{v.DeliveredRare}";
                }
                if (choice!="" || v.Doctrine!=0)
                {
                    Require(v.Doctrine==ExpectedCharter && study!="",$"Missing paid charter for seat {seat}");
                    if (choice=="")
                    {
                        var depot=before.Units.Single(c=>c.Seat==seat && c.Id==lab && c.Kind==Hull.Depot);
                        Require(RidgeAdvance.Need(before,depot,3-v.Doctrine)=="Already fitted","Charter not locked");
                        choice=$"{RidgeAdvance.Name(side,v.Doctrine)} locked@{v.Tick}";
                    }
                    if (effect=="") ObserveBenefit(v);
                }
            }

            private void ObserveBenefit(DuelView v)
            {
                foreach (var c in v.Units)
                {
                    if (c.Seat!=seat) continue;
                    if (!Far && c.Kind==Hull.Clinic)
                    {
                        if (!Guided && c.Detail.Charge>0) effect=$"clinic stored {c.Detail.Charge}@{v.Tick}";
                        if (Guided && c.Detail.Deployed && !c.Detail.Offline && c.Detail.Charge==0)
                            effect=$"staffed clinic #{c.Id}@{v.Tick}";
                    }
                    if (Far && !Guided && c.Kind==Hull.Mover && c.Detail.Mode==FieldOp.Pack && !c.Detail.Returning &&
                        v.Units.Any(b=>b.Seat==seat && b.Kind==Hull.Workshop && b.Id==c.Detail.Target) &&
                        c.Detail.Total>0 && c.Detail.Total<v.Config.Duration(Hull.Workshop))
                        effect=$"workshop pack {c.Detail.Total}/{v.Config.Duration(Hull.Workshop)} ticks@{v.Tick}";
                    if (Far && Guided && c.Kind==Hull.Workshop && c.Detail.Charge>v.Config.KilnDuty &&
                        c.Detail.Charge<=RidgeActions.FarDuty(v))
                        effect=$"hot run {c.Detail.Charge} beyond {v.Config.KilnDuty}@{v.Tick}";
                }
            }

            // Guided only. Let existing orders run while the settlement pays for
            // two more clinics. A new HQ ticket must borrow a circuit for
            // the staffed clinic. Check the running grid, then drop the load.
            internal void ShareCircuit(Duel d)
            {
                var cfg=d.Config;
                for (int end=d.Tick+6000;d.Tick<end && d.Winner<0;Advance(d,cfg.ThinkTicks))
                {
                    var v=d.View(seat);
                    var staff=v.Units.Single(c=>c.Seat==seat && c.Kind==Hull.Clinic && c.Detail.Deployed);
                    int count=RidgeSiting.Count(v,Hull.Clinic);
                    if (count<3)
                    {
                        if (v.Stock>=cfg.Price(Hull.Clinic)) AddClinic(d,v,staff,count==1);
                        continue;
                    }
                    if (v.Units.Count(c=>c.Seat==seat && c.Kind==Hull.Clinic && c.BuildTicks==0)<3 ||
                        v.Stock<cfg.Price(Hull.Worker) || v.PowerSupply-v.PowerUsed!=cfg.TrainPower-cfg.ClinicPower) continue;
                    int hq=Own(d,seat,Hull.Base).Id;
                    Require(d.CivicCircuit(staff.Id)==(true,0),"Unexpected sharing before recruitment");
                    Order(d,seat,Maneuver.Train,hq,(int)Hull.Worker);
                    d.Step();
                    var circuit=d.CivicCircuit(staff.Id);
                    int donor=circuit.Partner;
                    Require(circuit.Running && donor>0 && d.CivicCircuit(donor)==(false,staff.Id),
                        $"No live mutual aid for seat {seat} at {d.Tick}");
                    effect+=$" borrowed #{donor}@{d.Tick}";
                    Order(d,seat,Maneuver.CancelJob,hq,Actor(d,seat,hq).Jobs.Single().Id);
                    d.Step();
                    Require(d.CivicCircuit(staff.Id)==(true,0) && d.CivicCircuit(donor)==(true,0),
                        "Clinic circuit remained diverted after recruitment stopped");
                    effect+=$" released@{d.Tick}";
                    return;
                }
                throw new InvalidOperationException($"No clinic load at {d.Tick}: {Status(d.View(seat))}");
            }

            private void AddClinic(Duel d,DuelView v,Contact staff,bool neighbour)
            {
                var lot=new RidgeSite(staff);
                var crew=v.Units.Where(c=>c.Seat==seat && c.Kind==Hull.Worker && c.Detail.Mode==FieldOp.None &&
                    c.State is not (Work.Build or Work.Commission)).Select(c=>c.Id).ToArray();
                int reach=v.Config.RelaySight;
                foreach (int a in new[]{1,-1,0,2,-2})
                foreach (int b in new[]{0,1,-1,2,-2})
                {
                    int x=staff.X+a*(lot.HalfX*2+reach/2), y=staff.Y+b*(lot.HalfY*2+reach/2);
                    if (neighbour && !RidgeActions.CivicReach(v.Layout,lot,
                        new RidgeSite(0,seat,Hull.Clinic,x,y,scale:v.Layout.Scale),reach)) continue;
                    var worker=RidgeSiting.SelectBuilder(v,crew,Hull.Clinic,x,y,out _);
                    if (worker==null) continue;
                    Order(d,seat,Maneuver.PlaceClinic,worker.Id,x,y);
                    return;
                }
            }
        }
    }
}
