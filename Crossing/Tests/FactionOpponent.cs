#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        // One simulated report, with a caller-controlled live receipt.
        internal static Func<Contact,int,int,bool> SurveyOffers(DuelView view,Func<int,Directive,bool> apply)
        {
            HashSet<(int Id,int X,int Y)>? checkedStands=null;
            return (hand,x,y)=>RidgeOpponent.SendSurveyor(view,hand,x,y,ref checkedStands,apply);
        }

        internal int StageServiceSite(int seat,Hull kind,(int X,int Y) point)
        {
            using var edit = new Scenario.Edit(this);
            var actor=RidgeAdd(seat,kind,point);
            if (RidgeDesigns.Building(kind)) RefreshBuildings();
            return actor.Id;
        }
    }

    public static partial class DuelChecks
    {
        public static void FactionOpponent()
        {
            SurveyDispatch();
            FactionResponse();
            FactionDenial();
            FactionCare();
            FactionBlockade();
            FactionOpening(Side.FarShore);
            FactionOpening(Side.Custodians);
            FactionOpening(Side.FarShore,guided:true);
            FactionOpening(Side.Custodians,guided:true);
        }

        private static (int X,int Y) ServiceBay(DuelView v)
        {
            int sign=v.Seat==0 ? -1 : 1;
            var map=v.Layout;
            for (int x=Bank+25000;x<map.Margin-25000;x+=10000)
            for (int y=map.Top+25000;y<map.Bottom-25000;y+=10000)
            {
                int px=OriginX+sign*x;
                if (v.Units.Any(c=>Math.Abs(c.X-px)<25000 && Math.Abs(c.Y-y)<25000) ||
                    !RidgeConvoy.Fits(map,Hull.Cradle,px,y) ||
                    !map.Fits(new RidgeSite(0,v.Seat,Hull.Workshop,px,y)) ||
                    !map.Clear(px-sign*16000,y,px,y)) continue;
                return (px,y);
            }
            throw new InvalidOperationException("No clear service bay");
        }

        // A vacant crossing slot may quote exactly the same work face
        // as its neighbour. A fit on detached ground must not interrupt
        // work. A live refusal must leave other plans and retries usable.
        private static void SurveyDispatch()
        {
            var cfg=RidgeConfig.Standard;
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,
                RidgeMap.Generate(1228173954,false,cfg.CoverCount));
            var start=ServiceBay(d.View(0));
            int id=d.FleetActor(0,Hull.Thimble,start);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Survey dispatch setup");
            d.Step();
            var view=d.View(0);
            var map=view.Layout;
            var hand=Actor(d,0,id);
            var island=map.Coast.Islands.ToArray().Select(r=>(X:(r.L+r.R)/2,Y:(r.T+r.B)/2))
                .First(q=>map.Coast.Disconnected(start.X,start.Y,q.X,q.Y) &&
                    RidgeConvoy.Fits(map,hand.Kind,q.X,q.Y));
            int step=map.Scale.Gap(hand.Kind,hand.Kind);
            int x=start.X+step,y=start.Y;
            Require(RidgeConvoy.Clear(map,hand.Kind,start.X,y,x+step,y) &&
                !d.Apply(0,new Directive(Maneuver.March,id,island.X,island.Y)),
                "The isolated face must fit but refuse an actual trip");
            var hauling=new Contact { Seat=0,Id=id,Kind=hand.Kind,State=Work.Gather,
                X=hand.X,Y=hand.Y,FaceX=hand.FaceX,FaceY=hand.FaceY };
            var attempts=new List<Directive>();
            var offer=Duel.SurveyOffers(view,(s,order)=>{attempts.Add(order);return false;});
            Require(!offer(hauling,island.X,island.Y) && !offer(hand,island.X,island.Y) && attempts.Count==0,
                "Interrupted extraction or sent a surveyor to an isolated stand");
            Require(!offer(hand,x,y) && !offer(hand,x,y) && !offer(hand,x+step,y) &&
                attempts.Count==2 && attempts[0].X==x && attempts[1].X==x+step,
                "Repeated a refused face or suppressed the alternative");
            var retry=Duel.SurveyOffers(view,d.Apply);
            Require(retry(hand,x,y) && d.Apply(0,attempts[0]),"Fresh decision or deliberate player retry was lost");
            Until(d,TravelTicks(d,0,id,(x,y))+cfg.ThinkTicks,()=>At(Actor(d,0,id),(x,y)),
                "Legal survey approach failed");
            Console.WriteLine("PASS distinct survey faces, isolated rejection, live refusal and player retry");
        }

        // Staged depot, light occupant and Bailiff. The blocker has no
        // orders. The AI must use the observed machine at this actual exit.
        public static void FactionBlockade()
        {
            var map=RidgeMap.Generate(68231,false);
            var cfg=RidgeConfig.Standard;
            for (int seat=0;seat<2;seat++)
            {
                var west=seat==0 ? Side.Custodians : Side.FarShore;
                var d=Scenario.Open(Arena.Ridge,west,Side.Custodians,cfg,false,map);
                var point=ServiceBay(d.View(seat));
                int host=d.StageServiceSite(seat,Hull.Depot,point);
                var door=new RidgeSite(host,seat,Hull.Depot,point.X,point.Y).Exit(0);
                int other=d.FleetActor(1-seat,Hull.Worker,door);
                int stand=door.X+(seat==0 ? 1 : -1)*(Duel.Gap(Hull.Bailiff,Hull.Worker)+Clearance);
                int rig=d.FleetActor(seat,Hull.Bailiff,(stand,door.Y));
                Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Exit counter setup");
                d.Step();
                d.Think(seat);
                var order=Actor(d,seat,rig).Detail;
                Require(order.Mode==FieldOp.Dislodge && order.Target==other,"Bailiff missed a blocked exit");
                Advance(d,cfg.CaptureTicks+cfg.ThinkTicks);
                var displaced=Actor(d,1-seat,other);
                Require((displaced.X,displaced.Y)!=door,"Bailiff did not move the blocking machine");
            }
            Console.WriteLine("PASS staged observed exit blocker and physical Bailiff response on both banks");
        }

        // Staged casualties and service equipment. Think has to select the
        // patient and keep it still through a real, paid repair interval.
        public static void FactionCare()
        {
            var map=RidgeMap.Generate(68231,false);
            var cfg=RidgeConfig.Standard;
            for (int seat=0;seat<2;seat++)
            foreach (var side in new[]{Side.Custodians,Side.FarShore})
            {
                var west=seat==0 ? side : side==Side.Custodians ? Side.FarShore : Side.Custodians;
                var d=Scenario.Open(Arena.Ridge,west,Side.Custodians,cfg,false,map);
                var kind=side==Side.Custodians ? Hull.Cradle : Hull.Workshop;
                var action=side==Side.Custodians ? FieldOp.Recover : FieldOp.Service;
                var point=ServiceBay(d.View(seat));
                int rig=d.StageServiceSite(seat,kind,point);
                var door=RidgeConvoy.Door(new RidgeSite(rig,seat,kind,point.X,point.Y),Hull.Patrol,0);
                int patient=d.FleetActor(seat,Hull.Patrol,door,50);
                Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Field service setup");
                d.Step();
                d.Think(seat);
                var provider=Actor(d,seat,rig);
                Require(provider.Detail.Mode==action && provider.Detail.Target==patient &&
                    Actor(d,seat,patient).State==Work.Idle,
                    $"Bank {seat} interrupted {kind} {provider.Detail.Mode} {Actor(d,seat,patient).State}");
                Advance(d,cfg.RepairTicks+1);
                Require(Actor(d,seat,patient).Health>50,$"Bank {seat} {kind} did not restore its patient");
            }
            Console.WriteLine("PASS staged Cradle and workshop orders through paid repair on both banks");
        }

        // The paid field deck and each staged traffic pair start identically.
        // After spotting, only the two ordinary Watch opponents give orders.
        public static void FactionDenial()
        {
            var map=RidgeMap.Generate(68231,false);
            var normal=RiverSettings();
            int plan=GridField("thinkTicks");
            Require(normal.TrySet(plan,RidgeConfig.Setting(plan).Min,out var fast),"Faster planning");
            foreach(var cfg in new[]{normal,fast})
            for(int seat=0;seat<2;seat++)
            {
                byte[]? traffic=null;
                foreach(bool friend in new[]{false,true})
                {
                    byte[]? baseline=null;
                    foreach(int speed in new[]{10,37,80})
                    {
                        var bytes=DenialWatch(map,cfg,seat,friend,speed,out var staged);
                        traffic??=staged;
                        baseline??=bytes;
                        Require(traffic.SequenceEqual(staged) && baseline.SequenceEqual(bytes),
                            $"Denial setup or Watch replay changed bank={seat} plan={cfg.ThinkTicks} friend={friend} rate={speed}/10");
                    }
                }
            }
            Console.WriteLine("PASS paid field deck, continuous AI denial and friendly veto, both banks, Watch 1x/3.7x/8x");
        }

        private static byte[] DenialWatch(RidgeMap map,RidgeConfig cfg,int seat,bool friend,int speed,out byte[] staged)
        {
            // Stage observers and defenders around the field crossing chosen on this survey.
            var watch=new RidgeWatch(Side.FarShore,cfg,map,0){SpeedTenths=speed};
            var d=watch.WatchFixture;
            using var recording=Scenario.Record(d,snapshotEvery:cfg.ThinkTicks,fingerprintEvery:1);
            var v=d.View(seat);
            const int span=2;
            int dir=seat==0 ? -1 : 1;
            Require(v.Layout.TryBridgeSite(span,SouthY,out int y),"No candidate field crossing");
            var builder=Own(d,seat,Hull.Worker);
            d.StageReach(builder.Id,(RidgeBridgePermit.StandX(v.Layout,span,seat,builder.Kind),y));
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Field counter setup");
            Order(d,seat,Maneuver.SiteBridge,builder.Id,span,y);
            Advance(d,1+cfg.ThinkTicks*((cfg.BridgeTicks(v.Own,true)+cfg.ThinkTicks-1)/cfg.ThinkTicks));
            Require(d.View(seat).Layout.Open(span) && d.View(seat).Stock==v.Stock-cfg.BridgePrice(v.Own,true),
                $"Paid deck failed {v.Layout.Code} bank={seat} y={y}, open={d.View(seat).Layout.Open(span)}, stock={d.View(seat).Stock}, left={d.View(seat).Passages[span].Left}");
            int gun=d.FleetActor(seat,Hull.Heavy,(OriginX+dir*11500,y+2500));
            int scout=d.FleetActor(seat,Hull.Scout,(OriginX+dir*17000,y));
            int left=d.FleetActor(1-seat,Hull.Patrol,(OriginX-2500,y));
            int right=d.FleetActor(1-seat,Hull.Patrol,(OriginX+2500,y));
            staged=d.SaveState();
            int ally=friend ? d.FleetActor(seat,Hull.Patrol,(OriginX,y)) : -1;
            var before=d.View(seat);
            int first=recording.InputCount;
            Require(RidgeBridgePermit.Target(before,span) && before.Units.Count(u=>u.Id==left || u.Id==right)==2,
                $"Bank {seat} needs a live spotter and two visible hostile patrols");

            // Three volleys and the complete warning. Vary real frame batching
            // independently of the opponents' planning cadence.
            int ticks=1+2*cfg.Period(Hull.Heavy)+cfg.CollapseTicks;
            int perSecond=speed*Duel.Rate;
            long micros=(10000000L*ticks+perSecond-1)/perSecond;
            for(long t=0;t<micros;t+=20000)
            {
                watch.Advance(Math.Min(20000,micros-t));
                _=watch.Display(watch.Tick%3-1);
            }
            string label=$"bank={seat} plan={cfg.ThinkTicks} friend={friend} rate={speed}/10";
            Require(d.Tick==before.Tick+ticks && d.Winner<0,$"Denial {label} stopped at {d.Tick}");
            var bytes=recording.Capture().Encode();
            if(speed!=10) return bytes; // All other rates must match this entire archive byte for byte.
            var archive=RecordedMatch.Read(bytes);
            archive.Verify();
            var live=archive.Inputs.Skip(first).ToArray();
            var attacks=live.Where(i=>i.Order.Action==Maneuver.Breach).ToArray();
            var due=Enumerable.Range(before.Tick,ticks).Where(cfg.AIDue).ToArray();
            for(int side=0;side<RidgeCapacity.PairedSeats;side++)
                Require(live.Where(i=>i.Origin==InputOrigin.Decision && i.Seat==side).Select(i=>i.Tick).SequenceEqual(due),
                    $"Denial {label} controller {side} missed its decision clock");
            Require(archive.Staged && live.All(i=>i.Origin is InputOrigin.Controller or InputOrigin.Decision) &&
                attacks.Length==(friend?0:1) && attacks.All(i=>i.Accepted && i.Seat==seat && i.Tick==before.Tick &&
                    i.Order.Unit==gun && i.Order.X==span),$"Wrong autonomous breach orders {label}");

            // Retain the original one-sided decision and first shot check.
            // A deployed scout keeps the same occupied, visible field
            // crossing only while safe. Stage a legal siege position on
            // one fork. Both commanders see the same traffic on the deck.
            if(!friend)
            foreach(bool threatened in new[]{false,true})
            {
                var sentry=archive.Fork(before.Tick,first);
                using var journal=Scenario.Record(sentry);
                Order(sentry,seat,Maneuver.Operate,scout,(int)FieldOp.Service);
                int enemy=threatened ? sentry.ReachSiege(scout) : -1;
                var cut=sentry.View(seat);
                var eye=Actor(sentry,seat,scout);
                Require(eye.Detail.Deployed && cut.Passages[span].Seen && cut.Layout.Open(span) &&
                    cut.Units.Any(u=>u.Id==left) && cut.Units.Any(u=>u.Id==right),"Missing deployed sentry control");
                if(threatened)
                {
                    var hostile=cut.Units.Single(c=>c.Id==enemy);
                    var shot=RidgeTargeting.PointLine(hostile,eye.X,eye.Y);
                    long reach=cut.Config.Reach(hostile.Kind);
                    Require(hostile.Kind==Hull.Heavy &&
                        RidgeConvoy.Fits(cut.Layout,Hull.Heavy,hostile.X,hostile.Y),
                        "Scout clearance admitted an unsupported Heavy");
                    Require(cut.Hostile(hostile.Seat) && shot.Square<=reach*reach &&
                        cut.Layout.FireLine(shot.X,shot.Y,eye.X,eye.Y),"Missing direct hostile fire");
                }
                sentry.Think(seat);
                Require(Actor(sentry,seat,scout).Detail.Deployed!=threatened,
                    $"Deployed scout failed danger check {label} threatened={threatened}");
                var result=journal.Capture();
                result.Verify();
                Require(result.Inputs.Count(i=>i.Origin==InputOrigin.Controller && i.Seat==seat &&
                    i.Order.Unit==scout && i.Order.Action==Maneuver.Operate &&
                    i.Order.X==(int)FieldOp.StandDown && i.Accepted)==(threatened ? 1 : 0),
                    "Scout failed to issue the expected stand-down");
            }
            var solo=archive.Fork(before.Tick,first);
            solo.Think(seat);
            Require(Actor(solo,seat,scout).Detail.Deployed && (Actor(solo,seat,gun).State==Work.Breach)!=friend,
                $"Missing spotter or wrong breach decision {label}");
            solo.Step();
            Require((solo.View(seat).Passages[span].Health<before.Passages[span].Health)!=friend,
                $"First shot disagreed with the controller {label}");

            // Fork before both decisions. Run fresh opponents every turn,
            // including the faster plan that falls between salvos.
            var branch=archive.Fork(before.Tick,first);
            int warning=0,shots=0,health=before.Passages[span].Health;
            for(int turn=before.Tick+1;turn<=d.Tick;turn++)
            {
                branch.WatchTick();
                Require(branch.Tick==turn,$"Denial fork {label} stopped at {branch.Tick}, winner={branch.Winner}");
                var report=branch.View(seat);
                var deck=report.Passages[span];
                if(branch.Tick==before.Tick+1)
                    Require(Actor(branch,seat,scout).Detail.Deployed &&
                        (Actor(branch,seat,gun).State==Work.Breach)!=friend && (deck.Health<health)!=friend,
                        $"Spotting or first shot {label}");
                if(friend)
                    Require(deck.Seen && deck.Open && deck.Warning==0 && deck.Health==health &&
                        At(Actor(branch,seat,ally),(OriginX,y)),$"Friendly veto {label} failed at {branch.Tick}");
                else
                {
                    if(deck.Health<health) shots++;
                    if(deck.Warning>0 && warning==0) warning=branch.Tick;
                    Require(deck.Seen && deck.Open==(branch.Tick<d.Tick) && (warning==0 ||
                        deck.Health==0 && deck.Warning==d.Tick-branch.Tick),
                        $"Denial {label} tick={branch.Tick} open={deck.Open} hp={deck.Health} warning={deck.Warning}");
                    health=deck.Health;
                }
            }
            Require((friend || shots==3 && warning==d.Tick-cfg.CollapseTicks) &&
                branch.SaveState().SequenceEqual(d.SaveState()),$"Replanned denial differs {label} at {d.Tick}");
            Console.WriteLine($"PASS denial {label} start={before.Tick} plans={due.Length} shots={shots} warning={warning} " +
                $"open={branch.View(seat).Layout.Open(span)} at {d.Tick}");
            return bytes;
        }

        // The autonomous pair uses only Think. The separate guided pair
        // changes orders, keeping stock, costs, site rules and fog intact.
        private static void FactionOpening(Side west,bool guided=false)
        {
            var map=RidgeMap.Generate(68231,false);
            var cfg=RidgeConfig.Standard;
            var d=Scenario.Open(Arena.Ridge,west,west==Side.FarShore ? Side.Custodians : Side.FarShore,cfg,false,map);
            d.Think(0);
            d.Think(1);
            Require(d.BothReady && cfg.Fog,"Faction opening must use two committed, screened opponents");
            d.Step();
            var reports=new[]{new FactionReport(d.View(0),guided),new FactionReport(d.View(1),guided)};
            string mode=guided ? "guided" : "autonomous";
            while (d.Tick<=40000 && d.Winner<0)
            {
                for (int seat=0;seat<2;seat++)
                {
                    var before=d.View(seat);
                    if (guided) reports[seat].Guide(d,before);
                    else d.Think(seat);
                    reports[seat].Observe(before,d.View(seat));
                }
                if (reports.All(r=>r.Complete))
                {
                    if (guided) reports[west==Side.Custodians ? 0 : 1].ShareCircuit(d);
                    foreach(var report in reports) Console.WriteLine($"PASS {mode} {map.Code} {report}");
                    return;
                }
                Advance(d,cfg.ThinkTicks);
            }
            throw new InvalidOperationException($"Incomplete {mode} opening at {d.Tick} on {map.Code}: " +
                string.Join(" / ",reports.Select((report,seat)=>report.Status(d.View(seat)))));
        }

        private sealed partial class FactionReport
        {
            private readonly int seat;
            private readonly Side side;
            private readonly HashSet<Hull> orders=new();
            private readonly Dictionary<Hull,int> arrived=new();
            private readonly Dictionary<string,int> actions=new();
            private readonly Dictionary<int,(int Credits,int Delivered)> transfers=new();
            private int shop,originX,originY,destination;
            private int supports;
            internal FactionReport(DuelView start,bool guided)
            {
                seat=start.Seat;
                side=start.Own;
                if (guided) planner=Duel.TrialOpponent();
                Require(start.Stock==start.Config.StartAlloy && start.Rare==0 && start.Doctrine==0 &&
                    start.Delivered==0 && start.DeliveredRare==0 && start.Research==0 &&
                    start.HomeWorks.Phase==SitePhase.Cold && !start.HomeWorks.Committed &&
                    !start.Units.Any(c=>RidgeDesigns.Added(c.Kind)),"Expected an ordinary economic opening");
            }
            internal bool Complete=>BranchesComplete && (planner!=null || CatalogueComplete);
            private bool AllDesignsArrived()
            {
                foreach (var design in RidgeDesigns.All)
                    if (design.Side==side && (!orders.Contains(design.Kind) || !arrived.ContainsKey(design.Kind))) return false;
                return true;
            }
            private bool CatalogueComplete=>supports==2 && AllDesignsArrived() &&
                (side==Side.Custodians ? actions.ContainsKey("clinic") && actions.ContainsKey("ward") &&
                    actions.ContainsKey("sluice receipt") && actions.ContainsKey("service") :
                    actions.ContainsKey("survey") && actions.ContainsKey("transfer receipt") &&
                    actions.ContainsKey("canopy") && actions.ContainsKey("relocated"));
            internal void Observe(DuelView before,DuelView after)
            {
                ObserveBranches(before,after);
                if (planner!=null) return;
                int tick=before.Tick;
                void Seen(string label) { if (!actions.ContainsKey(label)) actions.Add(label,tick); }
                int links=0;
                foreach (var c in after.Units)
                {
                    if (c.Seat!=seat) continue;
                    if (c.Placement && RidgeDesigns.Added(c.PlannedKind))
                    {
                        Require(RidgeDesigns.Supports(side,c.PlannedKind),"Wrong faction foundation");
                        orders.Add(c.PlannedKind);
                    }
                    foreach (var j in c.Jobs)
                    {
                        if (!RidgeDesigns.Added(j.Kind)) continue;
                        Require(RidgeDesigns.Supports(side,j.Kind) && RidgeDesigns.CanProduce(c.Kind,j.Kind) &&
                            j.Alloy==after.Config.Price(j.Kind) && j.Rare==after.Config.RareCost(j.Kind),
                            $"Invalid specialist receipt at {c.Kind} for {j.Kind}");
                        orders.Add(j.Kind);
                    }
                    if (!RidgeDesigns.Added(c.Kind)) continue;
                    if (c.BuildTicks>0) { orders.Add(c.Kind); continue; }
                    if (!arrived.ContainsKey(c.Kind)) arrived[c.Kind]=tick;
                    if (c.Kind is Hull.Substation or Hull.Crane) links++;
                    if (c.Kind==Hull.Clinic && c.Detail.Deployed && !c.Detail.Offline && after.Units.Any(w=>
                        w.Seat==seat && w.Kind==Hull.Worker && w.Detail.Mode==FieldOp.Service && w.Detail.Target==c.Id))
                        Seen("clinic");
                    if (c.Kind==Hull.Ward && c.Detail.Deployed) Seen("ward");
                    if (c.Kind==Hull.Sluice && c.Crew.Credits>0) Seen("sluice receipt");
                    if (c.Kind==Hull.Procession && c.Detail.Mode==FieldOp.Service && !c.Detail.Offline &&
                        c.GridHeld==0 && before.Units.Any(p=>p.Id==c.Id && p.Detail.Mode==FieldOp.Service))
                        Seen("service");
                    if (c.Kind==Hull.Thimble && c.Detail.Deployed) Seen("survey");
                    if (c.Kind==Hull.Sifter && c.Detail.Mode==FieldOp.Transfer) Seen("transfer");
                    if (c.Kind==Hull.Thimble && c.Detail.Mode==FieldOp.Transfer)
                    {
                        if (transfers.TryGetValue(c.Id,out var paid) && c.Crew.Credits>paid.Credits &&
                            after.Delivered>paid.Delivered) Seen("transfer receipt");
                        if (c.Cargo>0) transfers[c.Id]=(c.Crew.Credits,after.Delivered);
                    }
                    if (c.Kind==Hull.Parasol && c.Detail.Deployed) Seen("canopy");
                    if (c.Kind==Hull.Mover && c.Detail.Load!=0 && !c.Detail.Returning)
                    {
                        Seen("lifting");
                        shop=c.Detail.Load;
                        originX=c.Detail.OriginX;
                        originY=c.Detail.OriginY;
                        destination=c.Detail.Destination;
                    }
                    if (c.Kind==Hull.Workshop && c.Id==shop && (c.X,c.Y)!=(originX,originY) &&
                        after.Units.Any(p=>p.Id==destination && p.Kind==Hull.Crane &&
                            RidgeActions.LiftReach(c.X,c.Y,p.X,p.Y))) Seen("relocated");
                    if (c.State==Work.Engineer) Seen(c.Kind+" bridge");
                    if (c.Detail.Mode==FieldOp.Sweep) Seen("sweep");
                    if (c.Detail.Mode==FieldOp.Dislodge) Seen("dislodge");
                    if (c.Detail.Mode is FieldOp.Sweep or FieldOp.Dislodge &&
                        !before.Units.Any(p=>p.Id==c.Id && p.Detail.Mode==c.Detail.Mode))
                        Require(before.Units.Any(e=>e.Seat!=seat && e.Id==c.Detail.Target),
                            "Specialist order selected a hidden opponent");
                }
                supports=Math.Max(supports,links);
            }
            public override string ToString()=>$"bank {seat} {side}, {Branches}" +
                (planner!=null ? "" : $" ordered {string.Join(",",orders)} " +
                $"released {string.Join(",",arrived.Select(p=>p.Key+"@"+p.Value))} links {supports} " +
                $"actions {string.Join(",",actions.Select(p=>p.Key+"@"+p.Value))}");
        }

        // Staged positions only. A deployed support is worth countering
        // despite a closer guard. Against the same pair beyond detection,
        // the command and serialized seat report must agree with no support.
        public static void FactionResponse()
        {
            var map=RidgeMap.Generate(68231,false);
            var cfg=RidgeConfig.Standard;
            for(int seat=0;seat<2;seat++)
            {
                int other=1-seat;
                Hull role=seat==0 ? Hull.Ward : Hull.Parasol;
                Duel Start() => Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,map);
                var shown=Start();
                var hidden=Start();
                var absent=Start();
                var v=shown.View(seat);
                int dir=seat==0 ? -1 : 1;
                (int X,int Y) FindSite(int bank)
                {
                    int sign=bank==seat ? dir : -dir;
                    for (int x=Bank+20000;x<map.Margin-24000;x+=7000)
                    for (int y=map.Top+15000;y<map.Bottom-15000;y+=7000)
                    {
                        int px=OriginX+x*sign;
                        int end=px+sign*6000;
                        if (!v.Layout.Clear(px,y,end,y) || !v.Layout.FireLine(px,y,end,y) ||
                            !RidgeConvoy.Fits(v.Layout,role,end,y) ||
                            shown.View(bank).Units.Any(c=>Math.Abs(c.X-px)<30000 && Math.Abs(c.Y-y)<30000)) continue;
                        return (px,y);
                    }
                    throw new InvalidOperationException("No unoccupied counterplay lane");
                }
                var spot=FindSite(seat);
                var far=FindSite(other);
                int gun=0,target=0;
                foreach(var d in new[]{shown,hidden,absent})
                {
                    gun=d.FleetActor(seat,Hull.Heavy,spot);
                    int decoy=d.FleetActor(other,Hull.Patrol,(spot.X-dir*3000,spot.Y));
                    int plant=d==absent ? 0 : d.FleetActor(other,role,d==shown ?
                        (spot.X+dir*6000,spot.Y) : (far.X-dir*6000,far.Y));
                    Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Faction counter setup");
                    Order(d,seat,Maneuver.Stance,gun,(int)FirePolicy.Hold);
                    Order(d,other,Maneuver.Stance,decoy,(int)FirePolicy.Hold);
                    if (plant>0) Order(d,other,Maneuver.Operate,plant,(int)FieldOp.Deploy);
                    Advance(d,1+cfg.ThinkTicks*((cfg.RepairTicks+cfg.ThinkTicks-1)/cfg.ThinkTicks));
                    if (d==shown)
                    {
                        target=plant;
                        Require(Actor(d,seat,target).Detail.Deployed,"Visible field support failed to deploy");
                    }
                    else if (d==hidden) Require(!d.View(seat).Units.Any(c=>c.Id==plant),"Hidden field support was visible");
                    Order(d,seat,Maneuver.Stance,gun,(int)FirePolicy.Free);
                    d.Think(seat);
                }
                Require(Actor(shown,seat,gun).AttackId==target,$"No legal {role} counter from bank {seat}");
                Require(SeatPacket(hidden.View(seat)).SequenceEqual(SeatPacket(absent.View(seat))),
                    $"A hidden {role} altered the bank {seat} decision");
            }
            Console.WriteLine("PASS staged support counter and hidden/absent comparison on both banks");
        }
    }
}
