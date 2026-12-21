#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Test windows and spacing retain the original five-row mixed control.
        private const int CarryingSeconds=60, MixedRows=5, MixedSetbackMm=2000, RowPaddingMm=100;

        internal static void CarryingChecks()
        {
            foreach(bool compact in new[]{false,true})
            {
                var survey=RidgeMap.Generate(ProjectSeed,compact).WithFrontier(true,true).WithCoast().WithBights();
                Require(survey.BoardVersion==13 && survey.Code==(compact?"83A0B02B":"58C578EC") &&
                    survey.Rich && survey.Expanded && survey.Playable(),$"Unexpected capacity survey {survey.Code}");
                var map=survey.AtScale().WithSites(Array.Empty<RidgeSite>());
                CarryingThroughput(survey);
                CarryingLeads(survey);
                foreach(var kind in Enum.GetValues<Hull>().Where(RidgeStats.Mobile))
                    CarryingArea(map,kind);
                CarryingRoads(map);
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
            int west=OriginX-reach,east=OriginX+reach,commonLanes=int.MaxValue;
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
                commonLanes=Math.Min(commonLanes,lanes);
                Console.WriteLine($"ROUTE {map.Code} {kind} span={span} straightLanes={lanes} afterLossMm={mm}");
            }
            if(commonLanes==0 || kind==Hull.Lead) return;
            CarryingTraffic(map,kind,commonLanes);
            if(kind==Hull.Patrol)
                for(int width=1;width<=commonLanes;width++) CarryingTraffic(map,kind,width,mixed:true);
        }

        // Simulate a closed road with a known traffic box across one cutting.
        // Keep the same start and destination and require a longer open route.
        private static void CarryingRoads(RidgeMap map)
        {
            int mid=SouthY-(RidgeMap.ShelfEntry+RidgeMap.OldNorth)/2;
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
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

        // Stop each new scout where it emerges. The open twin keeps automatic
        // dispatch. Fund one more order than all doors plus a queued successor
        // with a legal match preset, leaving costs and production clocks alone.
        private static void CarryingThroughput(RidgeMap survey)
        {
            const Hull kind=Hull.Scout;
            const int count=RidgeSite.ExitCount+2;
            var cfg=CapacityRules(("startAlloy",count*RidgeConfig.Standard.Price(kind)));
            int Run(bool park)
            {
                var d=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,cfg,
                    survey:survey,worldScale:true);
                CapacityStart(d);
                int start=d.Tick, host=Own(d,0,Hull.Base).Id;
                var existing=d.View(0).Units.Where(u=>u.Seat==0 && u.Kind==kind).Select(u=>u.Id).ToHashSet();
                for(int i=0;i<count;i++) Order(d,0,Maneuver.Train,host,(int)kind);
                var paid=Actor(d,0,host).Jobs;
                int stock=d.View(0).Stock, blockedAt=0, delay=0;
                var parked=new List<int>();
                for(int i=0;i<paid.Length;i++)
                {
                    int cycle=paid[i].Duration+paid[i].DeployTicks;
                    Advance(d,cycle);
                    var producer=Actor(d,0,host);
                    if(producer.State==Work.Blocked)
                    {
                        Require(park && i==RidgeSite.ExitCount && blockedAt==0 &&
                            producer.Queued==count-i && producer.QueueTicks==0 && producer.DeployTicks==0,
                            $"{survey.Code} unexpected exit blockage park={park} released={i} tick={d.Tick}");
                        blockedAt=i;
                        int since=d.Tick;
                        Advance(d,Duel.Rate);
                        Require(Actor(d,0,host).Jobs.SequenceEqual(paid.Skip(i)) && d.View(0).Stock==stock,
                            $"{survey.Code} changed held claims at {d.Tick}");
                        // Clear with player orders. No removing actors or rewinding clocks.
                        var map=d.View(0).Layout;
                        foreach(int id in parked)
                        {
                            var unit=Actor(d,0,id);
                            int gap=map.Scale.Gap(kind,kind);
                            var goal=(X:unit.X+Math.Sign(unit.X-producer.X)*2*gap,
                                Y:unit.Y+Math.Sign(unit.Y-producer.Y)*2*gap);
                            if(RidgeConvoy.Clear(map,kind,unit.X,unit.Y,goal.X,goal.Y))
                                March(d,0,id,goal);
                        }
                        Until(d,cycle,()=>Actor(d,0,host).Queued<count-i,
                            $"{survey.Code} no legal recovery from {i} occupied exits");
                        delay=d.Tick-since;
                    }
                    var view=d.View(0);
                    var born=view.Units.Where(u=>u.Seat==0 && u.Kind==kind && !existing.Contains(u.Id)).ToArray();
                    Require(born.Length==1 && Actor(d,0,host).Jobs.SequenceEqual(paid.Skip(i+1)) &&
                        view.Stock==stock,$"{survey.Code} release {i+1} lost a ticket, charged twice or duplicated a scout");
                    existing.Add(born[0].Id);
                    if(park && blockedAt==0)
                    {
                        parked.Add(born[0].Id);
                        Order(d,0,Maneuver.Stop,born[0].Id);
                    }
                }
                Require(paid.Length==count && park==(blockedAt>0) &&
                    d.Tick-start==paid.Sum(j=>j.Duration+j.DeployTicks)+delay,
                    $"{survey.Code} exit comparison incomplete park={park} blockedAt={blockedAt}");
                Console.WriteLine($"FLOW {survey.Code} rules={cfg.Digest:X8} park={park} released={count} "+
                    $"firstHeldOrder={(park?blockedAt+1:0)} elapsedTicks={d.Tick-start} delayTicks={delay} "+
                    $"recoveryTicks={(park?delay-Duel.Rate:0)}");
                return d.Tick-start-delay;
            }
            int open=Run(false),recovered=Run(true);
            Require(open==recovered,$"{survey.Code} production cadence changed after clearing a door");
        }

        // Both unique leads use their original actors, one per seat and deck.
        // There is no legal column of duplicate commanders to load-test.
        private static void CarryingLeads(RidgeMap survey)
        {
            var d=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,RidgeConfig.Standard,
                survey:survey,worldScale:true);
            CapacityStart(d);
            int reach=Bank+d.View(0).Layout.Scale.Wall(Hull.Lead);
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                int id=Own(d,seat,Hull.Lead).Id;
                int y=survey.SpanY(seat);
                d.SetObserverFixture(id,(OriginX+reach,y));
                March(d,seat,id,(OriginX-reach,y));
            }
            Advance(d,CarryingSeconds*Duel.Rate);
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                var lead=Own(d,seat,Hull.Lead);
                int remaining=Math.Max(0,2*reach-CarryingSeconds*lead.Speed);
                Require(lead.X<=OriginX-Bank && At(lead,(OriginX-reach+remaining,survey.SpanY(seat))),
                    $"{survey.Code} lead {seat} lost ground at {lead.X},{lead.Y}");
                Console.WriteLine($"TRAFFIC {survey.Code} Lead seat={seat} span={seat} "+
                    $"seconds={CarryingSeconds} centreCrossedBank=true shortOfGoalMm={remaining}");
            }
        }

        // Repeat the original mixed journey at increasing concurrent loads.
        // Other ground classes run full-width rows on both bridges. Bound the
        // column by unobstructed travel in the same one-minute leg window.
        private static void CarryingTraffic(RidgeMap survey, Hull kind, int lanes, bool mixed=false)
        {
            const int budget=CarryingSeconds*Duel.Rate;
            int seat=RidgeDesigns.Supports(Side.Custodians,kind)?0:1;
            var d=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,RidgeConfig.Standard,
                survey:survey,worldScale:true);
            CapacityStart(d);
            if(mixed)
            {
                Order(d,0,Maneuver.Found,0,(int)WorksAction.Commission);
                Order(d,0,Maneuver.Gather,RidgeHomestead.OpeningId(0,1),HomeNode(d.View(0).HomePad));
            }
            var view=d.View(seat);
            var map=view.Layout;
            int gap=map.Scale.Gap(kind,kind),pitch=gap+RowPaddingMm;
            int reach=Bank+(mixed?MixedSetbackMm:map.Scale.Wall(kind)+1000);
            int speed=d.Config.Speed(kind,view.Own);
            string label=$"{survey.Code} {(mixed?"Patrol+Worker":kind.ToString())} lanes={lanes}";
            Hull Role(int row)=>mixed && (row&1)!=0?Hull.Worker:kind;
            int LaneOffset(int lane)=>lane*gap-(lanes-1)*gap/2;
            // Increase depth one row at a time. Both directions must accept
            // every actual footprint, including the reversed order of rows.
            string? Obstruction(int count)
            {
                if((2*reach+(count-1)*pitch)*Duel.Rate>budget*speed) return "travel-window";
                for(int span=0;span<2;span++)
                for(int lane=0;lane<lanes;lane++)
                for(int row=0;row<count;row++)
                {
                    int y=map.SpanY(span)+LaneOffset(lane);
                    int east=OriginX+reach+pitch*row,west=OriginX-reach-pitch*(count-1-row);
                    var role=Role(row);
                    if(!RidgeConvoy.Fits(map,role,east,y) || !RidgeConvoy.Fits(map,role,west,y) ||
                        !RidgeConvoy.Clear(map,role,east,y,west,y))
                        return $"approach(span={span},lane={lane},row={row},role={role},west={west},east={east},y={y})";
                }
                return null;
            }
            int rows=0;
            string? blocked;
            while((blocked=Obstruction(rows+1))==null) rows++;
            Console.WriteLine($"LOAD {label} rows={rows} next={blocked}");
            Require(rows>0 && (!mixed || rows>=MixedRows),$"{label} insufficient legal rows");
            label+=$" rows={rows}";
            var column=new Dictionary<int,(int Span,int Y,int West,int East)>();
            using(new Scenario.Edit(d))
            for(int span=0;span<2;span++)
            for(int lane=0;lane<lanes;lane++)
            for(int row=0;row<rows;row++)
            {
                var role=Role(row);
                int dy=LaneOffset(lane);
                int y=map.SpanY(span)+dy;
                int east=OriginX+reach+pitch*row,west=OriginX-reach-pitch*(rows-1-row);
                int id=d.SpanFixture(seat,role,span,east-OriginX,dy,ore:role==Hull.Worker);
                column.Add(id,(span,y,west,east));
            }
            int staged=d.View(seat).Units.Where(a=>column.TryGetValue(a.Id,out var c) && c.Span==0).Sum(a=>a.Cargo);
            Require((staged>0)==(mixed || kind==Hull.Worker),$"{label} unexpected starting load");
            (int Arrival,int First,int Last)? previous=null;
            foreach(int direction in new[]{-1,1,-1})
            {
                int start=d.Tick,delivered=d.View(seat).Delivered;
                foreach(var (id,c) in column) March(d,seat,id,(direction<0?c.West:c.East,c.Y));
                var cleared=new HashSet<int>();
                int[] first={0,0},last={0,0},cargo={0,0};
                Until(d,budget,()=>
                {
                    int arrived=0;
                    foreach(var actor in d.View(seat).Units)
                    {
                        if(!column.TryGetValue(actor.Id,out var c)) continue;
                        if(At(actor,(direction<0?c.West:c.East,c.Y))) arrived++;
                        if(Math.Abs(actor.X-OriginX)<Bank && actor.Y!=c.Y)
                            throw Scenario.Timeout(d,$"{label} #{actor.Id} left assigned lane at {actor.X},{actor.Y}");
                        if(direction*(actor.X-OriginX)<Bank || !cleared.Add(actor.Id)) continue;
                        if(first[c.Span]==0) first[c.Span]=d.Tick;
                        last[c.Span]=d.Tick;
                        cargo[c.Span]+=actor.Cargo;
                    }
                    return arrived==column.Count;
                },$"{label} stalled from tick {start}");
                int local=d.View(seat).Delivered-delivered;
                var leg=(d.Tick-start,first[0]-start,last[0]-start);
                Require(cleared.Count==column.Count && cargo.All(n=>n==staged) &&
                    first[0]==first[1] && last[0]==last[1] && (rows==1 || first[0]<last[0]) &&
                    (!mixed || local>0) && (previous==null || previous==leg),
                    $"{label} inconsistent traffic or supply from tick {start}");
                previous=leg;
                Console.WriteLine($"TRAFFIC {label} from={start} to={d.Tick} direction={direction} "+
                    $"perDeck={column.Count/2} first={string.Join("/",first)} last={string.Join("/",last)} "+
                    $"cargo={string.Join("/",cargo)} localDelivered={local}");
            }
        }
    }
}
