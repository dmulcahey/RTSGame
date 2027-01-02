#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static bool DockAvailable(DuelView v,int worker,ShoreSite p)
        {
            var sea=p.At(1);
            return !v.Layout.Coast.TryDock(sea.X,sea.Y,out _) &&
                !v.Layout.Coast.TryDock(sea.X,sea.Y,out _,heading:p.Heading) &&
                RidgeFleet.CanLaunch(v.Layout,p,v.Seat) &&
                RidgeSiting.Probe(v,worker,Hull.Dock,p.X,p.Y,p.Heading).Length==0;
        }

        internal static System.Collections.Generic.IEnumerable<ShoreSite> DockCandidates(DuelView v,Contact hand)
        {
            var map=v.Layout;
            return map.Coast.Beaches(hand.X,hand.Y,dock:true)
                .OrderByDescending(p=>map.MainlandAccess(v.HomePad,p.Service.X,p.Service.Y))
                .ThenBy(p=>(long)(p.X-hand.X)*(p.X-hand.X)+(long)(p.Y-hand.Y)*(p.Y-hand.Y))
                .Where(p=>DockAvailable(v,hand.Id,p));
        }

        internal static bool DockFootprint(RidgeMap map,RidgeSite box,ShoreSite p)
        {
            // An oblique berth rounds the centre once, then encloses each
            // projected half-axis outward. Lip corners round independently.
            ref readonly var basis=ref RidgeHeading.At(p.Heading);
            int arm=p.Pier.DockHalf, depth=(p.Pier.WetLength+p.Pier.DryLength)/2;
            double c=Math.Abs(basis.SiteCos),s=Math.Abs(basis.SiteSin);
            int Bound(int a,int b)=>(int)Math.Ceiling(a*c+b*s);
            return box.Heading==p.Heading && (box.X,box.Y)==p.At(p.Pier.Offset) &&
                (box.LocalHalfX,box.LocalHalfY)==(arm,depth) &&
                (box.HalfX,box.HalfY)==(Bound(arm,depth),Bound(depth,arm)) &&
                RidgeSiting.TryShore(map,box,out var lip) && (lip.X,lip.Y,lip.Heading)==(p.X,p.Y,p.Heading);
        }

        // A body must be able to occupy the real dry apron before it
        // can hold construction or trigger a visible placement warning.
        private static System.Collections.Generic.IEnumerable<(int X,int Y)> ApronStands(
            DuelView v,ShoreSite p,RidgeSite site)
        {
            foreach(int depth in new[]{2,3,1,4})
            foreach(int side in new[]{0,-1,1,-2,2,-3,3})
            {
                var q=p.At(-p.Pier.DryLength*depth/4,p.Pier.DockHalf*side/4);
                if(RidgeConvoy.Fits(v.Layout,Hull.Worker,q.X,q.Y) &&
                    Duel.BlocksFoundation(site,v.Own,Hull.Worker,q.X,q.Y,0)) yield return q;
            }
        }

        private const int WorkRun=6000, RallyDistance=54000;
        // The apron can face along the slope. A valid door can be beside
        // the central service socket and its approach need not be axial.
        private static bool DockCrew(DuelView v,ShoreSite p,out (int X,int Y) walk,out (int X,int Y) plug)
        {
            var map=v.Layout;
            var site=RidgeSiting.Site(map,0,v.Seat,Hull.Dock,p.X,p.Y,p.Heading);
            var faces=RidgeSiting.WorkFaces(map,site).Where(q=>
                RidgeConvoy.Fits(map,Hull.Worker,q.X,q.Y)).ToArray();
            foreach(var face in faces)
            for(int i=0;i<8;i++)
            {
                ref readonly var axis=ref RidgeHeading.At((p.Heading+i*RidgeHeading.Turn/8)%RidgeHeading.Turn);
                int x=face.X-(int)Math.Round(WorkRun*axis.Sin),y=face.Y+(int)Math.Round(WorkRun*axis.Cos);
                // Reject starts closer to another face. Allow one mm only
                // for rounding an oblique six-metre displacement.
                if(faces.Any(q=>(long)(x-q.X)*(x-q.X)+(long)(y-q.Y)*(y-q.Y)<(WorkRun-1)*(WorkRun-1)) ||
                    Duel.BlocksFoundation(site,v.Own,Hull.Worker,x,y,0) ||
                    !RidgeConvoy.Fits(map,Hull.Worker,x,y) ||
                    !RidgeConvoy.Clear(map,Hull.Worker,x,y,face.X,face.Y)) continue;
                foreach(var q in ApronStands(v,p,site))
                {
                    if(!map.Visible(x,y,q.X,q.Y)) continue;
                    walk=(x,y); plug=q;
                    return true;
                }
            }
            walk=plug=default;
            return false;
        }

        private static ShoreSite DockTrialShore(DuelView v,Contact worker,
            out (int X,int Y) walk,out (int X,int Y) plug)
        {
            foreach(var s in DockCandidates(v,worker))
            {
                var rally=s.At(RallyDistance);
                if(RidgeFleet.Clear(v.Layout,v.Seat,s.Berth.X,s.Berth.Y,rally.X,rally.Y) &&
                    DockCrew(v,s,out walk,out plug)) return s;
            }
            throw new InvalidOperationException($"No dry approach and clear slip for seat {v.Seat} on {v.Layout.Code}");
        }

        // Only the two completed shipyards are staged. Keep a single
        // authoritative purse and count queued hulls on the next report.
        private static void FleetProduction(int seat,RidgeMap map)
        {
            var cfg=Preset((GridField("startAlloy"),1500),(GridField("weatherTicks"),0),(GridField("fog"),0),
                (GridField("basePower"),8),(GridField("baseCompute"),4));
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,map);
            Order(d,0,Maneuver.Commit,1);
            Order(d,1,Maneuver.Commit,1);
            d.Step();
            int Open()
            {
                using var options=DockCandidates(d.View(seat),Own(d,seat,Hull.Worker)).GetEnumerator();
                Require(options.MoveNext(),$"{map.Code} seat {seat} needs two distinct working slips");
                var shore=options.Current;
                return d.StageEstuaryDock(seat,shore);
            }
            int first=Open(),second=Open();
            var brain=Duel.TrialOpponent();
            int sent=0;
            void Decide()=>brain(d.View(seat),(owner,order)=>
            {
                if(order.Action!=Maneuver.Train || order.Unit!=first && order.Unit!=second) return false;
                if(!d.Apply(owner,order)) return false;
                sent++;
                return true;
            });
            Decide();
            var paid=new[]{Actor(d,seat,first),Actor(d,seat,second)}.SelectMany(c=>c.Jobs).ToArray();
            Require(sent==2 && paid.Length==2 && paid.Count(j=>j.Kind==Hull.Skimmer)==1 &&
                paid.Count(j=>j.Kind==Hull.Cutter)==1 && d.View(seat).Stock==cfg.StartAlloy-paid.Sum(j=>j.Alloy),
                $"seat {seat} paid {sent} hulls across two open yards");
            Decide();
            Require(sent==2,"Duplicate order on a paid slip");
            Scenario.ObserveOutcome($"dock/parallel-production/{(map.Span==RidgeMap.CompactInset ? "C" : "W")}-seat-{seat}",
                new { Seat=seat, map.SurveyStamp, MapSpan=map.Span, FirstDock=first, SecondDock=second, d.Tick,
                     Paid=paid.Sum(j=>j.Alloy), Orders=sent }, casePrefix: "ESTUARY.");
            Console.WriteLine($"PASS seat={seat} parallel shipyards={sent} paid={paid.Sum(j=>j.Alloy)}");
        }

        // A proposed height is transient until navigation is rebuilt.
        // Exercise an initially gentle tile in *both* directions without
        // admitting a made-up survey or mutating the shared reference.
        private static void TrialApronGrade(RidgeMap map)
        {
            var coast=map.Coast;
            const int pitch=RidgeMap.ReliefPitch;
            const int tile=(1<<RidgeTileRanges.Shift)/pitch*pitch;
            int columns=(coast.Right-coast.Left+pitch-1)/pitch+1;
            for(int t=coast.Top;t+tile<coast.Bottom;t+=tile)
            for(int l=coast.Left;l+tile<coast.Right;l+=tile)
            {
                int x=l+tile/2,y=t+tile/2;
                if(t+tile>=coast.ShelfTop || !coast.Dry(x,y,pitch,pitch)) continue;
                int z=coast.CoastalVertex(x,y);
                bool flat=true;
                for(int row=t;row<=t+tile && flat;row+=pitch)
                for(int col=l;col<=l+tile;col+=pitch)
                    if(Math.Abs(coast.CoastalVertex(col,row)-z)>RidgeMap.CliffRise/4){flat=false;break;}
                int wall=map.Scale.Wall(Hull.Worker);
                bool Open()=>map.GroundPassage(x,y,x,y,wall,wall,map.TurnGrade(Hull.Worker));
                if(!flat || !Open()) continue;
                int cell=(y-coast.Top)/pitch*columns+(x-coast.Left)/pitch;
                var edited=new RidgeCoast.Fan(default,(x,y));
                edited.Edit(x,y,cell,z,z+2*RidgeMap.CliffRise);
                coast.SetFan(edited,true);
                try
                {
                    Require(!Open(),"A stale flat tile hid the new cliff");
                }
                finally { coast.SetFan(edited,false); }
                Require(Open() && coast.CoastalVertex(x,y)==z,"A rejected trial poisoned the restored grade");
                return;
            }
            throw new InvalidOperationException("Missing gentle coastal tile for stale-grade control");
        }

        // An isolated boulder inside one rear quarter leaves the lip,
        // centreline, opposite stand and shipping lane intact. Checking
        // only the corners, the best crew route or the wet mouth misses it.
        private static void TrialApronIntrusion(RidgeMap map,ShoreSite p,RidgeSite lot)
        {
            var coast=map.Coast;
            const int pitch=RidgeMap.ReliefPitch;
            int columns=(coast.Right-coast.Left+pitch-1)/pitch+1;
            var sample=p.At(-p.Pier.DryLength/2,p.Pier.DockHalf/2);
            int i=(sample.X-coast.Left+pitch/2)/pitch,j=(sample.Y-coast.Top+pitch/2)/pitch;
            int x=coast.Left+i*pitch,y=coast.Top+j*pitch;
            int before=coast.CoastalVertex(x,y),after=RidgeCoast.BankHeight+RidgeSite.MaxRetainingDepth+1;
            var rear=p.At(-p.Pier.DryLength);
            var edit=new RidgeCoast.Fan(p,p.Service);
            Require(map.Fits(lot) && lot.CoversVertex(x,y) && coast.Dry(x,y,0,0) &&
                p.Along(x,y)<0 && before<=RidgeCoast.BankHeight,"No enclosed dry boulder witness");
            edit.Edit(x,y,j*columns+i,before,after);
            coast.SetFan(edit,true);
            try
            {
                Require(map.Grade(x,y)==after && map.Grade(rear.X,rear.Y)<=RidgeCoast.BankHeight &&
                    RidgeSiting.WorkFaces(map,lot).Any() && RidgeFleet.ServiceSlip(map,p,lot) &&
                    !map.Fits(lot),"One clear work face disguised a buried apron");
            }
            finally { coast.SetFan(edit,false); }
            Require(coast.CoastalVertex(x,y)==before && map.Fits(lot),"Trial spoiled a working berth");
        }

        // A dry projection at the lip and an axial sounding do not prove
        // a working port. Exercise an occupied opening, both native shells
        // and a shelf that passes the old rear-strip test beside a cliff.
        internal static void OccupiedDock()
        {
            var cfg=RidgeConfig.Standard;
            // Signed Stage C supplied this ordinary geology. Generate and
            // authorize a new paired match, without substituting any actors.
            Require(RidgeMap.TryRollBoard(-288792590,false,cfg.CoverCount,null,out var survey),
                "Lost the ordinary occupied coast regression");
            TrialApronGrade(survey);
            survey=survey.WithPrivateDeposits();
            foreach(var side in new[]{Side.Custodians,Side.FarShore})
            {
                const int seat=0;
                var d=Scenario.Open(Arena.Ridge,side,RidgeSeats.OtherFaction(side),cfg,false,survey);
                Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Dock readiness");
                d.Step();
                string outcome=$"dock/occupied-{(side==Side.Custodians ? "custodians" : "far-shore")}";
                using var gameplay=Scenario.TimedGameplay(d,outcome,casePrefix: "ESTUARY.DuelChecks.DockOrders");
                var v=d.View(seat);
                var hand=Own(d,seat,Hull.Worker);
                var map=v.Layout;
                var shores=map.Coast.Beaches(hand.X,hand.Y,true);
                var before=SeatPacket(d.View(1-seat));
                RidgeSite Lot(ShoreSite p)=>RidgeSiting.Site(map,0,seat,Hull.Dock,p.X,p.Y,p.Heading);
                Directive Build(ShoreSite p)=>new Directive(Maneuver.PlaceDock,hand.Id,p.X,p.Y,p.Heading);
                // Independent of the candidate selector. Find a real launch
                // mouth with a worker on dry ground and rock above the roof.
                bool cliff=false;
                foreach(var p in shores)
                {
                    var lot=Lot(p);
                    var step=p.Service;
                    if(!map.SiteObstaclesClear(lot) ||
                        map.Grade(step.X,step.Y)<=RidgeCoast.BankHeight+map.Scale.Site(Hull.Dock).Height ||
                        !map.Visible(step.X,step.Y,p.X,p.Y) || !RidgeConvoy.Fits(map,Hull.Worker,step.X,step.Y) ||
                        !RidgeFleet.CanLaunch(map,p,seat)) continue;
                    var corner=p.At(-p.Pier.DryLength);
                    if(map.Grade(corner.X,corner.Y)<=RidgeCoast.BankHeight+RidgeSite.MaxRetainingDepth) continue;
                    Require(!map.Fits(lot) && RidgeSiting.Probe(v,hand.Id,Hull.Dock,p.X,p.Y,p.Heading).Length!=0 &&
                        !d.Apply(seat,Build(p)) && d.View(seat).Stock==v.Stock &&
                        before.SequenceEqual(SeatPacket(d.View(1-seat))),"A walkable cliff buried a paid dock");
                    cliff=true;
                    break;
                }
                Require(cliff,"No genuine cliff negative control");
                bool cleared=false;
                foreach(var p in DockCandidates(v,hand))
                {
                    var lot=Lot(p);
                    var known=RidgeSiting.ForPlacement(v,lot);
                    var faces=RidgeSiting.WorkFaces(known,lot).ToArray();
                    var path=faces.Select(q=>Duel.FieldRoute(hand.X,hand.Y,q.X,q.Y,known)).FirstOrDefault(r=>r!=null);
                    if(path==null) continue;
                    TrialApronIntrusion(known,p,lot);
                    var bearing=p.Strip(-p.Pier.DryLength,-p.Pier.DryLength/2,p.Pier.DockHalf);
                    Require(!map.Coast.OverlapsWater(bearing) && bearing.Grade(map).High<=RidgeCoast.BankHeight &&
                        d.Apply(seat,Build(p)) && d.View(seat).Stock==v.Stock-cfg.Price(Hull.Dock),
                        "Unsupported sill or wrong dock payment");
                    Order(d,seat,Maneuver.Found,0,(int)WorksAction.Commission);
                    foreach(var w in v.Units.Where(c=>c.Seat==seat && c.Kind==Hull.Worker && c.Id!=hand.Id))
                        Scenario.Order(d,seat,new Directive(Maneuver.Gather,w.Id,RidgeLayout.HomeNode(v.HomePad),
                            flags:OrderFlags.Direct));
                    Contact? Kind(Hull kind)=>d.View(seat).Units.FirstOrDefault(c=>c.Seat==seat && c.Kind==kind);
                    int walk=(int)Math.Ceiling(RidgeStanding.RouteLength(hand.X,hand.Y,path)*Duel.Rate/hand.Speed);
                    int duration=cfg.Duration(Hull.Dock);
                    Until(d,2*walk+duration,()=>Kind(Hull.Dock)?.BuildTicks==0,"No paid port on a real worker route");
                    var dock=Kind(Hull.Dock)!;
                    var installed=d.View(seat);
                    var wall=installed.Layout.Structures.Single(b=>b.Id==dock.Id);
                    var crew=Actor(d,seat,hand.Id);
                    Require(DockFootprint(installed.Layout,wall,p) && faces.Contains((crew.X,crew.Y)) &&
                        RidgeConvoy.Fits(installed.Layout,Hull.Worker,crew.X,crew.Y),
                        "Crew trapped in the completed dock or wrong footprint");
                    int cash=installed.Stock;
                    Order(d,seat,Maneuver.Train,dock.Id,(int)Hull.Skimmer);
                    Require(d.View(seat).Stock==cash-cfg.Price(Hull.Skimmer) && installed.Delivered>0,
                        "Launch lacked delivered resources or payment");
                    Order(d,seat,Maneuver.March,hand.Id,hand.X,hand.Y);
                    Until(d,2*cfg.Duration(Hull.Skimmer),()=>Kind(Hull.Skimmer)!=null,"Blocked slip");
                    var ship=Kind(Hull.Skimmer)!;
                    Require((ship.X,ship.Y)==p.Berth,"Skimmer bypassed its berth");
                    bool mouth=false;
                    int stop=d.Tick+2*Duel.Rate*(p.Pier.ExitDistance+p.Marine.Separation)/ship.Speed;
                    while(d.Tick<stop && Math.Abs(p.Across(ship.X,ship.Y))<p.Marine.HullRadius)
                    {
                        d.Step();
                        ship=Actor(d,seat,ship.Id);
                        if(p.Along(ship.X,ship.Y)>=p.Pier.ExitDistance-1) mouth=true;
                        Require(mouth || Math.Abs(p.Across(ship.X,ship.Y))<=1,"Turn started inside the dock");
                    }
                    crew=Actor(d,seat,hand.Id);
                    Require(mouth && Math.Abs(p.Across(ship.X,ship.Y))>=p.Marine.HullRadius &&
                        wall.Distance(crew.X,crew.Y)>wall.LocalHalfX,"Dock trapped builder or departure");
                    Scenario.ObserveOutcome(outcome,
                        new { Seat=seat, map.SurveyStamp, MapSpan=map.Span, Faction=v.Own.ToString(), d.Tick,
                             Dock=Kind(Hull.Dock)!.Id, Ship=ship.Id, ClearedMouth=mouth }, casePrefix: "ESTUARY.");
                    Console.WriteLine($"PASS {map.Code} {side} rejected cliff, paid dock {p.X}/{p.Y}/{p.Heading}, " +
                        $"released crew and cleared skimmer turn at {d.Tick}");
                    cleared=true;
                    break;
                }
                Require(cleared,"No usable working port on the occupied survey");
            }
        }

        internal static void DockOrders()
        {
            OccupiedDock();
            var cfg=Preset((GridField("startAlloy"),1200),(GridField("startingWorkers"),2),
                (GridField("startingGuards"),0),(GridField("weatherTicks"),0));
            foreach(bool compact in new[]{false,true})
            foreach(int seat in new[]{0,1})
            {
                var land=RidgeMap.Generate(68231,compact);
                // Two working shipyards require independent slips. The east
                // compact cove has one. Keep both occupied construction
                // challenges there and use the open east coast for two yards.
                if(compact==(seat==0)) FleetProduction(seat,land);
                var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,land);
                Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Coastal readiness");
                d.Step();
                var opening=d.View(seat);
                int hq=Own(d,seat,Hull.Base).Id;
                var crew=opening.Units.Where(c=>c.Seat==seat && c.Kind==Hull.Worker).ToArray();
                int worker=crew[0].Id, obstruction=crew[1].Id;
                var s=DockTrialShore(opening,crew[0],out var walk,out var plug);
                var choice=new Directive(Maneuver.PlaceDock,worker,s.X,s.Y,s.Heading);
                var other=new Directive(Maneuver.PlaceDock,obstruction,s.X,s.Y,s.Heading);
                // Limit the timed walk to its final six metres. All work,
                // reservations, payments and deployment use normal orders.
                d.StageReach(worker,walk);
                d.StageReach(obstruction,plug);
                string outcome=$"dock/{(compact ? "compact" : "wide")}-seat-{seat}";
                using var gameplay=Scenario.TimedGameplay(d,outcome,casePrefix: "ESTUARY.DuelChecks.DockOrders");
                var hidden=SeatPacket(d.View(1-seat));
                var bad=s.At(1);
                Require(!d.Apply(seat,new Directive(Maneuver.PlaceDock,worker,bad.X,bad.Y,s.Heading)) &&
                    !d.Apply(1-seat,choice) && d.Apply(seat,choice) && d.Apply(seat,choice) &&
                    !d.Apply(seat,other) && hidden.SequenceEqual(SeatPacket(d.View(1-seat))),
                    "Unauthorized, overlapping or revealed dock reservation");
                var paid=ShelterPacket(d,seat);
                var builder=paid.Units.Single(u=>u.Id==worker);
                Require(builder.Placement && builder.PlannedKind==Hull.Dock &&
                    (builder.PlannedX,builder.PlannedY,builder.PlannedHeading)==(s.X,s.Y,s.Heading) &&
                    !builder.RouteHeld && builder.PaidAlloy==180 &&
                    paid.Stock==1020 && paid.Layout.Structures.All(b=>b.Kind!=Hull.Dock),
                    "The dock was free, moved, double charged or committed before arrival");
                Order(d,seat,Maneuver.Stop,worker);
                Require(d.View(seat).Stock==1200 && d.Apply(seat,choice),"Lost dock dispatch refund");
                Advance(d,130);
                var held=d.View(seat);
                var h=Actor(d,seat,worker);
                Require(held.Stock==1020 && held.Units.All(u=>u.Kind!=Hull.Dock) &&
                    h.State==Work.Build && h.PaidAlloy==180 && h.Placement && h.FoundationId==0 &&
                    h.RouteHeld && h.Standby==Standby.NoLane &&
                    (h.PlannedX,h.PlannedY,h.PlannedHeading)==(s.X,s.Y,s.Heading),
                    "An occupied apron advanced construction or released its paid reservation");
                Order(d,seat,Maneuver.Stop,worker);
                Require(d.View(seat).Stock==1200 && !Actor(d,seat,worker).Placement &&
                    d.Apply(seat,choice),"The blocked crew could not refund and reserve again");
                d.Step();
                Require(Actor(d,seat,worker).RouteHeld && d.View(seat).Stock==1020,
                    "The occupied apron did not hold the new reservation");
                d.StrikeSite(obstruction);
                Until(d,Duel.Rate+1,()=>d.View(seat).Units.Any(c=>c.Kind==Hull.Dock),
                    "A paid reservation did not resume when the apron cleared");
                var started=ShelterPacket(d,seat);
                var pier=started.Units.Single(u=>u.Kind==Hull.Dock);
                var box=started.Layout.Structures.Single(b=>b.Id==pier.Id);
                int id=pier.Id;
                Require((pier.X,pier.Y,pier.Heading)==(s.X,s.Y,s.Heading) &&
                    (pier.FaceX!=0 || pier.FaceY!=0) && RidgeConvoy.Bearing(pier.FaceX,pier.FaceY)==s.Heading &&
                    DockFootprint(started.Layout,box,s) &&
                    pier.BuildTotal==450 && pier.BuildTicks==449 && started.Stock==1020 &&
                    !d.Apply(seat,new Directive(Maneuver.Train,id,(int)Hull.Ferry)),
                    "Wrong dock footprint, construction quote or premature shipbuilding");
                Order(d,seat,Maneuver.Stop,worker);
                Advance(d,5);
                Require(Actor(d,seat,id).BuildTicks==449 && d.View(seat).Stock==1020,
                    "An abandoned committed dock progressed or yielded a refund");
                Order(d,seat,Maneuver.ResumeSite,worker,id);
                Advance(d,449);
                var built=Actor(d,seat,id);
                Require(built.BuildTicks==0 && built.Health==600 && d.View(seat).Stock==1020,
                    "Dock failed to resume or charged a second fee");

                Require(!d.Apply(seat,new Directive(Maneuver.Train,hq,(int)Hull.Cutter)) &&
                    !d.Apply(seat,new Directive(Maneuver.Train,id,(int)Hull.Patrol)) &&
                    !d.Apply(seat,new Directive(Maneuver.Rally,id,s.Service.X,s.Service.Y)),
                    "Training or rally crossed the shoreline");
                var rally=s.At(RallyDistance);
                Order(d,seat,Maneuver.Rally,id,rally.X,rally.Y);
                Order(d,seat,Maneuver.Train,id,(int)Hull.Skimmer);
                Order(d,seat,Maneuver.Train,id,(int)Hull.Cutter);
                var offered=ShelterPacket(d,seat);
                var jobs=offered.Units.Single(u=>u.Id==id).Jobs;
                Require(jobs.Length==2 && jobs[0].Alloy==60 && jobs[1].Alloy==130 && offered.Stock==830 &&
                    RidgeRecruitment.From(offered).Occupied==4,"Naval jobs escaped payment or population");
                Order(d,seat,Maneuver.CancelJob,id,jobs[1].Id);
                Require(!d.Apply(seat,new Directive(Maneuver.CancelJob,id,jobs[1].Id)) &&
                    d.View(seat).Stock==960 && Actor(d,seat,id).QueueTicks==240,"Tail cancellation rewrote launch");
                Advance(d,240);
                var launched=ShelterPacket(d,seat).Units.Single(c=>c.Kind==Hull.Skimmer);
                Require(At(launched,s.Berth) && (launched.TargetX,launched.TargetY)==rally &&
                    launched.Crew.Lineage==launched.Id && launched.Crew.Members==5,
                    "Ship spawned away from its dock or lost its crew or water rally");
                Order(d,seat,Maneuver.Stop,launched.Id);
                Order(d,seat,Maneuver.Train,id,(int)Hull.Ferry);
                Advance(d,334);
                var stuck=ShelterPacket(d,seat);
                var line=stuck.Units.Single(c=>c.Id==id);
                Require(line.State==Work.Blocked && line.QueueTicks==0 && line.Jobs.Single().Kind==Hull.Ferry &&
                    stuck.Stock==870 && stuck.Units.All(c=>c.Kind!=Hull.Ferry) &&
                    RidgeRecruitment.From(stuck).Occupied==4,"Blocked berth lost its ticket or launched on top of a ship");
                March(d,seat,launched.Id,rally);
                Advance(d,560);
                var clear=ShelterPacket(d,seat);
                Require(At(clear.Units.Single(u=>u.Id==launched.Id),rally) &&
                    clear.Units.Count(c=>c.Kind==Hull.Ferry)==1 &&
                    clear.Units.Single(c=>c.Id==id).Queued==0 && clear.Stock==870 &&
                    RidgeRecruitment.From(clear).Occupied==4,"Reopened slip failed to launch exactly one paid crew");
                d.StrikeSite(hq);
                d.Step();
                Require(d.Winner==1-seat && Actor(d,seat,id).Health>0,"A dock alone prevented defeat");
                Scenario.ObserveOutcome(outcome,
                    new { Seat=seat, opening.Layout.SurveyStamp, MapSpan=opening.Layout.Span, Dock=id, d.Tick, d.Winner, clear.Stock,
                         Ferries=clear.Units.Count(c=>c.Kind==Hull.Ferry), DockHealth=Actor(d,seat,id).Health }, casePrefix: "ESTUARY.");
                Console.WriteLine($"PASS {opening.Layout.Code} seat {seat} dock {s.X}/{s.Y} escrow, blocked dry face, resume, launch, paid blockage, exact rally and land loss");
            }
        }
    }
}
