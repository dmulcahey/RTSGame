#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        private static void CheckOpeningCrew(DuelView v,string label)
        {
            var home=RidgeHomestead.FoundingHQ(v,v.Seat)!;
            var map=v.Layout;
            Require(home!=null && home.Scale.PhysicalRevision==map.Scale.PhysicalRevision && map.FreePlacement &&
                v.Config.Digest==RidgeConfig.Standard.Digest && v.Config.Capacity==RidgeCapacity.InitialMobile,
                "New game did not deploy the active rules "+label);
            Require(v.Units.All(c=>c.Seat==v.Seat && c.Faction==v.Own) &&
                map.Structures.All(s=>s.Seat==v.Seat),"Opening privacy "+label);
            Require(v.Units.Length==2+v.Config.StartingWorkers+v.Config.StartingGuards,
                "Missing deployment units "+label);
            var site=new RidgeSite(home!);
            Require(site.LocalHalfX==RidgeScale.For(v.Own,Hull.Base).HalfX &&
                site.LocalHalfY==RidgeScale.For(v.Own,Hull.Base).HalfY &&
                site.Foundation(map).Supported,"HQ geometry or grade "+label);
            foreach(var c in v.Units)
            {
                if(!RidgeStats.Mobile(c.Kind)) continue;
                Require(RidgeHomestead.CanPlaceCrew(v,c.Id,c.X,c.Y),
                    $"Overlap {c.Kind} #{c.Id} ({c.X},{c.Y}) {label}");
            }
        }

        // These are live commands before either player commits. The other
        // seat's private starting point is used as a deliberately bad guess.
        private static void FreeOpening(Duel d,int seat)
        {
            using var recording=Scenario.Record(d,11,7);
            var v=d.View(seat);
            var away=d.View(1-seat);
            var home=RidgeHomestead.FoundingHQ(v,seat)!;
            var rival=RidgeHomestead.FoundingHQ(away,1-seat)!;
            var original=v.Units.Single(c=>c.Kind==Hull.Lead);
            Require(d.Apply(seat,new Directive(Maneuver.FoundHome,0,rival.X,rival.Y)),
                "An opponent's private home changed a preview");
            Require(d.Apply(1-seat,Ready) && d.Apply(seat,Ready) && !d.BothReady &&
                d.View(seat).DeploymentConflict && d.View(1-seat).DeploymentConflict,
                "Simultaneous overlap must reopen both private choices");
            Require(d.Tick==0 && d.View(seat).Stock==v.Stock && d.View(seat).Units.Length==v.Units.Length,
                "Conflict consumed resources or started play");

            // Deliberately leave the suggested base perimeter. No automatic
            // nearest legal location or restored default heading is acceptable.
            int heading=seat==0 ? 137 : 2903;
            RidgeHomestead? plan=null;
            for(int y=v.Layout.Bottom-14000;y>v.Layout.Top && plan==null;y-=8000)
            for(int x=26000;x<v.Layout.Margin-13000;x+=8000)
            {
                int px=OriginX+(seat==0 ? -x : x);
                if(Math.Abs(px-home.X)<35000 || Math.Abs(y-home.Y)<25000) continue;
                var probe=RidgeHomestead.Survey(v,px,y,heading);
                if(probe.Allowed) { plan=probe; break; }
            }
            if(plan==null) throw new Exception("Free placement needs supported ground");
            var site=plan.Site;
            Require(d.Apply(seat,new Directive(Maneuver.FoundHome,0,site.X,site.Y,heading)),
                "Free heading refused");
            var actor=RidgeHomestead.FoundingHQ(d.View(seat),seat)!;
            Require((actor.X,actor.Y,actor.Heading)==(site.X,site.Y,heading) && actor.Id==home.Id,
                "HQ was shifted or replaced");
            var active=d.View(seat);
            Require(RidgeHomestead.CanPlaceCrew(active,original.Id,original.X,original.Y) &&
                d.Apply(seat,new Directive(Maneuver.FoundHome,original.Id,original.X,original.Y,flags:OrderFlags.Exact)),
                "A remote independent lead deployment was refused");
            Require(!d.Apply(seat,new Directive(Maneuver.FoundHome,original.Id,site.X,site.Y,flags:OrderFlags.Exact)),
                "Crew inside the HQ");
            Require(d.Apply(seat,Ready) && d.Apply(1-seat,Ready) && d.BothReady &&
                !d.View(seat).DeploymentConflict,"Corrected plans did not start");
            d.Step();
            var fork=RecordedMatch.Decode(recording.Capture().Encode());
            fork.Verify();
            var resumed=fork.Fork(1).View(seat);
            Require(RidgeHomestead.FoundingHQ(resumed,seat)!.Heading==heading &&
                resumed.Units.Any(c=>c.Id==original.Id && (c.X,c.Y)==(original.X,original.Y)),
                "Restore moved an exact deployment");
        }

        // Select one physically distinct, reachable slip per surveyed start.
        // Measure the same worker's route to every alternative using only
        // this report, then issue the exact march for its own home.
        private static (int id,(int X,int Y) target) HomeSlip(DuelView view,string label)
        {
            var field=view.Layout;
            var coast=field.Coast!;
            int seat=view.Seat,bank=view.BankOf(seat),home=CandidateSlot(bank,view.HomePad);
            int id=RidgeHomestead.OpeningId(seat,SlotCount-1);
            var unit=view.ReportedContact(id)!;
            var lengths=new int[RidgeMap.StartsPerBank];
            var lots=new System.Collections.Generic.List<RidgeSite>();
            var target=(X:0,Y:0);
            for(int slot=0;slot<lengths.Length;slot++)
            {
                var anchor=field.Pad(Candidate(bank,slot));
                long Near(ShoreSite p)
                {
                    long dx=anchor.X-p.Service.X,dy=anchor.Y-p.Service.Y;
                    return dx*dx+dy*dy;
                }
                foreach(var dock in coast.Beaches(bank,anchor.X,anchor.Y,true).OrderBy(Near))
                {
                    var lot=RidgeSiting.Site(field,0,seat,Hull.Dock,dock.X,dock.Y,dock.Heading,bank);
                    if(lots.Any(other=>other.Overlaps(lot)) || !field.Fits(lot) ||
                        !RidgeFleet.CanLaunch(field,dock,seat) ||
                        !RidgeFleet.TryLanding(field,dock.X,dock.Y,out var beach)) continue;
                    var point=dock.Service;
                    var path=field.Route(unit.X,unit.Y,point.X,point.Y);
                    if(path==null) continue;
                    Require(RidgeFleet.TryRamp(field,beach.LandingBerth.X,beach.LandingBerth.Y,out var ramp) &&
                        ramp.Landing==beach.Landing && ramp.Region==bank && dock.Region==bank &&
                        RidgeSiting.TryShore(field,lot,out var lip) && lip.Exit==dock.Exit,
                        $"{label} seat={seat} slip={slot} unsupported landing or departure");
                    double distance=0;
                    var prev=(unit.X,unit.Y);
                    foreach(var p in path)
                    {
                        double dx=p.X-prev.X,dy=p.Y-prev.Y;
                        distance+=Math.Sqrt(dx*dx+dy*dy);
                        prev=p;
                    }
                    Require(prev==point,$"{label} seat={seat} slip={slot} route endpoint");
                    lengths[slot]=(int)Math.Ceiling(distance);
                    if(slot==home) target=point;
                    lots.Add(lot);
                    break;
                }
                Require(lots.Count==slot+1,$"{label} seat={seat} slip={slot} no reachable dock, landing and launch");
            }
            Console.WriteLine($"SLIPS {label} seat={seat} slot={home} worker={unit.X}/{unit.Y} distances={string.Join(",",lengths)}");
            return (id,target);
        }

        private static void CheckHomeSurvey(RidgeMap survey,string label)
        {
            Require(RidgeMap.TryBlueprint(survey.Blueprint(),out var round) && survey.Playable() &&
                round.Playable() && round.SameSurvey(survey),$"{label} public crossings, placements or survey round trip");
            long sight=RidgeConfig.Standard.Sight(Hull.Scout);
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            for(int a=0;a<RidgeMap.StartsPerBank;a++)
            {
                int pad=Candidate(bank,a);
                var p=survey.Pad(pad);
                var node=survey.Site(HomeNode(pad));
                Require(node.Seat==bank && node.Type==0 && node==round.Site(HomeNode(pad)) &&
                    survey.Coast.Dry(node.X,node.Y,0,0) && !survey.TidalBank(node.X,node.Y) &&
                    survey.Grade(p.X,p.Y)==round.Grade(p.X,p.Y),$"{label} home anchor bank={bank} slot={a}");
                for(int b=0;b<a;b++)
                {
                    var q=survey.Pad(Candidate(bank,b));
                    long dx=p.X-q.X,dy=p.Y-q.Y;
                    Require(dx*dx+dy*dy>sight*sight,$"{label} scout exposure bank={bank} slots={a}/{b}");
                }
            }
        }

        // Keep the sea walk independent. On the joined run the walking
        // worker occupied the nominal tower site at the first delivery.
        private static void WalkSlips(RidgeMap survey,int draw,string label)
        {
            var game=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,survey:survey,deployments:draw);
            var seats=Enumerable.Range(0,RidgeMap.Banks).ToArray();
            foreach(int seat in seats) Require(game.Apply(seat,Ready),"Sea readiness "+label);
            Require(game.BothReady,"Opening conflict "+label);
            foreach(int seat in seats) Order(game,seat,Maneuver.Found,0,(int)WorksAction.Commission);
            var jobs=seats.Select(seat=>HomeSlip(game.View(seat),label)).ToArray();
            int budget=0;
            foreach(int seat in seats)
            {
                var (id,p)=jobs[seat];
                var view=game.View(seat);
                budget=Math.Max(budget,(survey.Width+survey.Height)*1000*Rate/view.Config.Speed(Hull.Worker,view.Own));
                Scenario.Order(game,seat,new Directive(Maneuver.March,id,p.X,p.Y,flags:OrderFlags.Direct|OrderFlags.Exact));
            }
            int[] arrived=new int[seats.Length];
            int left=seats.Length;
            while(left>0 && game.Tick<budget)
            {
                game.Step();
                foreach(int seat in seats)
                {
                    if(arrived[seat]!=0) continue;
                    var (id,p)=jobs[seat];
                    var u=Actor(game,seat,id);
                    if(!At(u,p)) continue;
                    var view=game.View(seat);
                    Require(u.Health==u.Maximum && view.ReportedContact(id) is Contact c && c.Seat==seat &&
                        At(c,p) && RidgeVision.Current(view,p.X,p.Y) && game.SurveyedNorth(seat,p.X,p.Y),
                        $"Slip walk {label} seat={seat} report disagrees with host");
                    arrived[seat]=game.Tick;
                    left--;
                    Console.WriteLine($"WALK {label} seat={seat} slip={game.Tick}@{p.X}/{p.Y}");
                }
            }
            foreach(int seat in seats)
            {
                var (id,p)=jobs[seat];
                var u=Actor(game,seat,id);
                Require(arrived[seat]>0,$"Slip walk {label} seat={seat} stopped {u.X}/{u.Y}, expected {p.X}/{p.Y} at {game.Tick}");
            }
        }

        private static void SurveyOpportunities()
        {
            var failures=new System.Collections.Generic.List<Exception>();
            foreach(int seed in new[]{68231,615})
            foreach(bool compact in new[]{false,true})
            {
                var survey=RidgeMap.Generate(seed,compact);
                if(!RidgeMap.TryRollBoard(seed,compact,survey.CoverCount,null,out var fresh) || !fresh.SameSurvey(survey))
                    failures.Add(new Exception($"Seed {seed} compact={compact} rerolled {survey.Code} to {fresh.Code}"));
                try { CheckHomeSurvey(survey,$"seed={seed} compact={compact} code={survey.Code}"); }
                catch(Exception ex) { failures.Add(ex); Console.Error.WriteLine("SITES FAILED "+ex.Message); }
                for(int draw=0;draw<RidgeMap.PairedDrawCount;draw++)
                {
                    string label=$"seed={seed} compact={compact} code={survey.Code} v={RidgeMap.Version} draw={draw}";
                    try
                    {
                        WalkSlips(survey,draw,label);
                        OpportunityJourney(survey,draw,true,label);
                    }
                    catch(Exception ex)
                    {
                        Console.Error.WriteLine($"OPPORTUNITY FAILED {label} {ex.Message}");
                        failures.Add(new Exception(label,ex));
                    }
                }
            }
            if(failures.Count!=0) throw new AggregateException(failures);
            Console.WriteLine("PASS generated private openings, first loads, construction, crossings and high alloy access");
        }

        // Survey the LotPoint offsets, nearest first on the outboard
        // flank so construction never occupies the crossing approach. A
        // permitted placement can still be occupied. Check the same scaled
        // footprint the player sees, including the opening patrols.
        private static (int X,int Y)? OpportunityTower(DuelView v,Contact hq,int builder)
        {
            for(int offset=14383;offset<=36000;offset+=2997)
            foreach(int shift in new[]{-6231,13851,0,5991,-12201})
            {
                int x=hq.X+(v.Seat==0 ? -offset : offset), y=hq.Y+shift-847;
                var site=RidgeSiting.Site(v.Layout,0,v.Seat,Hull.Tower,x,y,bank:v.BankOf(v.Seat));
                if(RidgeSiting.Probe(v,builder,Hull.Tower,x,y).Length==0 &&
                    !RidgeSiting.InUse(v,site,builder)) return (x,y);
            }
            return null;
        }

        private static void OpportunityJourney(RidgeMap survey,int draw,bool travel,string label,bool crossing=false)
        {
            var game=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,survey:survey,deployments:draw);
            var initial=new[]{game.View(0),game.View(1)};
            var loaded=new int[initial.Length];
            var paid=new int[initial.Length];
            var credit=new int[initial.Length];
            var built=new int[initial.Length];
            var sites=new (int X,int Y)[initial.Length];
            var grades=new int[initial.Length];
            var bonus=new int[initial.Length];
            var seen=new int[initial.Length];
            var lanes=new System.Collections.Generic.List<(int seat,int id,string name,(int X,int Y) target)>();
            // The short route allowance covers one home delivery, a build and a
            // round trip across the inner district at configured worker speed.
            int buildLimit=20*Rate+game.Config.Duration(Hull.Tower);
            int budget=buildLimit;
            for(int seat=0;seat<initial.Length;seat++)
            {
                var v=initial[seat];
                CheckOpeningCrew(v,label);
                int home=HomeNode(v.HomePad),other=HomeNode(initial[1-seat].HomePad);
                Require(v.Remaining[home]>0 && v.Remaining[other]==-1 && v.SightMask==(1<<seat)
                    && v.ControlMask==(1<<seat) && game.Apply(seat,Ready),$"Opening sight/resources {seat}");
            }
            Require(game.BothReady,"Unmodified paired starts failed");
            // Same legal opening as OpeningDeliveries. ColdShop holds the Far
            // Shore return before commission. Civic stores supplement the
            // Custodian load, so compare delivery time separately from yield.
            for(int seat=0;seat<initial.Length;seat++)
                Order(game,seat,Maneuver.Found,0,(int)WorksAction.Commission);
            for(int seat=0;seat<initial.Length;seat++)
            {
                var v=initial[seat];
                var m=v.Layout;
                Order(game,seat,Maneuver.Gather,RidgeHomestead.OpeningId(seat,1),HomeNode(v.HomePad));
                if(!travel) continue;
                // Rank public dry alloy landings by actual elevation.
                // Stable ID order breaks ties without using a private report.
                var high=Enumerable.Range(SiteCount,m.DrySites-SiteCount)
                    .Where(i=>m.Site(i).Seat==seat && m.Site(i).Type==3)
                    .Select(i=>m.PickupAt(i,SlotCount/2)).OrderByDescending(p=>m.Grade(p.X,p.Y)).First();
                int sign=seat==0 ? -1 : 1;
                var patrols=v.Units.Where(u=>u.Kind==Hull.Patrol && u.Seat==seat).OrderBy(u=>u.Id).ToArray();
                int lip=OriginX+sign*(Bank+LaneHalfWidth/2);
                lanes.Add((seat,patrols[0].Id,"main",(lip,m.MainY)));
                lanes.Add((seat,patrols[1].Id,"bypass",(lip,m.BypassY)));
                lanes.Add((seat,patrols[2].Id,"alloy",high));
                grades[seat]=m.Grade(high.X,high.Y);
                Require(!RidgeVision.Current(v,high.X,high.Y) && !game.SurveyedNorth(seat,high.X,high.Y),
                    $"Unexpected opening sight of high bench {seat}");
                // Allow one full board width plus height for turns and traffic.
                budget=Math.Max(budget,(m.Width+m.Height)*1000*Rate/v.Config.Speed(Hull.Patrol,v.Own));
            }
            var arrived=new int[lanes.Count];
            int passing=crossing ? lanes.Single(l=>l.seat==1 && l.name=="main").id : 0;
            int held=0,resumed=0;
            foreach(var lane in lanes)
                Scenario.Order(game,lane.seat,new Directive(Maneuver.March,lane.id,lane.target.X,lane.target.Y,
                    flags:OrderFlags.Direct|OrderFlags.Exact));
            while(game.Tick<budget)
            {
                game.Step();
                for(int seat=0;seat<initial.Length;seat++)
                {
                    if(built[seat]!=0) continue;
                    int worker=RidgeHomestead.OpeningId(seat,1);
                    int builder=RidgeHomestead.OpeningId(seat,SlotCount);
                    var v=game.View(seat);
                    var crew=v.ReportedContact(worker)!;
                    if(loaded[seat]==0 && crew.Cargo>0)
                    {
                        Require(crew.Cargo==v.Config.Load(false) && v.HomeWorks.Online,
                            $"Pickup {seat} cargo {crew.Cargo} works {v.HomeWorks.Phase} tick {game.Tick}");
                        loaded[seat]=game.Tick;
                    }
                    if((paid[seat]==0 && game.Tick>20*Rate) || game.Tick>buildLimit)
                        throw new InvalidOperationException($"Seat {seat} worker {worker} at {crew.X}/{crew.Y} {crew.State} "+
                            $"tick {game.Tick} loaded {loaded[seat]} paid {paid[seat]} stock {v.Stock} works {v.HomeWorks.Phase}");
                    if(paid[seat]==0)
                    {
                        if(v.Delivered==0) continue;
                        paid[seat]=game.Tick;
                        int rack=v.Own==Side.Custodians ? v.Config.WorksRelease : 0;
                        int expected=(v.Config.Load(false)+rack)*v.Config.RecoveryRate(false)/100;
                        credit[seat]=v.Delivered;
                        Require(loaded[seat]>0 && crew.Cargo==0 && v.Delivered==expected &&
                            v.Stock==v.Config.StartAlloy+expected,
                            $"Seat {seat} expected +{expected} from load+rack, got +{v.Delivered}, stock {v.Stock}");
                        var hq=RidgeHomestead.FoundingHQ(v,seat)!;
                        Require(RidgeSiting.Probe(v,worker,Hull.Tower,hq.X,hq.Y).Length>0 &&
                            !game.Apply(seat,new Directive(Maneuver.PlaceTower,worker,hq.X,hq.Y)) &&
                            game.View(seat).Stock==v.Stock,"Invalid overlapping foundation was accepted or charged");
                        Require(v.ReportedContact(builder)?.State==Work.Idle,"Outboard worker already assigned");
                        // Keep independent route receipts even if no lot fits.
                        // A negative value always fails after both seats report.
                        var candidate=OpportunityTower(v,hq,builder);
                        if(!candidate.HasValue)
                        {
                            built[seat]=-1;
                            continue;
                        }
                        var lot=sites[seat]=candidate.Value;
                        var workerStart=v.ReportedContact(builder)!;
                        Order(game,seat,Maneuver.PlaceTower,builder,lot.X,lot.Y);
                        // Cover the actual path from this deployment. The
                        // return allowance also covers a local reroute around
                        // the patrol. Never budget a fixed district diameter.
                        int x=workerStart.X,y=workerStart.Y;
                        long distance=0;
                        foreach(var next in game.OrderedNorth(builder))
                        {
                            long dx=(long)next.X-x,dy=(long)next.Y-y;
                            distance+=(long)Math.Ceiling(Math.Sqrt(dx*dx+dy*dy));
                            x=next.X; y=next.Y;
                        }
                        int speed=v.Config.Speed(Hull.Worker,v.Own);
                        int travelTicks=checked((int)((2*distance*Rate+speed-1)/speed));
                        buildLimit=Math.Max(buildLimit,20*Rate+v.Config.Duration(Hull.Tower)+travelTicks);
                        budget=Math.Max(budget,buildLimit);
                        Require(game.View(seat).Stock==v.Stock-v.Config.Price(Hull.Tower),"Incorrect tower charge");
                    }
                    else if(v.Units.Any(u=>u.Seat==seat && u.Kind==Hull.Tower && At(u,sites[seat]) && u.BuildTicks==0 &&
                        new RidgeSite(u).Foundation(v.Layout).Supported)) built[seat]=game.Tick;
                    else if(crossing && seat==1 && resumed==0)
                    {
                        var patrol=v.ReportedContact(passing)!;
                        var foreman=v.ReportedContact(builder)!;
                        var site=RidgeSiting.Site(v.Layout,0,seat,Hull.Tower,sites[seat].X,sites[seat].Y,0,v.BankOf(seat));
                        var wall=v.Units.SingleOrDefault(u=>u.Seat==seat && u.Kind==Hull.Tower && At(u,sites[seat]));
                        int price=v.Config.Price(Hull.Tower);
                        // Observe the actual clearance independently of the siting predicate.
                        if(site.Distance(patrol.X,patrol.Y)<=v.Layout.Scale.Wall(patrol.Kind))
                        {
                            Require(wall==null,$"Foundation stranded passing patrol at tick {game.Tick}");
                            if(held==0 && foreman.RouteHeld && !Duel.IndustryOverlap(site,v,patrol))
                            {
                                Require(foreman.Placement && foreman.FoundationId==0 && foreman.PaidAlloy==price &&
                                    foreman.PlannedX==site.X && foreman.PlannedY==site.Y && RidgeSiting.InUse(v,site,builder),
                                    $"Waiting builder lost paid site or disclosed obstruction at tick {game.Tick}");
                                held=game.Tick;
                            }
                        }
                        else if(wall!=null)
                        {
                            Require(held>0 && foreman.FoundationId==wall.Id && wall.PaidAlloy==price,
                                $"Tower did not resume from escrow after the patrol cleared at tick {game.Tick}");
                            resumed=game.Tick;
                        }
                    }
                }
                for(int j=0;j<lanes.Count;j++)
                {
                    if(arrived[j]!=0) continue;
                    var (seat,id,name,p)=lanes[j];
                    var unit=Actor(game,seat,id);
                    if(unit.Health!=unit.Maximum || unit.AttackId>=0 || unit.FiringAt>=0)
                        throw new InvalidOperationException($"Contested probe {seat}/{name} at {unit.X}/{unit.Y} tick {game.Tick}");
                    if(At(unit,p))
                    {
                        var view=game.View(seat);
                        Require(view.ReportedContact(id) is Contact contact && contact.Seat==seat && At(contact,p) &&
                            RidgeVision.Current(view,p.X,p.Y) && game.SurveyedNorth(seat,p.X,p.Y),
                            $"Arrival or private sight mismatch {seat} {name} at {p.X}/{p.Y}");
                        arrived[j]=game.Tick;
                    }
                    else if(game.Tick%Rate==0 && name!="alloy")
                    {
                        // One real downhill point just beyond flat sight, checked
                        // against both the seat projection and host observation.
                        var view=game.View(seat);
                        int flat=RidgeAdvance.Sight(view,unit);
                        int x=unit.X+(seat==0 ? 1 : -1)*(flat+1);
                        int reach=RidgeTactics.Sight(view,unit,x,unit.Y);
                        if(reach<=flat || !view.Layout.FireLine(unit.X,unit.Y,x,unit.Y)) continue;
                        var observers=new RidgeVision.Observers(view);
                        bool actual=false;
                        while(observers.Next(out var source))
                            if(source.Id==id) actual=source.Covers(view,x,unit.Y);
                        Require(actual && RidgeVision.Current(view,x,unit.Y) && game.SurveyedNorth(seat,x,unit.Y),
                            $"Downhill sight mismatch {seat} tick {game.Tick}");
                        if(seen[seat]==0) seen[seat]=game.Tick;
                        bonus[seat]=Math.Max(bonus[seat],reach-flat);
                    }
                }
                if(built.All(t=>t!=0) && arrived.All(t=>t>0)) break;
            }
            for(int seat=0;seat<initial.Length;seat++)
            {
                var start=RidgeHomestead.FoundingHQ(initial[seat],seat)!;
                string times=string.Join(",",lanes.Select((lane,i)=>(lane,i)).Where(x=>x.lane.seat==seat)
                    .Select(x=>$"{x.lane.name}:{arrived[x.i]}@{x.lane.target.X}/{x.lane.target.Y}"));
                Console.WriteLine($"OPPORTUNITY {label} seat={seat} hq={start.X}/{start.Y} pickup={loaded[seat]} paid={paid[seat]} credit={credit[seat]} tower={built[seat]} site={sites[seat].X}/{sites[seat].Y} grade={grades[seat]} downhill={seen[seat]} bonus={bonus[seat]} routes={times}");
            }
            for(int seat=0;seat<initial.Length;seat++)
                if(built[seat]<0)
                    throw new InvalidOperationException($"No supported free outboard lot for seat {seat} after delivery {paid[seat]}");
                else if(built[seat]==0 || paid[seat]==0 || paid[seat]>20*Rate)
                {
                    var crew=Actor(game,seat,RidgeHomestead.OpeningId(seat,SlotCount));
                    throw new InvalidOperationException($"Seat {seat} paid {paid[seat]} tower {sites[seat]} at {game.Tick}, "+
                        $"worker {crew.Id} {crew.State} at {crew.X}/{crew.Y}");
                }
            for(int j=0;j<lanes.Count;j++)
                if(arrived[j]==0)
                {
                    var (seat,id,name,p)=lanes[j];
                    var unit=Actor(game,seat,id);
                    throw new InvalidOperationException($"Seat {seat} {name} patrol {id} stopped at {unit.X}/{unit.Y} "+
                        $"expected {p.X}/{p.Y} state {unit.State} tick {game.Tick}");
                }
            Require(!crossing || resumed>held && held>0,$"Missing patrol crossing witness: held={held}, resumed={resumed}");
            Require(!travel || grades.All(h=>h>=RidgeMap.ShelfRise) && bonus.All(mm=>mm>0),
                "Missing high alloy or actual downhill observation");
        }

        // An untouched recommendation should work from any starting slot.
        // Leave the patrols, lead and four idle neighbours exactly where they
        // spawned. A player can still deliberately obstruct the same trip.
        internal static void OpeningDeliveries()
        {
            const int seed=68231;
            var survey=ConvoyBoard(seed);
            int total=0;
            for(int draw=0;draw<RidgeMap.PairedDrawCount;draw++)
            for(int slot=1;slot<=SlotCount;slot++)
            {
                var d=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,
                    survey:survey,deployments:draw);
                Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.BothReady,"Default delivery readiness");
                for(int seat=0;seat<2;seat++) Order(d,seat,Maneuver.Found,0,1);
                var initial=new[]{d.View(0),d.View(1)};
                for(int seat=0;seat<2;seat++)
                    Order(d,seat,Maneuver.Gather,RidgeHomestead.OpeningId(seat,slot),HomeNode(initial[seat].HomePad));
                int[] loaded={0,0};
                for(int t=0;t<20*Duel.Rate;t++)
                {
                    d.Step();
                    for(int seat=0;seat<2;seat++)
                        if(loaded[seat]==0 && Actor(d,seat,RidgeHomestead.OpeningId(seat,slot)).Cargo>0)
                            loaded[seat]=d.Tick;
                    if(d.View(0).Delivered>0 && d.View(1).Delivered>0) break;
                }
                for(int seat=0;seat<2;seat++)
                {
                    int id=RidgeHomestead.OpeningId(seat,slot);
                    var a=Actor(d,seat,id);
                    Require(loaded[seat]>0 && d.View(seat).Delivered>0,
                        $"Draw {draw} seat {seat} worker {slot} pickup {loaded[seat]} tick {d.Tick} stalled at ({a.X},{a.Y}) to ({a.TargetX},{a.TargetY})");
                    foreach(var c in initial[seat].Units)
                        if(c.Id!=id && RidgeStats.Mobile(c.Kind))
                            Require(At(Actor(d,seat,c.Id),(c.X,c.Y)),"Unordered unit moved for a delivery");
                    total++;
                }
            }
            Console.WriteLine($"PASS {total} unassisted starting worker deliveries on the default layout");
            SurveyOpportunities();
        }

        // A remembered foundation remains useful for navigation. The player
        // may still send a worker to a lot they can no longer see, whether
        // the original occupant has gone or is waiting to be rediscovered.
        private static void RememberedLot()
        {
            var map=RidgeMap.Generate(68231,false);
            var d=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,
                CapacityRules(("startAlloy",2000),("Depot.ticks",30)),false,map);
            using var recording=Scenario.Record(d,30,5,seed:68231);
            CapacityStart(d);
            var crew=Own(d,0,Hull.Worker);
            var lot=ScaleLot(d,Hull.Depot,5700,137,1);
            var order=new Directive(Maneuver.PlaceDepot,crew.Id,lot.X,lot.Y,137,OrderFlags.Direct);
            bool Allowed(Duel game) => RidgeSiting.Probe(game.View(0),crew.Id,Hull.Depot,lot.X,lot.Y,137)=="";
            Require(Allowed(d),"Unexplored ground refused");
            int id=d.StageScaleActor(1,Hull.Depot,(lot.X,lot.Y),137);
            Require(!d.View(0).Units.Any(c=>c.Id==id) && Allowed(d),"Unseen lot blocked placement");
            d.StageReach(crew.Id,lot.ToWorld(-lot.LocalHalfX-5700,0));
            d.Step();
            Require(d.View(0).Units.Any(c=>c.Id==id) && !Allowed(d) && !d.Apply(0,order),
                "Occupied lot accepted in sight");
            d.StageReach(crew.Id,(crew.X,crew.Y));
            d.Step();
            var history=recording.Capture();
            history.Verify();
            var empty=Scenario.Fork(history,d.Tick);
            empty.StrikeSite(id);
            d.Step();
            empty.Step();
            Require(Actor(d,1,id).Health>0 && empty.View(1).Units.All(c=>c.Id!=id) &&
                SeatPacket(d.View(0)).SequenceEqual(SeatPacket(empty.View(0))),"Hidden destruction disclosed");
            foreach(var branch in new[]{d,empty})
            {
                var view=branch.View(0);
                Require(view.Units.All(c=>c.Id!=id) && view.Layout.Structures.Any(s=>s.Id==id) &&
                    Allowed(branch) && branch.Apply(0,order),"Remembered footprint vetoed a remote order");
                Require(branch.View(0).Layout.Structures.Any(s=>s.Id==id) &&
                    branch.View(0).Stock==view.Stock-view.Config.Price(Hull.Depot),
                    "Order erased route memory or did not reserve exactly one depot");
            }
            Require(SeatPacket(d.View(0)).SequenceEqual(SeatPacket(empty.View(0))),
                "Remote order revealed the occupant");
            Console.WriteLine("PASS live contact, stale memory and paired undisclosed construction sites");
        }

        internal static void ScaleOpenings()
        {
            RememberedLot();
            // Both generated widths and every initial draw. The normal constructor is
            // intentional here, no fixture switch can activate the new rules.
            int count=0;
            foreach(int seed in new[]{68231,615,890,0,1,7721})
            foreach(bool compact in new[]{false,true})
            {
                var map=RidgeMap.Generate(seed,compact);
                for(int starts=0;starts<RidgeMap.PairedDrawCount;++starts)
                {
                    var first=starts%2==0 ? Side.Custodians : Side.FarShore;
                    var d=new Duel(Arena.Ridge,first,first,survey:map,deployments:starts);
                    for(int seat=0;seat<2;seat++)
                    {
                        var view=d.View(seat);
                        CheckOpeningCrew(view,$"{seed} {map.Code} draw {starts} seat {seat}");
                        Require(view.Layout.Width>=map.Width && view.Layout.Height>=map.Height,
                            "Map shrank at deployment");
                    }
                    Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.BothReady,
                        $"Suggested homes in conflict on {map.Code} draw {starts}");
                    d.Step();
                    count++;
                }
            }
            for(int seat=0;seat<2;seat++)
                FreeOpening(new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,
                    survey:ConvoyBoard(68231),deployments:7),seat);
            Console.WriteLine($"PASS {count} current openings, both seats, free rotated HQ, overlap, remote crew, replay");
        }
    }
}
