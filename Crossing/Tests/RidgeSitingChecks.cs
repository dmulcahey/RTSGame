#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static void SiteTrial()
        {
            // This opening sends a main patrol past an already paid tower.
            // Reuse its legal orders and endpoint checks, including the rival.
            var crossing=RidgeMap.Generate(615,true).WithFrontier(true,true).WithCoast().WithEstuary();
            OpportunityJourney(crossing,RidgeMap.StartsPerBank,true,"compact crossing",crossing:true);
            FreeSites();
            FreeSupply();
            FreeBankChecks();
            FreeCampus();
            FreeRoads();
        }

        internal static void FreeSites()
        {
            FreeDeployment();
            HistoricalLots();
            AutonomousSites();
            foreach(int bank in new[]{0,1})
            {
                FreeReservations(bank);
                FreeMemory(bank);
            }
        }

        private static void FreeDeployment()
        {
            int reports=0;
            foreach(bool compact in new[]{false,true})
            {
                var core=RidgeMap.Generate(615,compact);
                var frontier=core.WithFrontier(true,true);
                foreach(var chart in new[]{core,frontier,frontier.WithWilds(RidgeMap.WildVersion),frontier.WithWilds()})
                {
                    string save=chart.Blueprint();
                    Require(RidgeMap.TryBlueprint(save,out var restored),"Saved layout refused");
                    for(int start=0;start<9;start++)
                    {
                        var game=Scenario.Open(Arena.Ridge,start%2==0?Side.FarShore:Side.Custodians,Side.Custodians,
                            null,false,restored,start);
                        for(int seat=0;seat<2;seat++)
                        {
                            var v=ShelterPacket(game,seat);
                            var home=Own(game,seat,Hull.Base);
                            Require(v.Layout.FreePlacement && v.Layout.Blueprint()==save && home.Pad==-1 &&
                                v.Layout.Structures.Length==1 && v.Layout.Structures[0].Id==home.Id &&
                                v.Layout.Blocked(home.X,home.Y) && v.Units.All(c=>c.Seat==seat &&
                                    (c.Kind==Hull.Base || !v.Layout.Blocked(c.X,c.Y))),"A start or old board became inoperable");
                            var neutral=restored.WithSites(Array.Empty<RidgeSite>());
                            Require(!neutral.Blocked(home.X,home.Y) && neutral.Structures.Length==0 &&
                                Enumerable.Range(0,PadCount).Count(i=>!neutral.Blocked(restored.Pad(i).X,restored.Pad(i).Y))>=15,
                                "Unoccupied historical rectangles still blocked movement");
                            var hidden=SeatPacket(game.View(1-seat));
                            int x=home.X+(seat==0?931:-931), y=home.Y-327;
                            var choose=new Directive(Maneuver.FoundHome,0,x,y);
                            Require(!game.Apply(seat,new Directive(Maneuver.FoundHome,0,OriginX,SouthY)) &&
                                !game.Apply(seat,new Directive(Maneuver.FoundHome,home.Id,x,y)) &&
                                game.Apply(seat,choose),$"No exact personal HQ change board={chart.Code} start={start} bank={seat} {x}/{y}");
                            var fresh=ShelterPacket(game,seat);
                            var changed=fresh.Units.Single(c=>c.Id==home.Id);
                            Require(changed.X==x && changed.Y==y && fresh.Layout.Structures.Single().X==x &&
                                fresh.Stock==v.Stock && fresh.Tick==0 && v.Layout.Structures.Single().X==home.X &&
                                SeatPacket(game.View(1-seat)).SequenceEqual(hidden),"Hidden choice, history or starting stock changed");
                            Require(game.Apply(seat,Ready) && !game.Apply(seat,choose),"Commit did not lock this HQ");
                            reports++;
                        }
                    }
                }
            }
            Console.WriteLine($"PASS {reports} exact personal HQ changes, private preview and commitment on reloaded v7–10, both widths, banks and all nine paired allocations");
        }

        private static void HistoricalLots()
        {
            foreach(bool compact in new[]{false,true})
            {
                var chart=RidgeMap.Generate(615,compact,extended:false).WithGap(RidgeMap.DefaultGapMetres);
                foreach(int version in new[]{4,5,6})
                {
                    var old=version==6 ? chart.WithGap(RidgeMap.MaxGapMetres) : chart;
                    string save=old.Blueprint(version==4);
                    Require(save.StartsWith(version+",",StringComparison.Ordinal),"Expected archived version "+version);
                    Require(RidgeMap.TryBlueprint(save,out var restored) && restored.Blueprint(version==4)==save &&
                        restored.Code==old.Code,"Historic survey identity changed");
                    var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,
                        Preset((GridField("startAlloy"),1800)),false,restored);
                    foreach(int seat in new[]{0,1})
                    {
                        var home=Own(game,seat,Hull.Base);
                        var hidden=SeatPacket(game.View(1-seat));
                        int x=home.X+(seat==0?931:-931),y=home.Y-327;
                        Require(game.Apply(seat,new Directive(Maneuver.FoundHome,0,x,y)) &&
                            SeatPacket(game.View(1-seat)).SequenceEqual(hidden) && game.Apply(seat,Ready),
                            $"v{version} private deployment {seat}");
                    }
                    game.Step();
                    foreach(int seat in new[]{0,1})
                    {
                        var hand=Own(game,seat,Hull.Worker);
                        var p=LotPoint(game,seat,hand.Id,Hull.Depot,seat==0?1:-1);
                        int cash=game.View(seat).Stock;
                        Require(game.Apply(seat,new Directive(Maneuver.PlaceDepot,hand.Id,p.X,p.Y)),
                            $"v{version} seat {seat} unmarked site {p}");
                        var report=ShelterPacket(game,seat);
                        var builder=report.Units.Single(c=>c.Id==hand.Id);
                        Require(report.Stock==cash-report.Config.Price(Hull.Depot) && builder.Placement &&
                            builder.PlannedX==p.X && builder.PlannedY==p.Y && report.Layout.FreePlacement &&
                            report.Layout.Structures.All(s=>s.Id>0),"Historical paid ground order");
                    }
                    Until(game,1800,()=>new[]{0,1}.All(seat=>game.View(seat).Units.Any(c=>
                        c.Seat==seat && c.Kind==Hull.Depot && c.BuildTicks==0 && c.Pad==-1)),
                        "Historic depot completion v"+version);
                    foreach(int seat in new[]{0,1})
                        Require(ShelterPacket(game,seat).Layout.Structures.Length==2,"Historic walls match built sites");
                    Console.WriteLine($"PASS v{version} {old.Code} compact={compact} real reloaded HQ and paid off-lot depot built by workers on each bank");
                }
            }
        }

        private static void AutonomousSites()
        {
            foreach(bool compact in new[]{true,false})
            {
                var board=RidgeMap.Generate(68231,compact).WithFrontier(true,true).WithWilds();
                var game=Scenario.Open(Arena.Ridge,compact?Side.FarShore:Side.Custodians,
                    compact?Side.Custodians:Side.FarShore,Preset((GridField("startAlloy"),1500)),false,board);
                var starts=new int[2];var reached=new int[2];
                // Allow the longest funded opening to travel about 100 m at actual worker speed, then assemble.
                for(int n=0;n<Duel.Rate*90;n++)
                {
                    game.Think(0);game.Think(1);game.Step();
                    if(n%6!=0)continue;
                    for(int seat=0;seat<2;seat++)
                    {
                        var v=game.View(seat);
                        if(starts[seat]==0 && v.Units.Any(c=>c.Seat==seat&&c.Placement))starts[seat]=game.Tick;
                        if(reached[seat]!=0)continue;
                        var post=v.Units.FirstOrDefault(c=>c.Seat==seat && (c.Kind is Hull.Depot or Hull.Tower) && c.BuildTicks==0);
                        if(post==null) continue;
                        Require(post.Pad==-1 && !Enumerable.Range(0,PadCount).Any(i=>v.Layout.Pad(i)==(post.X,post.Y)) &&
                            ShelterPacket(game,seat).Layout.Structures.Any(s=>s.Id==post.Id),"CPU built on a historical pad");
                        reached[seat]=game.Tick;
                        Console.WriteLine($"AI {board.Code} {v.Own} bank {seat} actual {post.Kind} #{post.Id} at {post.X},{post.Y} ordered by {starts[seat]} completed by {reached[seat]}");
                    }
                    if(reached.All(t=>t>0))break;
                }
                Require(starts.All(t=>t>0) && reached.All(t=>t>0),
                    $"Autonomous physical opening {board.Code} dispatch {string.Join("/",starts)} built {string.Join("/",reached)}");
            }
            Console.WriteLine("PASS both funded unassisted CPU openings through first free structure on both widths and banks");
        }

        private static Duel LotGame(int seat,bool solo,int count)
        {
            var config=Preset((GridField("startAlloy"),1800),(GridField("startingWorkers"),count),
                (GridField("startingGuards"),0),(GridField("weatherTicks"),0));
            var d=Scenario.Open(Arena.Ridge,seat==0?Side.FarShore:Side.Custodians,Side.Custodians,
                config,solo,RidgeMap.Generate(68231).WithFrontier(true,true).WithWilds());
            Require(d.Apply(0,Ready)&&d.Apply(1,Ready),"Free sites readiness");
            d.Step();
            return d;
        }

        private static (int X,int Y) LotPoint(Duel d,int seat,int worker,Hull type,int direction)
        {
            var v=d.View(seat);
            var centre=Own(d,seat,Hull.Base);
            for(int offset=14383;offset<=36000;offset+=2997)
            foreach(int shift in new[]{0,-6231,5991,-12201,13851})
            {
                int x=centre.X+direction*offset, y=centre.Y+shift-847;
                if(RidgeSiting.Probe(v,worker,type,x,y).Length!=0) continue;
                var site=new RidgeSite(0,seat,type,x,y);
                if(v.Units.Any(c=>site.Blocks(c.X,c.Y)||site.Blocks(c.TargetX,c.TargetY))) continue;
                if(Enumerable.Range(0,PadCount).Any(i=>v.Layout.Pad(i)==(x,y))) continue;
                return (x,y);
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
            Require(!d.Apply(1-seat,paid) && !d.Apply(seat,new Directive(Maneuver.Build,a,Yard(seat),(int)Hull.Depot)) &&
                !d.Apply(seat,new Directive(Maneuver.PlaceTower,a,OriginX,SouthY)) &&
                d.Apply(seat,paid) && d.Apply(seat,paid) && d.Apply(seat,other) &&
                !d.Apply(seat,new Directive(Maneuver.PlaceTower,c,first.X,first.Y)) &&
                RivalReport().SequenceEqual(visible),"Denied or duplicated dispatch changed the rival report");
            DuelView Read()=>seat==0?ShelterPacket(d,seat):d.View(seat);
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
            Until(d,1200,()=>Read().Units.Any(u=>u.Kind==Hull.Patrol && At(u,rally)),
                "A purchased guard failed to exit or reach its exact rally");
            var oldHQ=Own(d,seat,Hull.Base);
            d.StrikeSite(oldHQ.Id);
            d.Step();
            var newHome=LotPointFrom(d,seat,c,oldHQ);
            Order(d,seat,Maneuver.PlaceBase,c,newHome.X,newHome.Y);
            Until(d,1600,()=>Read().Units.Any(u=>u.Kind==Hull.Base && At(u,newHome) && u.BuildTicks==0),
                "Headquarters did not rebuild at the new point");
            Console.WriteLine($"PASS bank {seat} exact {first}/{second}, paid reserves and foundations survive live 6→1, re-quote, stop, resume and rally, replacement HQ {newHome}");

            static (int X,int Y) LotPointFrom(Duel game,int bank,int id,Contact old)
            {
                var v=game.View(bank);
                foreach(int x in new[]{old.X+719,old.X-1317,old.X+2361})
                {
                    int y=old.Y-1241;
                    var site=new RidgeSite(0,bank,Hull.Base,x,y);
                    if(!v.Units.Any(u=>site.Blocks(u.X,u.Y)) && RidgeSiting.Probe(v,id,Hull.Base,x,y).Length==0)
                        return (x,y);
                }
                throw new InvalidOperationException("No HQ reconstruction choice");
            }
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
            d.StageReach(scout.Id,p);
            d.Step();
            var seen=ShelterPacket(d,rival);
            Require(seen.Units.Any(u=>u.Id==home.Id) && seen.Layout.Blocked(home.X,home.Y),
                "Visible site did not enter the navigation record");
            d.StageReach(scout.Id,(scout.X,scout.Y));d.Step();
            var lost=ShelterPacket(d,rival);
            Require(lost.Units.All(u=>u.Id!=home.Id) && lost.Layout.Blocked(home.X,home.Y) &&
                lost.Layout.Structures.Any(s=>s.Id==home.Id),"Stale report lost or live opponent retained");
            Console.WriteLine($"PASS bank {seat} unseen → visible → remembered actor {home.Id}, exact footprint via seat wire");
        }
    }
}
