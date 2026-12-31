#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal sealed record RawPreparationMarker2956ee5dbce55f22(int ScoutId, int ScoutX, int ScoutY, int PX, int PY, int Rival, int HomeId, int HomeX, int HomeY, int Seat);
        internal sealed record RawPreparationMarkerf49fad3b741a2f7a(int ScoutId, int ScoutX, int ScoutY, int Rival, int HomeId, int HomeX, int HomeY, int Seat);

        internal static void SiteTrial()
        {
            // This opening sends a main patrol past an already paid tower.
            // Reuse its legal orders and endpoint checks, including the rival.
            var crossing=RidgeMap.Generate(615,true).WithPrivateDeposits();
            // Preserve the real tower/patrol conflict on the new physical
            // footprint. A draw is only a request until both crews fit.
            int crossingDraw=-1;
            for(int draw=0;draw<crossing.PairedDrawCount;draw++)
            {
                var trial=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,survey:crossing,deployments:draw);
                var view=trial.View(1);
                var patrol=view.Units.Where(c=>c.Seat==1 && c.Kind==Hull.Patrol).OrderBy(c=>c.Id).First();
                if(!OpportunityTower(view,RidgeHomestead.FoundingHQ(view,1)!,RidgeHomestead.OpeningId(1,SlotCount),
                    patrol,out _).HasValue) continue;
                crossingDraw=trial.Deployment!.AssignedDraw;
                break;
            }
            Require(crossingDraw>=0,"No compact legal tower and patrol pairing");
            OpportunityJourney(crossing,crossingDraw,true,"compact crossing",crossing:true);
            HaulFrontage();
            DisplacedPickup();
            FreeSites();
            FreeSupply();
            FreeBankChecks();
            FreeCampus();
            TerrainOccupancy();
        }

        // A busy tower approach used to send the builder around the
        // same parked crew forever. Keep the original legal order even
        // when the general opening check picks a different opportunity.
        private static void HaulFrontage()
        {
            var game=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,
                survey:RidgeMap.Generate(615,false),deployments:1);
            for(int seat=0;seat<2;seat++) Scenario.Order(game,seat,Ready);
            for(int seat=0;seat<2;seat++) Order(game,seat,Maneuver.Found,0,(int)WorksAction.Commission);
            var initial=game.View(0);
            var hq=RidgeHomestead.FoundingHQ(initial,0)!;
            int hauler=RidgeHomestead.OpeningId(0,game.Deployment!.Home(0).Hauler);
            int builder=initial.Units.Last(c=>c.Seat==0 && c.Kind==Hull.Worker && c.Id!=hauler).Id;
            int mine=HomeNode(initial.HomePad);
            Order(game,0,Maneuver.Gather,hauler,mine);
            Until(game,OpeningLimit,()=>game.View(0).Delivered>0,"Tower traffic never started");
            var paid=game.View(0);
            int first=paid.Delivered;
            var lot=OpportunityTower(paid,hq,builder,null,out _)
                ?? throw new InvalidOperationException("No supported tower alongside the 615W haul");
            Require(!game.Apply(0,new Directive(Maneuver.PlaceTower,builder,hq.X,hq.Y)) &&
                game.View(0).Stock==paid.Stock,"An overlapping tower took payment");
            Order(game,0,Maneuver.PlaceTower,builder,lot.X,lot.Y);
            var crew=Actor(game,0,builder);
            int walk=OrderedTravelTicks(game,0,builder,(crew.TargetX,crew.TargetY));
            Require(crew.Placement && game.View(0).Stock==paid.Stock-paid.Config.Price(Hull.Tower),
                "Tower reservation or fee missing");
            Until(game,2*walk+OpeningLimit+paid.Config.Duration(Hull.Tower),
                ()=>game.View(0).Units.Any(u=>u.Seat==0 && u.Kind==Hull.Tower && At(u,lot) && u.BuildTicks==0),
                "Builder circled instead of finishing beside the haul route");
            var finished=game.View(0);
            Require(finished.Delivered>first,"Construction starved the earlier hauler");
            Until(game,OpeningLimit,()=>game.View(0).Delivered>finished.Delivered,
                "No delivery after tower completion");
            var active=Actor(game,0,hauler);
            Require(active.NodeId==mine && active.State==Work.Gather,"Builder displaced the haul order");
        }

        // Replay the observed 68231C case. A foundation deliberately
        // closes the working pickup while leaving the seam accessible.
        // A legal alternate must lead to a real loaded return.
        private static void DisplacedPickup()
        {
            var game=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,
                survey:RidgeMap.Generate(68231,true),deployments:1);
            for(int seat=0;seat<2;seat++) Scenario.Order(game,seat,Ready);
            for(int seat=0;seat<2;seat++) Order(game,seat,Maneuver.Found,0,(int)WorksAction.Commission);
            var initial=game.View(0);
            int hauler=RidgeHomestead.OpeningId(0,game.Deployment!.Home(0).Hauler);
            int builder=initial.Units.Last(c=>c.Seat==0 && c.Kind==Hull.Worker && c.Id!=hauler).Id;
            int mine=HomeNode(initial.HomePad);
            Order(game,0,Maneuver.Gather,hauler,mine);
            var inbound=Actor(game,0,hauler);
            var first=(X:inbound.TargetX,Y:inbound.TargetY);
            var patrol=initial.Units.Where(u=>u.Seat==0 && u.Kind==Hull.Patrol).OrderBy(u=>u.Id).ToArray();
            var map=initial.Layout;
            // Keep all three patrols in motion. Their orders use public
            // approaches and a prospect indication, never undisclosed ore.
            var goals=new (int X,int Y)[3];
            bool Reached(int i,(int X,int Y) p)=>!goals.Take(i).Contains(p) && !At(patrol[i],p) &&
                RidgeConvoy.Fits(map,patrol[i].Kind,p.X,p.Y) &&
                Duel.FieldRoute(patrol[i].X,patrol[i].Y,p.X,p.Y,map,patrol[i].Kind)!=null;
            var decks=Enumerable.Range(0,map.SpanCount).Where(map.PublicSpan).Where(map.Open)
                .SelectMany(i=>new[]{map.Approach(i,0),map.Approach(i,1)}).ToArray();
            for(int i=0;i<2;i++)
                goals[i]=decks.OrderBy(p=>Battlefield.Length(p.X-patrol[i].X,p.Y-patrol[i].Y))
                    .Concat(map.MainlandSites(initial.HomePad).Where(p=>!RidgeVision.Current(initial,p.X,p.Y)))
                    .First(p=>Reached(i,p));
            goals[2]=Enumerable.Range(0,map.DrySites)
                .Where(i=>initial.TryProspect(i,out _) && !initial.KnownSeam(i) && map.DepositClass(i).Type==3)
                .Select(i=>Duel.ChartTarget(initial,i)).Where(p=>p.HasValue).Select(p=>p!.Value)
                .OrderByDescending(p=>map.Grade(p.X,p.Y)).First(p=>Reached(2,p));
            for(int i=0;i<goals.Length;i++)
                Scenario.Order(game,0,new Directive(Maneuver.March,patrol[i].Id,goals[i].X,goals[i].Y,
                    flags:OrderFlags.Direct|OrderFlags.Exact));
            Until(game,OpeningLimit,()=>game.View(0).Delivered>0,"No first load before deliberate obstruction");
            // Search the actual working face. Reject a non-blocking lot,
            // a sealed row, and a site the builder cannot reach.
            var paidView=game.View(0);
            var handAt=paidView.ReportedContact(builder)!;
            (int X,int Y) Obstruction()
            {
                var size=map.Scale.Site(Hull.Tower);
                int wall=map.Scale.Wall(Hull.Worker);
                const int pitch=RidgeMap.ReliefPitch/4;
                for(int dx=-size.HalfX-wall;dx<=size.HalfX+wall;dx+=pitch)
                for(int dy=-size.HalfY-wall;dy<=size.HalfY+wall;dy+=pitch)
                {
                    int x=first.X+dx,y=first.Y+dy;
                    var site=RidgeSiting.Site(map,0,0,Hull.Tower,x,y);
                    if(!RidgeConvoy.Blocks(site,Hull.Worker,first.X,first.Y) ||
                        RidgeSiting.Probe(paidView,builder,Hull.Tower,x,y)!="" ||
                        RidgeSiting.InUse(paidView,site,builder)) continue;
                    var after=map.WithSites(map.Structures.Append(site).ToArray(),map.Supports);
                    if(RidgeConvoy.Fits(after,Hull.Worker,first.X,first.Y) ||
                        !Enumerable.Range(0,SlotCount).Select(i=>map.PickupAt(mine,i))
                            .Any(p=>RidgeConvoy.Fits(after,Hull.Worker,p.X,p.Y))) continue;
                    if(RidgeSiting.WorkFaces(map,site).Any(face=>
                        Duel.FieldRoute(handAt.X,handAt.Y,face.X,face.Y,map,Hull.Worker)!=null)) return (x,y);
                }
                throw new InvalidOperationException($"No legal partial obstruction for 68231C pickup {first}");
            }
            var lot=Obstruction();
            Order(game,0,Maneuver.PlaceTower,builder,lot.X,lot.Y);
            var crew=Actor(game,0,builder);
            int walk=OrderedTravelTicks(game,0,builder,(crew.TargetX,crew.TargetY));
            // Wait for both the crossing patrol and a loaded carrier to leave.
            Until(game,2*walk+2*OpeningLimit,
                ()=>game.View(0).Units.Any(u=>u.Seat==0 && u.Kind==Hull.Tower && At(u,lot)),
                "Builder never seated the obstruction");
            var occupied=game.View(0);
            Require(!RidgeConvoy.Fits(occupied.Layout,Hull.Worker,first.X,first.Y),
                "Tower did not close the original pickup");
            Until(game,OpeningLimit,()=>
            {
                var hand=Actor(game,0,hauler);
                return hand.NodeId==mine && hand.State==Work.Gather &&
                    (hand.TargetX,hand.TargetY)!=first && Enumerable.Range(0,SlotCount)
                    .Any(i=>map.PickupAt(mine,i)==(hand.TargetX,hand.TargetY));
            },"Hauler lost its job despite an open berth");
            var alternate=Actor(game,0,hauler);
            var target=(X:alternate.TargetX,Y:alternate.TargetY);
            Require(RidgeConvoy.Fits(occupied.Layout,Hull.Worker,target.X,target.Y) &&
                !occupied.Units.Any(u=>u.Seat==0 && u.Id!=hauler && RidgeStats.Mobile(u.Kind) &&
                    Duel.TargetOverlap(Hull.Worker,target.X,target.Y,u.Kind,u.TargetX,u.TargetY,map.Scale)),
                "Alternate pickup was physically blocked or already reserved");
            int paid=game.View(0).Delivered;
            // The occupied row can force a full trip around the new tower.
            // Budget one clearance perimeter per leg, once, including traffic.
            var block=new RidgeSite(occupied.Units.Single(u=>u.Seat==0 && u.Kind==Hull.Tower && At(u,lot)));
            int around=4*(block.HalfX+block.HalfY+2*map.Scale.Wall(Hull.Worker))*Duel.Rate/alternate.Speed;
            Until(game,OpeningLimit+around,()=>Actor(game,0,hauler).Cargo>0,
                "Hauler never loaded at the alternate berth");
            Until(game,OpeningLimit+around,()=>game.View(0).Delivered>paid,"Alternate berth produced no delivery");
            Console.WriteLine($"PASS 68231C occupied pickup {first} at {occupied.Tick}, loaded return via {target} at {game.Tick}");
        }

        internal static void FreeSites()
        {
            FreeDeployment();
            PaidDeploymentLots();
            AutonomousSites();
            foreach(int seat in new[]{0,1})
            {
                FreeReservations(seat);
                FreeMemory(seat);
            }
        }

        // Exercise a real personal move. The proposed site must leave a
        // supported HQ, room for this crew and access to the assigned ore.
        private static (int X,int Y) PersonalHome(DuelView view)
        {
            var pad=view.Layout.Pad(view.HomePad);
            var ore=view.Layout.Site(HomeNode(view.HomePad));
            foreach(int scale in new[]{1,2,3})
            foreach(int dx in new[]{931,-931})
            foreach(int dy in new[]{-327,327})
            {
                int x=pad.X+scale*dx,y=pad.Y+scale*dy;
                if(x!=ore.X && RidgeHomestead.Survey(view,x,y).Allowed) return (x,y);
            }
            throw new InvalidOperationException($"No personal HQ on {view.Layout.Code}, pad {view.HomePad}");
        }

        private static void FreeDeployment()
        {
            int reports=0;
            foreach(bool compact in new[]{false,true})
            {
                foreach(bool expanded in new[]{false,true})
                foreach(bool rich in new[]{false,true})
                {
                    var chart=RidgeMap.Generate(compact?615:0,compact,expanded:expanded,rich:rich);
                    string save=chart.Blueprint();
                    Require(RidgeMap.TryBlueprint(save,out var restored) && restored.Expanded==expanded && restored.Rich==rich,
                        "Saved layout refused or changed resource settings");
                    // Paired surveys stop at the last real post, even when
                    // the storage envelope can accommodate a larger roster.
                    int last=restored.Homelands.ToArray().Max(HomePost);
                    Require(restored.Homelands.SequenceEqual(chart.Homelands) &&
                        restored.ActivePads==chart.ActivePads && last+1==restored.ActivePads &&
                        restored.Pad(last)==chart.Pad(last),"Invalid paired pad boundary after reopening");
                    try
                    {
                        restored.Pad(restored.ActivePads);
                        throw new InvalidOperationException("Paired survey exposed an unallocated pad");
                    }
                    catch(ArgumentOutOfRangeException e) when(e.ParamName=="id") { }
                    // Remove only the reserved structures. Deposits,
                    // service yards and steep or wooded ground still exist.
                    var neutral=restored.WithSites(Array.Empty<RidgeSite>());
                    foreach(int margin in new[]{0,Clearance})
                    {
                        var lots=restored.Footprints(margin);
                        var free=neutral.Footprints(margin);
                        Require(lots.Length-free.Length==restored.ActivePads &&
                            lots.Skip(restored.ActivePads).SequenceEqual(free),
                            $"Vacating lots on {restored.Code} changed non-building footprints at margin {margin}");
                    }
                    for(int start=0;start<restored.PairedDrawCount;start++)
                    {
                        var game=Scenario.Open(Arena.Ridge,start%2==0?Side.FarShore:Side.Custodians,Side.Custodians,
                            null,false,restored,start);
                        var streams=new[]{new SeatReceiver(),new SeatReceiver()};
                        for(int seat=0;seat<2;seat++)
                        {
                            streams[seat].Read(game.View(seat),out var v);
                            var home=Own(game,seat,Hull.Base);
                            Require(v.Layout.FreePlacement && v.Layout.Blueprint()==save && home.Pad==-1 &&
                                v.Layout.Structures.Length==1 && v.Layout.Structures[0].Id==home.Id &&
                                v.Layout.Blocked(home.X,home.Y) && v.Units.All(c=>c.Seat==seat &&
                                    (c.Kind==Hull.Base || !v.Layout.Blocked(c.X,c.Y))),"A generated start became inoperable");
                            Require(!neutral.Blocked(home.X,home.Y) && neutral.Structures.Length==0,
                                "Unoccupied pad rectangles still blocked movement");
                            var hidden=streams[1-seat].Read(game.View(1-seat));
                            var (x,y)=PersonalHome(v);
                            var choose=new Directive(Maneuver.FoundHome,0,x,y);
                            var other=restored.Pad(restored.Homelands.ToArray().First(p=>p!=v.HomePad));
                            Require(!RidgeHomestead.Survey(v,other.X,other.Y).Allowed &&
                                !game.Apply(seat,new Directive(Maneuver.FoundHome,0,other.X,other.Y)) &&
                                !game.Apply(seat,new Directive(Maneuver.FoundHome,home.Id,x,y)) &&
                                game.Apply(seat,choose),$"No exact personal HQ change board={chart.Code} start={start} seat={seat} {x}/{y}");
                            streams[seat].Read(game.View(seat),out var fresh);
                            var changed=fresh.Units.Single(c=>c.Id==home.Id);
                            Require(changed.X==x && changed.Y==y && fresh.Layout.Structures.Single().X==x &&
                                fresh.Stock==v.Stock && fresh.Tick==0 && v.Layout.Structures.Single().X==home.X &&
                                streams[1-seat].Read(game.View(1-seat)).SequenceEqual(hidden),"Hidden choice, history or starting stock changed");
                            Require(game.Apply(seat,Ready) && !game.Apply(seat,choose),"Commit did not lock this HQ");
                            reports++;
                        }
                    }
                }
            }
            Console.WriteLine($"PASS {reports} exact personal HQ changes, private preview and commitment on reloaded resource settings, both widths, seats and every requested pairing");
        }

        private static void PaidDeploymentLots()
        {
            foreach(bool compact in new[]{false,true})
            {
                foreach(int seed in compact ? new[]{0,615,119} : new[]{0,68231,905595137})
                {
                    var survey=RidgeMap.Generate(seed,compact);
                    string save=survey.Blueprint();
                    Require(RidgeMap.TryBlueprint(save,out var restored) && restored.Blueprint()==save &&
                        restored.Code==survey.Code && restored.SameSurvey(survey) &&
                        restored.SpanCount==survey.SpanCount && Enumerable.Range(0,survey.SpanCount).All(i=>
                            restored.BridgeAnchor(i,0)==survey.BridgeAnchor(i,0) &&
                            restored.BridgeAnchor(i,1)==survey.BridgeAnchor(i,1)),"Survey identity changed");
                    var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,
                        Preset((GridField("startAlloy"),1800)),false,restored);
                    var streams=new[]{new SeatReceiver(),new SeatReceiver()};
                    foreach(int seat in new[]{0,1})
                    {
                        var hidden=streams[1-seat].Read(game.View(1-seat));
                        var (x,y)=PersonalHome(game.View(seat));
                        Require(game.Apply(seat,new Directive(Maneuver.FoundHome,0,x,y)) &&
                            streams[1-seat].Read(game.View(1-seat)).SequenceEqual(hidden) && game.Apply(seat,Ready),
                            $"seed {seed} private deployment {seat}");
                    }
                    game.Step();
                    int journey=0;
                    foreach(int seat in new[]{0,1})
                    {
                        var view=game.View(seat);
                        var workers=view.Units.Where(u=>u.Seat==seat && u.Kind==Hull.Worker).Select(u=>u.Id).ToArray();
                        var p=LotPoint(game,seat,workers.First(),Hull.Depot,0);
                        var hand=RidgeSiting.SelectBuilder(view,workers,Hull.Depot,p.X,p.Y,out var reason) ??
                            throw new InvalidOperationException($"No builder on {survey.Code} seat {seat}: {reason}");
                        int cash=game.View(seat).Stock;
                        Require(game.Apply(seat,new Directive(Maneuver.PlaceDepot,hand.Id,p.X,p.Y)),
                            $"seed {seed} seat {seat} unmarked site {p}");
                        streams[seat].ReadSnapshot(game.View(seat),out var report);
                        var builder=report.Units.Single(c=>c.Id==hand.Id);
                        int walk=OrderedTravelTicks(game,seat,hand.Id,(builder.TargetX,builder.TargetY));
                        journey=Math.Max(journey,walk);
                        Require(report.Stock==cash-report.Config.Price(Hull.Depot) && builder.Placement &&
                            builder.PlannedX==p.X && builder.PlannedY==p.Y && report.Layout.FreePlacement &&
                            report.Layout.Structures.All(s=>s.Id>0),"Paid ground order");
                    }
                    // Time the approach from the actual ordered turns.
                    // Once both builders arrive, require the exact remaining
                    // paid work, even when one seat reached the site first.
                    var seats=new[]{0,1};
                    Until(game,journey+10*Duel.Rate,()=>seats.All(seat=>game.View(seat).Units.Any(c=>
                        c.Seat==seat && c.Kind==Hull.Depot && c.Pad==-1)),"Depot foundations on "+survey.Code);
                    Advance(game,seats.Max(seat=>Own(game,seat,Hull.Depot).BuildTicks));
                    foreach(int seat in new[]{0,1})
                    {
                        streams[seat].ReadSnapshot(game.View(seat),out var built);
                        Require(built.Layout.Structures.Length==2 && built.Units.Any(c=>c.Seat==seat &&
                            c.Kind==Hull.Depot && c.BuildTicks==0 && c.Pad==-1),"Completed walls must match built sites");
                    }
                    Console.WriteLine($"PASS seed {seed} {survey.Code} compact={compact} real reloaded HQ and paid off-lot depot built by workers on each seat");
                }
            }
        }

        private static void AutonomousSites()
        {
            foreach(bool compact in new[]{true,false})
            {
                var board=RidgeMap.Generate(compact?615:68231,compact);
                var game=Scenario.Open(Arena.Ridge,compact?Side.FarShore:Side.Custodians,
                    compact?Side.Custodians:Side.FarShore,Preset((GridField("startAlloy"),1500)),false,board);
                var starts=new int[2];var reached=new int[2];
                // A paid harbor expedition is a different job. Each
                // seat must dispatch its own land builder promptly. Measure
                // its ordered approach and the quoted construction separately.
                const int openingWindow=Duel.Rate*90;
                var deadline=new[]{openingWindow,openingWindow};
                int cadence=game.Config.ThinkTicks;
                for(int n=0;n<Math.Max(deadline[0],deadline[1]);n++)
                {
                    game.Think(0);game.Think(1);game.Step();
                    if(n%cadence!=0)continue;
                    for(int seat=0;seat<2;seat++)
                    {
                        var v=game.View(seat);
                        if(reached[seat]!=0)continue;
                        Require(game.Tick<=deadline[seat],$"No land structure on {board.Code} seat {seat} by {deadline[seat]}");
                        if(starts[seat]==0 && v.Units.FirstOrDefault(c=>c.Seat==seat && c.Placement &&
                            (c.PlannedKind is Hull.Depot or Hull.Tower)) is Contact builder)
                        {
                            starts[seat]=game.Tick;
                            int travel=OrderedTravelTicks(game,seat,builder.Id,(builder.TargetX,builder.TargetY));
                            deadline[seat]=Math.Max(openingWindow,game.Tick+travel+
                                v.Config.Duration(builder.PlannedKind)+cadence+Duel.Rate);
                        }
                        var post=v.Units.FirstOrDefault(c=>c.Seat==seat && (c.Kind is Hull.Depot or Hull.Tower) && c.BuildTicks==0);
                        if(post==null) continue;
                        Require(post.Pad==-1 && !Enumerable.Range(0,v.Layout.ActivePads).Any(i=>v.Layout.Pad(i)==(post.X,post.Y)) &&
                            ShelterPacket(game,seat).Layout.Structures.Any(s=>s.Id==post.Id),"CPU built on a historical pad");
                        Require(v.Delivered>0,$"Funded {board.Code} seat {seat} completed {post.Kind} without delivering any alloy by {v.Tick}");
                        reached[seat]=game.Tick;
                        Console.WriteLine($"AI {board.Code} {v.Own} seat {seat} actual {post.Kind} #{post.Id} at {post.X},{post.Y} ordered by {starts[seat]} completed by {reached[seat]}, freight {v.Delivered}");
                    }
                    if(reached.All(t=>t>0))break;
                }
                Require(starts.All(t=>t>0) && reached.All(t=>t>0),
                    $"Autonomous physical opening {board.Code} dispatch {string.Join("/",starts)} built {string.Join("/",reached)}");
            }
            Console.WriteLine("PASS both funded unassisted CPU openings through first free structure on both widths and seats");
        }

        private static Duel LotGame(int seat,bool solo,int count)
        {
            var config=Preset((GridField("startAlloy"),1800),(GridField("startingWorkers"),count),
                (GridField("startingGuards"),0),(GridField("weatherTicks"),0));
            var d=Scenario.Open(Arena.Ridge,seat==0?Side.FarShore:Side.Custodians,Side.Custodians,
                config,solo,RidgeMap.Generate(68231));
            Require(d.Apply(0,Ready)&&d.Apply(1,Ready),"Free sites readiness");
            d.Step();
            return d;
        }

        private static (int X,int Y) LotPoint(Duel d,int seat,int worker,Hull type,int direction,Contact? priorHQ=null,
            Func<RidgeSite,bool>? suitable=null)
        {
            var v=d.View(seat);
            var centre=priorHQ??Own(d,seat,Hull.Base);
            const int radius=36000; // local worker-site tests, millimetres
            string reason=RidgeSiting.Ready(v,worker,type);
            if(reason.Length!=0) throw new InvalidOperationException($"Unavailable lot {seat} {worker} {type}: {reason}");

            bool Open(int x,int y)
            {
                var site=RidgeSiting.Site(v.Layout,0,seat,type,x,y);
                return !v.Units.Any(c=>site.Blocks(c.X,c.Y) || site.Blocks(c.TargetX,c.TargetY) ||
                        c.Seat==seat && Duel.BlocksFoundation(site,v.Own,c.Kind,c.X,c.Y,c.Heading)) &&
                    !Enumerable.Range(0,v.Layout.ActivePads).Any(i=>v.Layout.Pad(i)==(x,y)) &&
                    RidgeSiting.Probe(v,worker,type,x,y).Length==0 && (suitable==null || suitable(site));
            }

            // Prefer the dispersed off-grid sites tested by the placement
            // cases. All can miss usable ground on the requested flank.
            for(int offset=14383;offset<=radius && (direction!=0 || offset==14383);offset+=2997)
            foreach(int shift in new[]{0,-6231,5991,-12201,13851})
            {
                int x=centre.X+direction*offset, y=centre.Y+shift-847;
                if(Open(x,y)) return (x,y);
            }
            // Recovery on a narrow shelf can leave usable strips between
            // samples. Search the same flank at survey pitch, near first.
            const int pitch=RidgeMap.ReliefPitch;
            for(int ring=1;ring<=radius/pitch;ring++)
            for(int dx=direction==0 ? -ring : 1;dx<=ring;dx++)
            for(int dy=-ring;dy<=ring;dy++)
            {
                if(Math.Max(Math.Abs(dx),Math.Abs(dy))!=ring) continue;
                int x=centre.X+(direction==0 ? dx : direction*dx)*pitch,y=centre.Y+dy*pitch;
                if(Open(x,y)) return (x,y);
            }
            throw new InvalidOperationException($"Missing local lot {seat} {worker} {type} {direction}");
        }

        private static void FreeReservations(int seat)
        {
            var d=LotGame(seat,true,3);
            var before=d.View(seat);
            var crew=before.Units.Where(c=>c.Kind==Hull.Worker).ToArray();
            int a=crew[0].Id,b=crew[1].Id,c=crew[2].Id;
            int price=before.Config.Price(Hull.Depot), total=before.Config.Duration(Hull.Depot);
            var first=LotPoint(d,seat,a,Hull.Depot,-1);
            var second=LotPoint(d,seat,b,Hull.Depot,1);
            var paid=new Directive(Maneuver.PlaceDepot,a,first.X,first.Y);
            var other=new Directive(Maneuver.PlaceDepot,b,second.X,second.Y);
            byte[] RivalReport()
            {
                var rival=d.View(1-seat);
                if(rival.Seat==0) return SeatPacket(rival);
                // An AI has no TCP socket. Compare the projection itself
                // without presenting a solo AI report as a player login.
                using var bytes=new System.IO.MemoryStream();
                using(var w=new System.IO.BinaryWriter(bytes,System.Text.Encoding.UTF8,true)) DuelWire.WriteView(w,rival);
                return bytes.ToArray();
            }
            var visible=RivalReport();
            var occupied=Own(d,seat,Hull.Base);
            Require(!d.Apply(1-seat,paid) && !d.Apply(seat,new Directive(Maneuver.Build,a,Yard(0),(int)Hull.Depot)) &&
                !d.Apply(seat,new Directive(Maneuver.PlaceTower,a,occupied.X,occupied.Y)) &&
                d.Apply(seat,paid) && d.Apply(seat,paid) && d.Apply(seat,other) &&
                !d.Apply(seat,new Directive(Maneuver.PlaceTower,c,first.X,first.Y)) &&
                RivalReport().SequenceEqual(visible),"Denied or duplicated dispatch changed the rival report");
            var stream=new SeatReceiver();
            DuelView Read()
            {
                var current=d.View(seat);
                if(seat!=0) return current;
                stream.ReadSnapshot(current,out var wire);
                return wire;
            }
            var promised=Read();
            int wallet=before.Stock-price*2;
            Require(RidgeSiting.Count(promised,Hull.Depot)==2 && promised.Stock==wallet &&
                !promised.Layout.Blocked(first.X,first.Y) &&
                promised.Units.Count(u=>u.Placement && u.FoundationId==0 && u.PaidAlloy==price)==2,
                "Payment did not create two private, non-physical claims");
            Order(d,seat,Maneuver.Stop,b);
            Require(Read().Stock==wallet+price && d.Apply(seat,other),"Pre-commit refund or replacement");
            Adjust(d,GridField("depotLimit"),1);
            Adjust(d,GridField("Depot.alloy"),price+5);
            Adjust(d,GridField("Depot.ticks"),total+30);
            Require(!d.Apply(seat,new Directive(Maneuver.PlaceDepot,c,first.X+30591,first.Y)) &&
                d.Apply(seat,paid) && Read().Stock==wallet,"Cap edit lost, re-priced or expanded the paid work");
            Until(d,1200,()=>Read().Units.Any(u=>u.Kind==Hull.Depot && At(u,first)),
                "First physical foundation missing");
            var wall=Read().Units.Single(u=>u.Kind==Hull.Depot && At(u,first));
            Require(wall.BuildTotal==total && wall.BuildTicks>0 && wall.PaidAlloy==price && wall.Pad==-1 &&
                Read().Layout.Blocked(first.X,first.Y) && RidgeSiting.Count(Read(),Hull.Depot)==2,
                "Foundation did not inherit the original terms or site");
            Order(d,seat,Maneuver.Stop,a);
            Advance(d,10);
            Require(Actor(d,seat,wall.Id).BuildTicks==wall.BuildTicks && Read().Stock==wallet,
                "Stopping after commitment paid money back or advanced the work");
            Order(d,seat,Maneuver.ResumeSite,a,wall.Id);
            Require(!d.Apply(seat,new Directive(Maneuver.ResumeSite,c,wall.Id)), "Second active builder claimed one job");
            Until(d,1200,()=>Read().Units.Count(u=>u.Kind==Hull.Depot && u.BuildTicks==0)==2,
                "Paid concurrent work failed to survive a capacity decrease");
            Require(Read().Stock==wallet && Actor(d,seat,wall.Id).Health==wall.Maximum,"Duplicate fee or wrong completion");
            var rally=LotPoint(d,seat,c,Hull.Tower,seat==0?1:-1);
            Order(d,seat,Maneuver.Rally,wall.Id,rally.X,rally.Y);
            Order(d,seat,Maneuver.Train,wall.Id,(int)Hull.Patrol);
            // A free lot on the opposite flank can require a long bend
            // around both depots. Separate the paid exit from that walk.
            Until(d,d.Config.Duration(Hull.Patrol)+d.Config.DeployTicks,
                ()=>Read().Units.Any(u=>u.Seat==seat && u.Kind==Hull.Patrol),"A purchased guard failed to exit");
            int guard=Read().Units.Single(u=>u.Seat==seat && u.Kind==Hull.Patrol).Id;
            int road=OrderedTravelTicks(d,seat,guard,rally);
            Until(d,road+10*Duel.Rate,()=>Read().Units.Any(u=>u.Id==guard && At(u,rally)),
                "The purchased guard failed to reach its exact rally");
            var oldHQ=Own(d,seat,Hull.Base);
            d.StrikeSite(oldHQ.Id);
            d.Step();
            var newHome=LotPoint(d,seat,c,Hull.Base,0,oldHQ);
            Order(d,seat,Maneuver.PlaceBase,c,newHome.X,newHome.Y);
            Until(d,1600,()=>Read().Units.Any(u=>u.Kind==Hull.Base && At(u,newHome) && u.BuildTicks==0),
                "Headquarters did not rebuild at the new point");
            Console.WriteLine($"PASS seat {seat} exact {first}/{second}, paid reserves and foundations survive live 6→1, re-quote, stop, resume and rally, replacement HQ {newHome}");
        }

        private static void FreeMemory(int seat)
        {
            var d=LotGame(seat,false,1);
            var home=Own(d,seat,Hull.Base);
            int rival=1-seat;
            var scout=Own(d,rival,Hull.Worker);
            var original=d.View(rival);
            var site=new RidgeSite(home);
            var p=Enumerable.Range(0,RidgeSite.Faces).Select(site.Approach).First(point=>
                !d.View(seat).Layout.Blocked(point.X,point.Y) &&
                d.View(seat).Units.All(c=>Math.Abs(c.X-point.X)>2400 || Math.Abs(c.Y-point.Y)>2400));
            Require(!original.Layout.Blocked(home.X,home.Y),"Hidden site blocked a private route");
            if (Scenario.Situation.WantsPreparationMarker("raw-freememory-2956ee5dbce55f22"))
                Scenario.Situation.MarkPreparation("raw-freememory-2956ee5dbce55f22",d,new RawPreparationMarker2956ee5dbce55f22(scout.Id, scout.X, scout.Y, p.X, p.Y, rival, home.Id, home.X, home.Y, seat));
            d.StageReach(scout.Id,p);
            d.Step();
            var seen=ShelterPacket(d,rival);
            Require(seen.Units.Any(u=>u.Id==home.Id) && seen.Layout.Blocked(home.X,home.Y),
                "Visible site did not enter the navigation record");
            if (Scenario.Situation.WantsPreparationMarker("raw-freememory-f49fad3b741a2f7a"))
                Scenario.Situation.MarkPreparation("raw-freememory-f49fad3b741a2f7a",d,new RawPreparationMarkerf49fad3b741a2f7a(scout.Id, scout.X, scout.Y, rival, home.Id, home.X, home.Y, seat));
            d.StageReach(scout.Id,(scout.X,scout.Y));d.Step();
            var lost=ShelterPacket(d,rival);
            Require(lost.Units.All(u=>u.Id!=home.Id) && lost.Layout.Blocked(home.X,home.Y) &&
                lost.Layout.Structures.Any(s=>s.Id==home.Id),"Stale report lost or live opponent retained");
            Console.WriteLine($"PASS seat {seat} unseen → visible → remembered actor {home.Id}, exact footprint via seat wire");
        }
    }
}
