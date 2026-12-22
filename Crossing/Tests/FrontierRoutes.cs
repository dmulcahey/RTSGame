#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Read the actual order's pending corners, not another route search.
        internal (int X,int Y)[] OrderedNorth(int actor) =>
            Find(actor)!.Path?.ToArray() ?? Array.Empty<(int,int)>();
        internal static Func<DuelView,int> RecallFrontier()
        {
            var brain=new RidgeOpponent();
            return view=>
            {
                brain.Survey(view,view.Units.Where(c=>c.Seat!=view.Seat).ToArray());
                return brain.Destination(view,null);
            };
        }
        internal bool SurveyedNorth(int seat,int x,int y)=>RidgeVisible(seat,x,y);
    }

    public static partial class DuelChecks
    {
        public static void FrontierRoutes()
        {
            foreach(int seat in new[]{0,1})
            {
                var legacy=RidgeMap.Generate(68231,seat!=0);
                var cfg=Preset((GridField("worksSeat"),30),(GridField("startAlloy"),0));
                foreach(bool expanded in new[]{false,true})
                foreach(bool rich in new[]{false,true})
                {
                    var board=legacy.WithFrontier(expanded,rich);
                    var west=seat==0 ? Side.FarShore:Side.Custodians;
                    var d=Scenario.Open(Arena.Ridge,west,Side.FarShore,cfg,false,board, freePlacement:false);
                    Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Frontier readiness");
                    Order(d,seat,Maneuver.Found,0,1);
                    Advance(d,30);
                    var ore=d.View(seat).HomeWorks.Ore(board,seat);
                    var crew=Own(d,seat,Hull.Worker);
                    var gates=new[]{board.GateRadius(0),board.GateRadius(1)};
                    int middle=(RidgeMap.ShelfEntry+RidgeMap.OldNorth)/2;
                    var guns=d.View(1-seat).Units.Where(u=>u.Seat!=seat && u.Kind==Hull.Patrol).Take(2).ToArray();
                    var eyes=d.View(seat).Units.Where(u=>u.Seat==seat && u.Kind==Hull.Patrol).Take(2).ToArray();
                    var start=board.ExitAt(d.View(seat).HomePad,0);
                    string label=$"bank {seat} profile {expanded}/{rich}";

                    // Intersect the actual polyline with two independent transects.
                    int Check((int X,int Y) from,(int X,int Y) to,IEnumerable<(int X,int Y)> path)
                    {
                        int gate=-1, flank=-1;
                        var a=from;
                        foreach(var b in path)
                        {
                            Require(board.Clear(a.X,a.Y,b.X,b.Y),label+" illegal north segment");
                            int Radial(int row) => (a.Y<row)==(b.Y<row) ? -1 :
                                (int)Math.Round(Math.Abs(a.X-OriginX+(double)(b.X-a.X)*(row-a.Y)/(b.Y-a.Y)));
                            int g=Radial(SouthY-middle),f=Radial(SouthY-board.Spine);
                            if(g>=0) gate=Array.FindIndex(gates,r=>Math.Abs(r-g)<=RidgeMap.GateHalf);
                            if(f>=0) flank=f<RidgeMap.BayInner?0:f>RidgeMap.BayOuter?1:-1;
                            a=b;
                        }
                        Require(a==to && gate>=0 && flank==gate,label+$" final {a} expected {to}, gate {gate} flank {flank}");
                        return gate;
                    }
                    Stack<(int X,int Y)>? Plan((int X,int Y) a,(int X,int Y) b) =>
                        FrontierCampus.Plan(d.View(seat),crew.Speed,a.X,a.Y,b.X,b.Y);
                    var baseline=Plan(start,ore)!.ToArray();
                    for(int i=0;i<2;i++)
                    {
                        d.StageReach(guns[i].Id,board.SurveyPoint(seat,gates[i],middle));
                        Require(!d.View(seat).Units.Any(c=>c.Id==guns[i].Id),label+" unexpected gate sight");
                    }
                    Require(Plan(start,ore)!.SequenceEqual(baseline),label+" unseen gun changed path");
                    for(int i=0;i<2;i++)
                    {
                        d.StageReach(eyes[i].Id,board.SurveyPoint(seat,gates[i],middle+12000));
                        Require(d.View(seat).Units.Any(c=>c.Id==guns[i].Id),label+" missing gate sight");
                        foreach(var from in new[]{start,board.ExitAt(Yard(seat),0)})
                        {
                            Require(Check(from,ore,Plan(from,ore)!)==1-i,label+" unsafe outgoing gate");
                            Require(Check(ore,from,Plan(ore,from)!)==1-i,label+" unsafe incoming gate");
                        }
                        d.StageReach(eyes[i].Id,(eyes[i].X,eyes[i].Y));
                    }
                    foreach(int i in new[]{0,1}) d.StageReach(eyes[i].Id,board.SurveyPoint(seat,gates[i],middle+12000));
                    Require(Plan(start,ore)==null && Plan(ore,start)==null,label+" failed to hold both ways");
                    if(!expanded || !rich) continue;

                    // Stage a loaded worker on the far side of the machinery.
                    // Real Gather must hold it, then resume once a route clears.
                    int carrier=d.SpanFixture(seat,Hull.Worker,0,0,0,true);
                    d.StageReach(carrier,ore);
                    Order(d,seat,Maneuver.Gather,carrier,HomeNode(d.View(seat).HomePad));
                    var held=Actor(d,seat,carrier);
                    Require(held.RouteHeld && held.Cargo==7 && held.Standby==Standby.Unsafe &&
                        d.OrderedNorth(carrier).Length==0,label+" unsafe paid load lost");
                    Advance(d,Duel.Rate/2);
                    Require(At(Actor(d,seat,carrier),ore) && d.View(seat).Stock==0,label+" premature movement or sale");
                    d.StageReach(guns[0].Id,(guns[0].X,guns[0].Y));
                    Advance(d,Duel.Rate/2);
                    var moving=Actor(d,seat,carrier);
                    Require(!moving.RouteHeld && !At(moving,ore) && moving.Cargo==7 &&
                        Check((moving.X,moving.Y),(moving.TargetX,moving.TargetY),d.OrderedNorth(carrier))==0,
                        label+" retained return ignored safe road");
                    March(d,seat,carrier,ore);
                    Require(Actor(d,seat,carrier).State==Work.Move && Actor(d,seat,carrier).Cargo==7,label+" order override");

                    // Six working hands leave a spare for the live northern job.
                    // No privileged Found command or repositioning after dispatch.
                    d.SpanFixture(seat,Hull.Worker,0,seat==0?-6000:6000);
                    d.AskToFound(seat);
                    var now=d.View(seat);
                    Require(now.HomeWorks.Builder!=0,label+" safe northern dispatch rejected");
                    var courier=Actor(d,seat,now.HomeWorks.Builder);
                    Require(courier.State==Work.Commission &&
                        Check((courier.X,courier.Y),ore,d.OrderedNorth(courier.Id))==0,label+" controller route mismatch");
                    Advance(d,2);
                    Require(!At(Actor(d,seat,courier.Id),(courier.X,courier.Y)),label+" crew did not start");
                }
                Console.WriteLine($"PASS Frontier seat {seat} four matched surveys, HQ/yard both ways, hidden vs seen both gates and flanks, cargo 7 hold/release, override and real AI dispatch");
                FrontierSurvey(seat);
            }
        }

        private static void FrontierSurvey(int seat)
        {
            var d=Match();
            var v=d.View(seat);
            var map=v.Layout;
            var relay=map.ServicePoint(seat);
            Require(d.SurveyedNorth(seat,relay.X,relay.Y) && RidgeVision.Current(v,relay.X,relay.Y),"Missing relay");
            v.Units=Array.Empty<Contact>();
            Require(RidgeVision.Current(v,relay.X,relay.Y),"Service alone lost observation");
            { var updatedRow=v.Features[RidgeFeature.Service(seat)]; updatedRow.Health=0; v.Features[RidgeFeature.Service(seat)]=updatedRow; }
            Require(!RidgeVision.Current(v,relay.X,relay.Y),"Dead relay invented observation");
            int dir=seat==0?-1:1;
            int a=OriginX+dir*149000,b=OriginX+dir*129000;
            int y=Enumerable.Range(0,(MaxY-MinY)/1000+1).Select(i=>MinY+1000*i)
                .First(z=>map.Clear(a,z,b,z) && map.FireLine(a,z,b,z));
            // Stage sight changes on a detached observer. The poll keeps its original report.
            var patrol=Own(d,seat,Hull.Patrol);
            var reported=(patrol.X,patrol.Y,patrol.Health,patrol.BuildTicks);
            var eye=patrol.Fork();
            v.Units=new[]{eye};
            eye.X=a; eye.Y=y;
            Require(RidgeVision.Current(v,b,y),"Downhill sight lost");
            // Reconstruct a sight radius independently of the bounded query.
            // Change eligibility without advancing time or replacing the array.
            var observers=new RidgeVision.Observers(v);
            Require(observers.Next(out var source) && source.Id==eye.Id && source.Elevated &&
                !observers.Next(out _),"Observer list lost the only patrol or retained a dead relay");
            int radius=RidgeAdvance.Sight(v,eye);
            int limit=RidgeTactics.MaximumSight(v.Config,radius);
            foreach(int step in new[]{radius-1,radius,radius+1,limit-1,limit,limit+1})
            {
                int x=a-dir*step;
                bool visible=step<=RidgeTactics.Sight(v,eye,x,y) && map.FireLine(a,y,x,y);
                Require(RidgeVision.Current(v,x,y)==visible && source.Covers(v,x,y)==visible,
                    $"Elevation band changed near {step} on bank {seat}");
            }
            int health=eye.Health;
            eye.Health=0;
            Require(!RidgeVision.Current(v,b,y),"Lost observer still saw terrain");
            eye.Health=health;
            eye.BuildTicks=1;
            Require(!RidgeVision.Current(v,b,y),"Uncommissioned observer saw terrain");
            Require(!eye.SharesPresentation(patrol) && reported==(patrol.X,patrol.Y,patrol.Health,patrol.BuildTicks),
                "Staged survey changed the reported patrol");
            eye.BuildTicks=0;
            Require(RidgeVision.Current(v,b,y),"Reinstated observer did not recover on the same tick");
            eye.X=b;
            Require(!RidgeVision.Current(v,a,y),"Uphill sight invented");
            var rock=map.Cover(seat,0);
            eye.X=rock.X-rock.Width-1200; eye.Y=rock.Y;
            Require(!RidgeVision.Current(v,rock.X+rock.Width+1200,rock.Y),"Survey passed through rock");
            // The opponent had a confirmed depot, then lost its sightline.
            // An empty site behind another foundation cannot erase that report.
            int yard=Yard(1-seat);
            var p=map.Pad(yard);
            var opponent=Duel.RecallFrontier();
            eye.X=p.X-dir*20000; eye.Y=p.Y;
            var depot=new Contact { Seat=1-seat,Kind=Hull.Depot,Health=100,X=p.X,Y=p.Y };
            v.Units=new[]{eye,depot};
            Require(RidgeVision.Current(v,p.X,p.Y) && opponent(v)==yard,"Depot never registered");
            ++v.Tick;
            v.Units=new[]{eye};
            var watch=map.Pad(yard+1);
            eye.X=p.X+(watch.X-p.X)*3/2; eye.Y=p.Y+(watch.Y-p.Y)*3/2;
            Require(!map.Blocked(eye.X,eye.Y) && !RidgeVision.Current(v,p.X,p.Y) &&
                opponent(v)==yard,"Unseen empty pad erased a confirmed depot");
            ++v.Tick;
            eye.X=p.X-dir*20000; eye.Y=p.Y;
            Require(!map.Blocked(eye.X,eye.Y) && RidgeVision.Current(v,p.X,p.Y) &&
                opponent(v)!=yard,"Legally surveyed empty pad retained a stale priority");
            Console.WriteLine($"PASS Frontier seat {seat} 20m elevation, occlusion, relay on/off, reported depot retained then cleared");
        }
    }
}
