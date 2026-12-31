#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal void FundSiteBid()
        {
            var __semanticPoint = Scenario.SemanticSetup.Before(this);
            FundSiteBidSemanticCore();
            if (__semanticPoint != null)
                Scenario.SemanticSetup.RecordGenerated(__semanticPoint, this, (tick, cursor, sha) =>
                    new Scenario.FundSiteBidPreparation(tick, cursor, sha));
        }

        private void FundSiteBidSemanticCore()
        {
            using var edit=new Scenario.Edit(this);
            stock[0]=Config.Price(Hull.Depot)+Config.Price(Hull.Tower);
            rare[0]=Config.RareCost(Hull.Depot)+Config.RareCost(Hull.Tower);
        }

        internal DuelView ConstructionInput() => ControllerView(0).Rules;
        internal bool BidSettled(int id) => Find(id) is Unit u && (u.RouteHeld || u.Foundation>0);

        private sealed partial class RidgeOpponent
        {
            // Block every alternate bid after normal sampling. No knowledge
            // of a physical occupant or of a competing crew reaches this plan.
            internal static Directive? IsolatedBid(DuelView v,Hull kind,(int X,int Y) focus,(int X,int Y) lot)
            {
                using var plan=new Decision(v,null);
                var ai=new RidgeOpponent();
                var supply=new SupplyMap(plan,ai.exhausted,(x,y)=>(x,y)!=lot,ai.reconsider,null,default);
                Directive? bid=null;
                supply.Dispatch(ai,kind,(focus.X,focus.Y,0,-1),plan.Workers,
                    (_,order)=>{bid=order;return true;});
                return bid;
            }
        }

        internal static Directive? ConstructionBid(DuelView v,Hull kind,(int X,int Y) focus,(int X,int Y) lot)
            => RidgeOpponent.IsolatedBid(v,kind,focus,lot);
    }

    public static partial class DuelChecks
    {
        // Construct from one recorded sighting. Only the hidden hostile's
        // loss is staged on the fork. Preview, dispatch and the final paid
        // foundation use the ordinary seat, controller and authority paths.
        internal static void RememberedConstruction()
        {
            var rules=Preset((GridField("sightPercent"),50));
            var host=RidgeMap.Reference.WithPrivateDeposits();
            var game=ScaleBattle(rules,map:host);
            game.FundSiteBid();
            int gap=RidgeTactics.MaximumSight(rules,rules.Sight(Hull.Worker))+3*Clearance;
            // A valid lot alone cannot guarantee a working specialist
            // exit. Isolate uncertainty from a real launch obstruction.
            var map=game.View(0).Layout;
            var job=RidgeDesigns.All.ToArray().Where(r=>RidgeDesigns.CanProduce(Hull.Depot,r.Kind))
                .OrderByDescending(r=>map.Scale.Radius(r.Kind)).Select(r=>r.Kind).DefaultIfEmpty(Hull.Worker).First();
            RidgeSite FindLot()
            {
                int pitch=RidgeMap.ReliefPitch;
                for(int x=OriginX+Bank+2*gap;x<OriginX+map.LandMargin-gap;x+=pitch)
                for(int y=MinY+gap;y<MaxY-gap;y+=pitch)
                {
                    var site=new RidgeSite(0,0,Hull.Depot,x,y,scale:map.Scale);
                    var watch=new RidgeSite(0,1,Hull.Tower,x,y,scale:map.Scale);
                    int far=x-site.HalfX-gap;
                    if(x<=map.MainCourse(y) || !map.Fits(site) || !map.Fits(watch) ||
                        !RidgeConvoy.Clear(map,Hull.Worker,far,y,x-site.HalfX-site.ServiceOffset,y) ||
                        !map.FireLine(x-site.HalfX-2*Clearance,y,x-watch.HalfX,y) ||
                        !map.FireLine(x,y,x+rules.Reach(Hull.Tower)*3/4,y)) continue;
                    for(int i=0;i<RidgeSite.ExitCount;i++)
                    {
                        var door=RidgeConvoy.Door(site,job,i);
                        if(RidgeConvoy.Fits(map,job,door.X,door.Y)) return site;
                    }
                }
                throw new InvalidOperationException($"Missing open {job} door and worker approach");
            }
            var lot=FindLot();
            var point=(lot.X,lot.Y);
            var away=lot.ToWorld(-lot.LocalHalfX-gap,0);
            var near=lot.ToWorld(-lot.LocalHalfX-2*Clearance,0);
            int worker=game.StageScaleActor(0,Hull.Worker,away);
            int hostile=-1;
            Bid(game,Hull.Depot,true);
            Bid(game,Hull.Tower,true);
            game.StageReach(worker,near);
            hostile=game.StageScaleActor(1,Hull.Tower,point,hold:true);
            game.Step();
            Directive Bid(Duel d,Hull kind,bool possible)
            {
                var v=d.View(0);
                var input=d.ConstructionInput();
                var selected=RidgeSiting.SelectBuilder(v,new[]{worker},kind,lot.X,lot.Y,out var reason);
                var shape=new RidgeSite(0,0,kind,lot.X,lot.Y,scale:v.Layout.Scale);
                int shift=kind==Hull.Depot ? Math.Max(2*Clearance,Math.Min(shape.HalfX,shape.HalfY)) :
                    v.Config.Reach(kind)*3/4;
                var focus=(lot.X+(lot.X<v.Layout.MainCourse(lot.Y) ? -shift : shift),lot.Y);
                var expected=new Directive(RidgeSiting.Action(kind),worker,lot.X,lot.Y);
                Require((selected?.Id==worker)==possible && (reason.Length==0)==possible &&
                    RidgeSiting.Ready(v,worker,kind).Length==0 &&
                    (RidgeSiting.Probe(input,worker,kind,lot.X,lot.Y).Length==0)==possible,
                    $"Wrong player or controller permission for {kind}, expected {possible}, {reason}");
                var offer=Duel.ConstructionBid(input,kind,focus,point);
                if(possible && offer==null)
                {
                    var chart=RidgeSiting.ForPlacement(input,shape);
                    var exits=Enumerable.Range(0,RidgeSite.ExitCount).Select(i=>RidgeConvoy.Door(shape,job,i));
                    Console.WriteLine($"Missing {kind} bid at tick {d.Tick}, "+
                        $"doors {exits.Count(p=>RidgeConvoy.Fits(chart,job,p.X,p.Y))}, "+
                        $"work faces {shape.WorkFrontage(input.Layout).Count()}/{shape.WorkFrontage(chart).Count()}, "+
                        $"wrecks {v.Wrecks.Count(w=>shape.Contains(w.X,w.Y))}");
                }
                Require(possible ? offer is Directive pick && pick.Same(expected) : !offer.HasValue,
                    $"Controller disagreed with seat on {kind}, expected {possible}, tick {d.Tick}, lot {point}, job {job}, fog {v.Config.Fog}, live {v.ReportedContact(hostile)!=null}");
                if(!possible) Require(!d.Apply(0,expected),"A visible blocker admitted a paid order");
                return expected;
            }
            Require(game.View(0).ReportedContact(hostile)!=null,"No initial sighting of hostile site");
            Bid(game,Hull.Tower,false);
            Bid(game,Hull.Depot,false);
            game.StageReach(worker,away);
            game.Step();
            var remembered=game.View(0);
            Require(remembered.ReportedContact(hostile)==null &&
                remembered.KnownBuildings.ToArray().Any(b=>b.Id==hostile && !b.VisibleNow),
                "No stale hostile site after the worker left");
            var record=game.Recording!.Capture();
            // The matching tower has an accessible work position, unlike
            // the smaller depot below. Its paid order must reach that face
            // before physical occupancy prevents the foundation.
            {
                var physical=Scenario.Fork(record,game.Tick);
                physical.Step();
                int before=physical.View(0).Stock;
                Scenario.Order(physical,0,Bid(physical,Hull.Tower,true));
                var paid=Actor(physical,0,worker);
                Require(!paid.RouteHeld && paid.Placement && paid.PaidAlloy==rules.Price(Hull.Tower),
                    "Matching footprint blocked before the approach");
                int bound=2*gap*Duel.Rate/rules.Speed(Hull.Worker,physical.View(0).Own);
                Scenario.Until(physical,bound,()=>physical.BidSettled(worker),"Occupied matching work face");
                var reached=Actor(physical,0,worker);
                var found=physical.View(0);
                var shape=new RidgeSite(0,0,Hull.Tower,lot.X,lot.Y,scale:found.Layout.Scale);
                Require(reached.RouteHeld && reached.Standby==Standby.NoLane && reached.FoundationId==0 &&
                    reached.PaidAlloy==rules.Price(Hull.Tower) && (reached.X,reached.Y)!=away &&
                    shape.WorkFrontage(found.Layout).Contains((reached.X,reached.Y)) &&
                    found.ReportedContact(hostile)!=null && !found.Units.Any(u=>u.Kind==Hull.Tower && u.Seat==0),
                    $"Occupied tower work face ({reached.X},{reached.Y}), standby {reached.Standby}, site {reached.FoundationId}");
                Scenario.Order(physical,0,new Directive(Maneuver.Stop,worker));
                Require(physical.View(0).Stock==before && !Actor(physical,0,worker).Placement,
                    "Stop after the occupied arrival did not return escrow");
                Console.WriteLine($"Occupied work face {reached.X},{reached.Y} refused at tick {physical.Tick}, Stop returned escrow");
            }
            var empty=Scenario.Fork(record,game.Tick);
            empty.StrikeSite(hostile);
            empty.Step();
            game.Step();
            Require(SeatPacket(game.View(0)).SequenceEqual(SeatPacket(empty.View(0))),
                "Unseen demolition leaked before dispatch");
            foreach(var d in new[]{game,empty})
            {
                Bid(d,Hull.Tower,true);
                var order=Bid(d,Hull.Depot,true);
                Scenario.Order(d,0,order);
                var crew=Actor(d,0,worker);
                Console.WriteLine($"Paid build approach {crew.X},{crew.Y} to {crew.TargetX},{crew.TargetY} "+
                    $"held={crew.RouteHeld} standby={crew.Standby} escrow={crew.PaidAlloy}");
                Require(crew.Placement && crew.FoundationId==0 && !crew.RouteHeld &&
                    crew.PaidAlloy==rules.Price(Hull.Depot),"No paid approach to the uncertain lot");
            }
            Require(SeatPacket(game.View(0)).SequenceEqual(SeatPacket(empty.View(0))),
                "Dispatch revealed physical occupancy");
            game.Step();
            empty.Step();
            Require(game.View(0).ReportedContact(hostile)==null &&
                SeatPacket(game.View(0)).SequenceEqual(SeatPacket(empty.View(0))),
                "Travel revealed physical occupancy before observation");
            foreach(var d in new[]{game,empty})
            {
                bool occupied=d==game;
                int left=2*gap*Duel.Rate/rules.Speed(Hull.Worker,d.View(0).Own);
                Scenario.Until(d,left,()=>d.BidSettled(worker),"Construction arrival");
                var crew=Actor(d,0,worker);
                var v=d.View(0);
                Require((crew.X,crew.Y)!=away && (v.ReportedContact(hostile)!=null)==occupied &&
                    (occupied ? crew.Standby==Standby.NoLane && crew.RouteHeld && crew.FoundationId==0 &&
                        crew.PaidAlloy==rules.Price(Hull.Depot) :
                        crew.FoundationId>0 && v.Units.Any(u=>u.Seat==0 && u.Kind==Hull.Depot &&
                            u.Id==crew.FoundationId && (u.X,u.Y)==point && u.BuildTicks>0)),
                    $"Failed physical recheck, occupied {occupied}, standby {crew.Standby}, site {crew.FoundationId}, tick {d.Tick}");
                Console.WriteLine($"Construction fog twin occupied={occupied} tick={d.Tick} standby={crew.Standby} foundation={crew.FoundationId}");
            }
            Require(rules.TrySet(GridField("fog"),0,out var lit),"Missing no-fog placement control");
            var clear=ScaleBattle(lit,map:host);
            clear.FundSiteBid();
            worker=clear.StageScaleActor(0,Hull.Worker,away);
            hostile=clear.StageScaleActor(1,Hull.Tower,point,hold:true);
            clear.Step();
            Require(clear.View(0).ReportedContact(hostile)!=null,"Missing no-fog physical blocker");
            Bid(clear,Hull.Depot,false);
            Bid(clear,Hull.Tower,false);
            Console.WriteLine("PASS construction uncertainty, live refusal, paid travel and physical recheck");
        }
    }
}
