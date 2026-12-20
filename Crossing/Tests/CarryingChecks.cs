#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static void CarryingChecks()
        {
            foreach(bool compact in new[]{false,true})
            {
                var survey=RidgeMap.Generate(ProjectSeed,compact).WithFrontier(true,true).WithCoast().WithBights();
                Require(survey.BoardVersion==13 && survey.Code==(compact?"83A0B02B":"58C578EC") &&
                    survey.Rich && survey.Expanded && survey.Playable(),$"Unexpected capacity survey {survey.Code}");
                var map=survey.AtScale().WithSites(Array.Empty<RidgeSite>());
                foreach(var kind in Enum.GetValues<Hull>().Where(RidgeStats.Mobile))
                    CarryingArea(map,kind);
                CarryingRoads(map);
                CarryingTraffic(survey);
                CarryingEvacuation(survey);
                CarryingExits(survey);
                Console.WriteLine($"PASS carrying controls {survey.Code} seed={ProjectSeed} rules={RidgeConfig.Standard.Digest:X8}");
            }
        }

        // Sample a separate square lattice at each class's own minimum spacing.
        // These are possible stationary centres on the public terrain, including
        // isolated pockets. Counts cannot be added or used as population caps.
        private static void CarryingArea(RidgeMap map,Hull kind)
        {
            bool sea=RidgeStats.Marine(kind);
            int gap=map.Scale.Gap(kind,kind), free=0, cells=0;
            int reach=RidgeBridgePermit.Gun(kind,RidgeStats.Speed(kind),RidgeConfig.Standard.Damage(kind))
                ? RidgeConfig.Standard.Reach(kind) : 0;
            int[] shots={0,0};
            for(int y=map.Top+gap/2;y<map.Bottom;y+=gap)
            for(int x=OriginX-map.Margin+gap/2;x<OriginX+map.Margin;x+=gap)
            {
                cells++;
                if(sea ? !RidgeFleet.Navigable(map,x,y) : !RidgeConvoy.Fits(map,kind,x,y)) continue;
                free++;
                if(reach==0 || Math.Abs(x-OriginX)>reach) continue;
                for(int span=0;span<2;span++)
                {
                    int target=map.SpanY(span);
                    if(new RidgeShotLine(x,y,OriginX,target).Within(map,reach)) shots[span]++;
                }
            }
            Require(free>0 && free<cells,$"{map.Code} no distinct usable area for {kind}");
            if(kind is Hull.Patrol or Hull.Heavy or Hull.Lead)
                Require(shots.All(n=>n>0),$"{map.Code} no available {kind} firing position");
            long area=(long)map.Width*map.Height*free/cells;
            Console.WriteLine($"CARRY {map.Code} {kind} pitchMm={gap} static={free}/{cells} estM2={area} "+
                $"bridgeShots={string.Join("/",shots)}");
            if(!sea) CarryingRoutes(map,kind,gap);
        }

        // Parallel straight runs must clear both bridge mouths and maintain
        // the same separation as traffic. The detour uses the real route graph.
        private static void CarryingRoutes(RidgeMap map,Hull kind,int gap)
        {
            int reach=Bank+map.Scale.Wall(kind)+1000;
            int west=OriginX-reach,east=OriginX+reach;
            for(int span=0;span<2;span++)
            {
                int y=map.SpanY(span);
                int lanes=1+2*map.LaneClearance(span)/gap;
                while(lanes>0)
                {
                    int first=y-(lanes-1)*gap/2;
                    if(Enumerable.Range(0,lanes).All(i=>RidgeConvoy.Clear(map,kind,west,first+i*gap,east,first+i*gap))) break;
                    lanes--;
                }
                var cut=map.WithPassages(map.OpenMask & ~(1<<span));
                var detour=RidgeConvoy.Plan(cut,kind,west,y,east,y);
                int mm=detour==null ? 0 : (int)RidgeStanding.RouteLength(west,y,detour);
                bool fits=map.Scale.Site(kind).Width<=2*map.LaneClearance(span);
                Require(!RidgeConvoy.Clear(cut,kind,west,y,east,y) &&
                    (lanes>0)==fits && (fits ? mm>2*reach : detour==null),
                    $"{map.Code} {kind} lost alternate crossing {span}, lanes={lanes}, detour={mm}");
                Console.WriteLine($"ROUTE {map.Code} {kind} span={span} straightLanes={lanes} afterLossMm={mm}");
            }
        }

        // Simulate a closed road with a known traffic box across one cutting.
        // Keep the same start and destination and require a longer open route.
        private static void CarryingRoads(RidgeMap map)
        {
            int mid=SouthY-(RidgeMap.ShelfEntry+RidgeMap.OldNorth)/2;
            for(int seat=0;seat<RidgeMap.Players;seat++)
            for(int gate=0;gate<2;gate++)
            {
                int x=map.SurveyPoint(seat,map.GateRadius(gate),0).X;
                int start=mid+8000,end=mid-8000;
                var closed=new List<(int,int,int,int)> { (x-RidgeMap.GateHalf,mid-1000,x+RidgeMap.GateHalf,mid+1000) };
                var path=RidgeConvoy.Plan(map,Hull.Worker,x,start,x,end,closed);
                int mm=path==null ? 0 : (int)RidgeStanding.RouteLength(x,start,path);
                Require(RidgeConvoy.Clear(map,Hull.Worker,x,start,x,end) && mm>start-end,
                    $"{map.Code} bank {seat} road {gate} lacks a worker detour");
                Console.WriteLine($"ROAD {map.Code} bank={seat} gate={gate} workerDetourMm={mm}");
            }
        }

        // Withdraw the observed main crossing before ordering a loaded
        // survivor home. Seeing the backup from the far bank isn't enough.
        private static void CarryingEvacuation(RidgeMap survey)
        {
            var d=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,RidgeConfig.Standard,
                survey:survey,worldScale:true);
            CapacityStart(d);
            int id=d.SpanFixture(0,Hull.Worker,0,Bank+2000,ore:true);
            int load=Actor(d,0,id).Cargo;
            var goal=(OriginX-Bank-2000,survey.MainY);
            d.AIFirstCut();
            Require(!d.View(0).Layout.Open(0) && d.View(0).Layout.Open(1),$"{survey.Code} missing breach");
            March(d,0,id,goal);
            int crossing=0;
            Until(d,90*Duel.Rate,()=>
            {
                var crew=Actor(d,0,id);
                if(Math.Abs(crew.X-OriginX)<RidgeMap.BreakHalf)
                {
                    Require(Math.Abs(crew.Y-survey.BypassY)<=survey.LaneClearance(1),
                        $"{survey.Code} evacuation used lost lane at {d.Tick}");
                    if(crossing==0) crossing=d.Tick;
                }
                return At(crew,goal);
            },$"{survey.Code} evacuation stalled");
            Require(crossing>0 && load>0 && Actor(d,0,id).Cargo==load,$"{survey.Code} lost load or bypass");
            // An unseen loss must not invalidate a legal order. Give the
            // issuing seat a witness at the bypass before the negative control.
            d.SpanFixture(0,Hull.Scout,1,-Bank-2000);
            d.CutBoth();
            Require(d.View(0).Layout.OpenMask==0 && !Go(d,0,id,OriginX+Bank+2000,survey.MainY),
                $"{survey.Code} expected a known, fully severed river");
            Console.WriteLine($"EVAC {survey.Code} bypassTick={crossing} homeBankTick={d.Tick} cargo={load}");
        }

        private static void CarryingExits(RidgeMap survey)
        {
            var d=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,RidgeConfig.Standard,
                survey:survey,worldScale:true);
            CapacityStart(d);
            const Hull kind=Hull.Scout;
            int host=Own(d,0,Hull.Base).Id;
            int Count()=>d.View(0).Units.Count(u=>u.Seat==0 && u.Kind==kind);
            int before=Count();
            Order(d,0,Maneuver.Train,host,(int)kind);
            Order(d,0,Maneuver.Train,host,(int)kind);
            var jobs=Actor(d,0,host).Jobs;
            var clear=d.OccupyConvoyDoors(host,kind);
            int budget=jobs.Sum(j=>j.Duration+j.DeployTicks)+Duel.Rate;
            Until(d,budget,()=>Actor(d,0,host).State==Work.Blocked,$"{survey.Code} ignored blocked HQ");
            Advance(d,Duel.Rate);
            Require(jobs.Length==2 && Count()==before && Actor(d,0,host).Jobs.SequenceEqual(jobs),$"{survey.Code} changed paid queue");
            int release=d.Tick;
            clear();
            Until(d,budget,()=>Actor(d,0,host).Queued==0,$"{survey.Code} failed to clear HQ");
            Require(Count()==before+jobs.Length,$"{survey.Code} wrong deployments after clearance");
            Console.WriteLine($"EXIT {survey.Code} blockedTicks={Duel.Rate} released={jobs.Length} afterTicks={d.Tick-release}");
        }

        // Stage two columns once. Keep the same loads on three legs and
        // count local deliveries separately from goods passing over a bridge.
        private static void CarryingTraffic(RidgeMap survey)
        {
            var d=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,RidgeConfig.Standard,
                survey:survey,worldScale:true);
            CapacityStart(d);
            Order(d,0,Maneuver.Found,0,(int)WorksAction.Commission);
            Order(d,0,Maneuver.Gather,RidgeHomestead.OpeningId(0,1),HomeNode(d.View(0).HomePad));
            var map=d.View(0).Layout;
            var column=new List<(int Id,int Span,int West,int East)>();
            const int rows=5;
            int pitch=map.Scale.Gap(Hull.Patrol,Hull.Patrol)+100;
            for(int span=0;span<2;span++)
            for(int row=0;row<rows;row++)
            {
                bool loaded=(row&1)!=0;
                int offset=Bank+2000+pitch*row;
                var kind=loaded?Hull.Worker:Hull.Patrol;
                int y=survey.SpanY(span);
                Require(RidgeConvoy.Fits(map,kind,OriginX+offset,y) &&
                    RidgeConvoy.Fits(map,kind,OriginX-offset,y),$"{survey.Code} occupied {kind} deck {span} offset {offset}");
                int id=d.SpanFixture(0,kind,span,offset,ore:loaded);
                column.Add((id,span,OriginX-Bank-2000-pitch*(rows-1-row),OriginX+offset));
            }
            int staged=column.Where(c=>c.Span==0).Sum(c=>Actor(d,0,c.Id).Cargo);
            foreach(int direction in new[]{-1,1,-1})
            {
                int start=d.Tick,delivered=d.View(0).Delivered;
                foreach(var c in column)
                    March(d,0,c.Id,(direction<0?c.West:c.East,map.SpanY(c.Span)));
                var cleared=new HashSet<int>();
                int[] first={0,0},last={0,0},cargo={0,0};
                Until(d,60*Duel.Rate,()=>
                {
                    var v=d.View(0);
                    bool arrived=true;
                    foreach(var c in column)
                    {
                        var actor=v.Units.Single(u=>u.Id==c.Id);
                        arrived&=At(actor,(direction<0?c.West:c.East,map.SpanY(c.Span)));
                        if(Math.Abs(actor.X-OriginX)<Bank)
                            Require(Math.Abs(actor.Y-map.SpanY(c.Span))<=map.LaneClearance(c.Span),
                                $"{survey.Code} #{c.Id} left deck {c.Span} at {d.Tick}");
                        if(direction*(actor.X-OriginX)<Bank || !cleared.Add(c.Id)) continue;
                        if(first[c.Span]==0) first[c.Span]=d.Tick;
                        last[c.Span]=d.Tick;
                        cargo[c.Span]+=actor.Cargo;
                    }
                    return arrived;
                },$"{survey.Code} mixed columns stalled from tick {start}");
                int local=d.View(0).Delivered-delivered;
                Require(cleared.Count==column.Count && staged>0 && cargo.All(n=>n==staged) && first.Max()<last.Min() && local>0,
                    $"{survey.Code} missing concurrent traffic or supply from tick {start}");
                Console.WriteLine($"TRAFFIC {survey.Code} from={start} to={d.Tick} direction={direction} "+
                    $"rowsPerDeck={rows} first={string.Join("/",first)} last={string.Join("/",last)} "+
                    $"cargo={string.Join("/",cargo)} localDelivered={local}");
            }
        }
    }
}
