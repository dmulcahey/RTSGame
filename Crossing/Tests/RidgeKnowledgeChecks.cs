#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal (int X,int Y)[] KnowledgePath(int actor) =>
            Find(actor)!.Path?.ToArray() ?? Array.Empty<(int,int)>();

        // Simulate a lift between the two surveys without staging sight,
        // navigation, decisions or removal of the previous report.
        internal void StageKnowledgeSite(int id,RidgeSite destination)
        {
            using var edit=new Scenario.Edit(this);
            var map=CurrentPassages;
            var vacant=map.WithSites(map.Structures.Where(site=>site.Id!=id).ToArray(),map.Supports);
            if(!vacant.Fits(destination)) throw new InvalidOperationException("Occupied relocation lot");
            var u=Find(id)!;
            u.X=destination.X;
            u.Y=destination.Y;
            u.Heading=destination.Heading;
            RidgeStop(u);
            RefreshBuildings();
        }
    }

    public static partial class DuelChecks
    {
        // The recipient's report stays identical while the other player
        // legally completes a depot in only one of two Watch recordings.
        internal static (RecordedMatch empty,RecordedMatch built) PlayedTwins(int seat)
        {
            const int seed=68231;
            int rival=1-seat;
            // Equal terrain seeds alone do not give the two seats the
            // same starting positions and quantities of private ore.
            var map=RidgeMap.Generate(seed,false).WithPrivateDeposits();
            var cfg=CapacityRules(("startAlloy",2000),("Depot.ticks",30));
            Duel Start()=>new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,cfg,false,map,7);
            var empty=Start();
            var built=Start();
            Require(map.HasPrivateDeposits && map.SameDeposits(empty.ResourceFixtureMap) &&
                map.SameDeposits(built.ResourceFixtureMap),"Hidden-depot control changed the deposit draw");
            using var a=Scenario.Record(empty,60,15,watch:true,seed:seed);
            using var b=Scenario.Record(built,60,15,watch:true,seed:seed);
            CapacityStart(empty);
            CapacityStart(built);
            var worker=Own(built,rival,Hull.Worker);
            var lot=LotPoint(built,rival,worker.Id,Hull.Depot,rival==0?1:-1);
            Require(built.Apply(rival,new Directive(Maneuver.PlaceDepot,worker.Id,lot.X,lot.Y)),
                "Hidden depot dispatch");
            // Cold-decode each independent seat stream once. Compare every
            // full snapshot, including retained events, throughout construction.
            var emptyStream=new SeatReceiver();
            var builtStream=new SeatReceiver();
            int completed=-1;
            while(built.Tick<=1800)
            {
                Require(emptyStream.ReadSnapshot(empty.View(seat)).SequenceEqual(builtStream.ReadSnapshot(built.View(seat))),
                    $"Seat {seat} learned of hidden order at {built.Tick}");
                if(completed<0 && built.View(rival).Units.Any(c=>c.Seat==rival && c.Kind==Hull.Depot && c.BuildTicks==0))
                    completed=built.Tick;
                if(completed>=0 && built.Tick>=completed+10) break;
                int tick=built.Tick;
                empty.Step();
                built.Step();
                Require(built.Tick==tick+1 && empty.Tick==built.Tick,
                    $"Seat {seat} twins stalled after {tick}, empty {empty.Tick}, built {built.Tick}, lot {lot}");
            }
            var crew=Actor(built,rival,worker.Id);
            Require(completed>0,$"No hidden depot by {built.Tick}, crew {worker.Id} {crew.State} at {crew.X},{crew.Y}, goal {crew.TargetX},{crew.TargetY}, lot {lot}");
            var one=a.Capture();
            var two=b.Capture();
            one.Verify();
            two.Verify();
            var absent=new RidgeWatch(one);
            var present=new RidgeWatch(two);
            foreach(int tick in new[]{completed,0,built.Tick})
            {
                absent.Seek(tick);
                present.Seek(tick);
                Require(SeatPacket(absent.Observe(seat)).SequenceEqual(SeatPacket(present.Observe(seat))),
                    $"Watch seat {seat} leaked a hidden change at {tick}");
                if(tick<completed) continue;
                foreach(int pov in new[]{rival,RidgeWatch.All})
                    Require(!absent.Observe(pov).Units.Any(c=>c.Kind==Hull.Depot) &&
                        present.Observe(pov).Units.Any(c=>c.Kind==Hull.Depot && c.Seat==rival),
                        "Missing positive control for hidden change");
                Require(!present.Display(seat).IsAllSeatsObserver && present.Display(RidgeWatch.All).IsAllSeatsObserver &&
                    present.Display(rival).Seat==rival && !present.Display(seat).Units.Any(c=>c.Kind==Hull.Depot),
                    "Switching through All exposed private units");
            }
            Console.WriteLine($"PASS unstaged twins for seat {seat} depot at {lot}, complete tick {completed}, end {built.Tick}");
            return (one,two);
        }

        // A new field report can extend sight while the match is paused.
        // The actor report, route planner and paid placement must agree at
        // every operation boundary, including when the pilot stands down.
        private static void KnowledgeScout(int seat)
        {
            const int gap=13000;
            int rival=1-seat;
            var cfg=CapacityRules(("Scout.sightMm",10000),("opticsPercent",60),("highSight",0),
                ("weatherTicks",300),("rainSight",50),("startAlloy",2000));
            var d=new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,true,
                RidgeMap.Generate(68231,false));
            using var record=Scenario.Record(d,60,15,watch:true);
            CapacityStart(d);
            var lot=ScaleLot(d,Hull.Depot,gap,137,rival);
            int depot=d.StageScaleActor(rival,Hull.Depot,(lot.X,lot.Y),lot.Heading);
            int scout=d.StageScaleActor(seat,Hull.Scout,lot.ToWorld(-lot.LocalHalfX-gap,0));
            int builder=Own(d,seat,Hull.Worker).Id;
            var spot=new Directive(Maneuver.Operate,scout,(int)FieldOp.Service);
            var leave=new Directive(Maneuver.Operate,scout,(int)FieldOp.StandDown);
            var move=new Directive(Maneuver.March,builder,lot.X,lot.Y);
            void Sight(Duel match,bool live,bool known)
            {
                var v=match.View(seat);
                bool found=v.Units.Any(c=>c.Id==depot);
                bool memory=v.Layout.Structures.Any(s=>s.Id==depot);
                Require(found==live && memory==known && v.Layout.Blocked(lot.X,lot.Y)==known &&
                    (RidgeSiting.Probe(v,builder,Hull.Depot,lot.X,lot.Y,lot.Heading).Length>0)==live &&
                    match.WatchReport(seat).Units.Any(c=>c.Id==depot)==live,
                    $"Seat {seat} tick {v.Tick} rev {v.ConfigRevision} expected live {live} known {known}, got {found}/{memory}");
            }
            Require(d.Apply(0,new Directive(Maneuver.Pause,1)),"Cannot pause sensor fixture");
            int paused=d.Tick;
            Sight(d,false,false);
            Require(!d.Apply(rival,spot) && d.Apply(seat,move),"Rejected authority or unseen route");
            int before=record.InputCount;
            Require(d.Apply(seat,spot),"Scout failed to report");
            int seen=record.InputCount;
            Sight(d,true,true);
            Require(!d.Apply(seat,move),"Planner accepted a disclosed occupied target");
            Require(d.Apply(seat,leave),"Scout failed to stand down");
            int lost=record.InputCount;
            Sight(d,false,true);
            Require(d.Tick==paused && !d.Apply(seat,move),"Unobserved memory was lost during pause");
            void Tune(string name,int value)
            {
                Require(d.Apply(0,new Directive(Maneuver.Tune,GridField(name),value,d.ConfigRevision)),
                    "Rejected live sight edit "+name);
            }
            Tune("Scout.sightMm",20000);
            Sight(d,true,true);
            Tune("Scout.sightMm",10000);
            Sight(d,false,true);
            Require(d.Apply(seat,spot) && d.Apply(0,new Directive(Maneuver.Pause,0)),"Cannot restart scout");
            while(d.Tick<cfg.WeatherTicks && d.Winner<0) d.Step();
            Require(d.Tick==cfg.WeatherTicks && RidgeTactics.Light(d.Config,d.Tick)==50,"Missing rain");
            Sight(d,false,true);
            var history=record.Capture();
            history.Verify();
            var cursor=history.Open(paused,before);
            Sight(cursor.Game,false,false);
            cursor.Seek(paused,seen);
            Sight(cursor.Game,true,true);
            cursor.Seek(paused,lost);
            Sight(cursor.Game,false,true);
            cursor.Seek(paused,before);
            Sight(cursor.Game,false,false);
            Console.WriteLine($"PASS seat {seat} paused scout contact, stand-down, sight changes, rain and rewind");
        }

        private static (RidgeSite Lot,(int X,int Y) Start,(int X,int Y) Near,
            RidgeSite Relocation,(int X,int Y) Witness) HiddenWorkshopGround(Duel d,int seat,int builder,Contact eye)
        {
            const int heading=137, mirror=RidgeHeading.Turn-heading, witnessGap=5700;
            var opening=d.View(seat);
            var worker=opening.Units.Single(c=>c.Id==builder);
            var ground=d.OccupiedFixtureGround;
            var optics=opening.Units.Where(c=>c.Seat==seat && c.Health>0)
                .Select(c=>(c.X,c.Y,Range:RidgeTactics.MaximumSight(opening.Config,RidgeAdvance.Sight(opening,c))))
                .ToArray();
            int safety=2*ground.Scale.Wall(Hull.Worker);
            int hiddenGap=RidgeTactics.MaximumSight(opening.Config,RidgeAdvance.Sight(opening,worker))+safety;
            int relay=ground.ServiceId(opening.HomePad);
            var relayPoint=relay>=0 ? ground.ServicePoint(relay) : default;
            int shopRange=RidgeActions.ShopVision(opening.Own,opening.HomeWorks,opening.Config,opening.Tick);
            var shop=opening.HomeWorks.Point(ground,seat);
            bool Remote(RidgeSite site) =>
                optics.All(c=>site.Distance(c.X,c.Y)>c.Range+safety) &&
                (relay<0 || site.Distance(relayPoint.X,relayPoint.Y)>opening.Config.RelaySight+safety) &&
                (shopRange==0 || site.Distance(shop.X,shop.Y)>shopRange+safety);

            bool Sightline(RidgeSite site,(int X,int Y) stand)
            {
                var edge=site.Nearest(stand.X,stand.Y);
                return ground.FireLine(stand.X,stand.Y,edge.X,edge.Y);
            }

            bool WorksForWitness(RidgeSite site,(int X,int Y) stand) =>
                d.OpenForStage(eye.Id,stand.X,stand.Y) && Sightline(site,stand);

            // Search the occupied survey for independent physical controls.
            // A supported plate does not prove that a Worker can march to it.
            foreach(var p in SurveyStands(ground,(worker.X,worker.Y)))
            {
                var lot=RidgeSiting.Site(ground,0,1-seat,Hull.Workshop,p.X,p.Y,heading);
                var depot=RidgeSiting.Site(ground,0,seat,Hull.Depot,p.X,p.Y);
                if(!Remote(lot) || ground.Blocked(p.X,p.Y) || !ground.Fits(lot) || !ground.Fits(depot)) continue;
                for(int face=0;face<4;face++)
                {
                    var start=lot.ExitAt(face,hiddenGap);
                    var near=lot.ExitAt(face,witnessGap);
                    if(!d.OpenForStage(builder,start.X,start.Y) || !WorksForWitness(lot,near) ||
                        !RidgeConvoy.Clear(ground,Hull.Worker,start.X,start.Y,p.X,p.Y)) continue;

                    // A relocated workshop must remain beyond the staged
                    // builder's sight even while it executes the paid order.
                    foreach(var q in SurveyStands(ground,p))
                    {
                        var away=RidgeSiting.Site(ground,0,1-seat,Hull.Workshop,q.X,q.Y,mirror);
                        var turned=RidgeSiting.Site(ground,0,1-seat,Hull.Workshop,q.X,q.Y,heading);
                        if(!Remote(away) || lot.Overlaps(away) || away.Distance(start.X,start.Y)<=hiddenGap ||
                            !ground.Fits(away) || !ground.Fits(turned)) continue;
                        var oldCorner=away.ToWorld(away.LocalHalfX-500,-away.LocalHalfY+500);
                        var newCorner=turned.ToWorld(turned.LocalHalfX-500,turned.LocalHalfY-500);
                        if(ground.Blocked(oldCorner.X,oldCorner.Y) || ground.Blocked(newCorner.X,newCorner.Y) ||
                            !away.Blocks(oldCorner.X,oldCorner.Y) || away.Blocks(newCorner.X,newCorner.Y) ||
                            turned.Blocks(oldCorner.X,oldCorner.Y) || !turned.Blocks(newCorner.X,newCorner.Y)) continue;
                        for(int approach=0;approach<4;approach++)
                        {
                            var witness=away.ExitAt(approach,witnessGap);
                            if(WorksForWitness(away,witness) && Sightline(turned,witness) &&
                                !RidgeConvoy.Blocks(turned,Hull.Worker,witness.X,witness.Y))
                                return (lot,start,near,away,witness);
                        }
                    }
                    throw new InvalidOperationException($"No supported hidden relocation and exposed corners on {ground.Code} for seat {seat}");
                }
            }
            throw new InvalidOperationException($"No supported hidden workshop and continuous worker approach on {ground.Code} for seat {seat}");
        }

        private static void HiddenBranches(int seat)
        {
            int rival=1-seat;
            Side west=seat==0?Side.Custodians:Side.FarShore;
            var cfg=CapacityRules(("startAlloy",2000),("weatherTicks",0));
            var map=RidgeMap.Generate(68231,false);
            var d=new Duel(Arena.Ridge,west,west,cfg,false,map,7);
            using var record=Scenario.Record(d,2,1,watch:true);
            CapacityStart(d);
            int builder=Own(d,seat,Hull.Worker).Id;
            var eye=d.View(seat).Units.First(c=>c.Seat==seat && c.Kind==Hull.Worker && c.Id!=builder);
            var (lot,start,near,relocation,at)=HiddenWorkshopGround(d,seat,builder,eye);
            d.StageReach(builder,start);
            var before=record.Capture();
            var empty=before.Fork(before.EndTick);
            using var control=Scenario.Record(empty,2,1,watch:true);
            int id=d.StageScaleActor(rival,Hull.Workshop,(lot.X,lot.Y),lot.Heading);
            bool Same(Duel x,Duel y) => SeatPacket(x.View(seat)).SequenceEqual(SeatPacket(y.View(seat))) &&
                SeatPacket(x.WatchReport(seat)).SequenceEqual(SeatPacket(y.WatchReport(seat)));
            Require(Same(d,empty) && d.View(rival).Units.Any(c=>c.Id==id) &&
                d.View(seat).Own==Side.Custodians && d.View(seat).FactionOf(1-d.View(seat).Seat)==Side.FarShore,
                "An undiscovered occupant or faction changed a seat's initial report");

            // Compare fresh AI on isolated branches, including every attempted
            // order, acceptance and the controller's recorded memory.
            MatchInput[] Decision(RecordedMatch match)
            {
                var branch=match.Fork(match.EndTick);
                using var trace=Scenario.Record(branch,2,1,watch:true);
                branch.Think(seat);
                var inputs=trace.Capture();
                inputs.Verify();
                return inputs.Inputs.ToArray();
            }
            var first=Decision(before);
            var second=Decision(record.Capture());
            Require(first.Length==second.Length && first.Any(i=>i.Origin==InputOrigin.Controller) &&
                first.Any(i=>i.Origin==InputOrigin.Decision) && first.Zip(second,(a,b)=>
                    a.Origin==b.Origin && a.Seat==b.Seat && a.Accepted==b.Accepted && a.Order.Equals(b.Order) &&
                    (a.Data??Array.Empty<byte>()).SequenceEqual(b.Data??Array.Empty<byte>())).All(ok=>ok),
                "An unseen structure changed the controller's decisions");

            var move=new Directive(Maneuver.March,builder,lot.X,lot.Y);
            string Cue(Duel game)=>RidgeSiting.Probe(game.View(seat),builder,Hull.Depot,lot.X,lot.Y);
            bool Allowed(Duel game)=>Cue(game).Length==0;
            Require(RidgeConvoy.Fits(empty.OccupiedFixtureGround,Hull.Worker,lot.X,lot.Y) &&
                !RidgeConvoy.Fits(d.OccupiedFixtureGround,Hull.Worker,lot.X,lot.Y),
                "Workshop did not create the intended physical-only obstruction");

            string vacantCue=Cue(empty),occupiedCue=Cue(d);
            bool vacantMove=empty.Apply(seat,move);
            bool occupiedMove=d.Apply(seat,move);
            var vacantPath=empty.KnowledgePath(builder);
            var occupiedPath=d.KnowledgePath(builder);
            Require(vacantCue==occupiedCue && vacantMove==occupiedMove &&
                vacantPath.SequenceEqual(occupiedPath) && Same(d,empty),
                $"Unseen workshop changed the authorized cue, March, path or report for seat {seat}");
            Require(vacantCue.Length==0 && vacantMove && vacantPath.Length>0,
                $"Unoccupied survey control did not admit a depot cue and a nonempty March for seat {seat}: "+
                $"start={start}, lot={(lot.X,lot.Y)}, cue='{vacantCue}', March={vacantMove}, points={vacantPath.Length}");
            d.StageReach(eye.Id,near);
            d.Step();
            var sight=d.View(seat);
            Require(sight.Units.Any(c=>c.Id==id) && !Allowed(d) && !d.Apply(seat,move) &&
                d.KnowledgePath(builder).Length==0 && sight.Layout.Blocked(lot.X,lot.Y),
                "Discovered workshop did not stop a route into its occupied lot");
            d.StageReach(eye.Id,(eye.X,eye.Y));
            d.Step();
            var lost=record.Capture();
            lost.Verify();
            var memory=d.View(seat);
            Require(memory.Units.All(c=>c.Id!=id) && memory.Layout.Structures.Count(s=>s.Id==id)==1 &&
                memory.Layout.Blocked(lot.X,lot.Y) && Allowed(d),"Live data survived loss or stale memory vetoed a probe");
            var heldPacket=SeatPacket(memory,out var rejoined);
            var marker=rejoined.KnownBuildings.ToArray().Single(b=>b.Id==id);
            Require(!marker.VisibleNow && marker.LastSeenTick>=sight.Tick && marker.LastSeenTick<=memory.Tick &&
                marker.ObservedOwnerSeat==rival && marker.Kind==Hull.Workshop && marker.X==lot.X && marker.Y==lot.Y &&
                rejoined.ReportedContact(id)==null && heldPacket.SequenceEqual(SeatPacket(rejoined)),
                "Rejoin revived a target or lost its authorized date or last position");
            var destroyed=lost.Fork(lost.EndTick);
            var moved=lost.Fork(lost.EndTick);
            using var killed=Scenario.Record(destroyed,2,1,watch:true);
            using var shifted=Scenario.Record(moved,2,1,watch:true);
            destroyed.StrikeSite(id);
            var away=RidgeSiting.Site(moved.OccupiedFixtureGround,id,rival,Hull.Workshop,
                relocation.X,relocation.Y,relocation.Heading);
            moved.StageKnowledgeSite(id,away);
            d.Step();
            moved.Step();
            destroyed.Step();
            Require(Same(d,destroyed) && Same(d,moved) && !destroyed.View(rival).Units.Any(c=>c.Id==id) &&
                heldPacket.SequenceEqual(SeatPacket(memory)) &&
                moved.View(rival).Layout.Blocked(away.X,away.Y) && !moved.View(rival).Layout.Blocked(lot.X,lot.Y),
                "Hidden destruction or relocation leaked a removal, or physical occupancy was stale");
            foreach(var branch in new[]{d,destroyed,moved})
            {
                Require(!branch.Apply(seat,move) && Allowed(branch),"Last-known topology diverged under fog");
                var place=new Directive(Maneuver.PlaceDepot,builder,lot.X,lot.Y);
                Require(branch.Apply(seat,place),"A remembered site vetoed dispatch");
            }
            Require(Same(d,destroyed) && Same(d,moved) &&
                d.KnowledgePath(builder).SequenceEqual(moved.KnowledgePath(builder)) &&
                d.KnowledgePath(builder).SequenceEqual(destroyed.KnowledgePath(builder)),
                "Builder routing, escrow or refusal cues disclosed unseen occupancy");
            destroyed.StageReach(eye.Id,near);
            moved.StageReach(eye.Id,at);
            destroyed.Step();
            moved.Step();
            var open=destroyed.View(seat);
            var seen=ShelterPacket(moved,seat);
            Require(!open.Layout.Blocked(lot.X,lot.Y) && open.Layout.Structures.All(s=>s.Id!=id) &&
                seen.Units.Any(u=>u.Id==id && u.X==away.X && u.Heading==away.Heading) &&
                seen.Layout.Structures.Count(s=>s.Id==id)==1 && seen.Layout.Blocked(away.X,away.Y) &&
                !seen.Layout.Blocked(lot.X,lot.Y) && memory.Layout.Blocked(lot.X,lot.Y) &&
                !memory.Layout.Blocked(away.X,away.Y),"An observed change left two locations or rewrote an old snapshot");
            // A mirrored heading has identical broad bounds. Old corners
            // still have to clear and the new ones must obstruct immediately.
            var rotated=RidgeSiting.Site(moved.OccupiedFixtureGround,id,rival,Hull.Workshop,away.X,away.Y,lot.Heading);
            var oldCorner=away.ToWorld(away.LocalHalfX-500,-away.LocalHalfY+500);
            var newCorner=rotated.ToWorld(rotated.LocalHalfX-500,rotated.LocalHalfY-500);
            moved.StageKnowledgeSite(id,rotated);
            var changed=moved.View(seat);
            Require(seen.Layout.Blocked(oldCorner.X,oldCorner.Y) && !seen.Layout.Blocked(newCorner.X,newCorner.Y) &&
                !changed.Layout.Blocked(oldCorner.X,oldCorner.Y) && changed.Layout.Blocked(newCorner.X,newCorner.Y) &&
                changed.Layout.Structures.Single(s=>s.Id==id).Heading==rotated.Heading,
                "A heading change reused an old occupied corner");
            foreach(var capture in new[]{shifted,killed})
            {
                var history=capture.Capture();
                history.Verify();
                var replay=history.Open(lost.EndTick);
                Require(SeatPacket(replay.Game.View(seat)).SequenceEqual(SeatPacket(memory)),"Branch did not restore seat memory");
            }
            Console.WriteLine($"PASS seat {seat} hidden workshop, full paths, AI, discovery, loss, unseen destruction, relocation and replay");
        }

        private static void DeliberateObstruction(int seat)
        {
            var game=CapacityGame(CapacityRules(("startAlloy",2000),("Depot.ticks",30)));
            using var record=Scenario.Record(game,30,5);
            CapacityStart(game);
            int worker=Own(game,seat,Hull.Worker).Id;
            var lot=ScaleLot(game,Hull.Depot,5700,seat:seat);
            int first=game.StageScaleActor(seat,Hull.Depot,(lot.X,lot.Y));
            var view=game.View(seat);
            var producer=view.Layout.Structures.Single(s=>s.Id==first);
            bool Place(int x,int y)=>game.Apply(seat,new Directive(Maneuver.PlaceDepot,worker,x,y));
            Require(!Place(lot.X,lot.Y) && game.View(seat).Stock==view.Stock,
                "Solid overlap was accepted or charged");
            // Put solid material over an otherwise usable exit. The two
            // buildings do not touch and a different service face is free.
            foreach(int direction in new[]{1,-1})
            {
                int x=lot.X+direction*(2*lot.LocalHalfX+300);
                var next=new RidgeSite(0,seat,Hull.Depot,x,lot.Y);
                var exit=Enumerable.Range(0,4).Select(producer.Exit)
                    .FirstOrDefault(p=>next.Contains(p.X,p.Y) && !view.Layout.Blocked(p.X,p.Y));
                if(exit==default || RidgeSiting.Probe(view,worker,Hull.Depot,x,lot.Y)!="") continue;
                var stand=next.WorkFrontage(view.Layout).First();
                game.StageReach(worker,stand);
                Require(Place(x,lot.Y),"A free foundation was vetoed to protect a door");
                for(int i=0;i<120 && Actor(game,seat,worker).Placement;i++) game.Step();
                var result=game.View(seat);
                Require(result.Layout.Blocked(exit.X,exit.Y) && result.Stock==view.Stock-view.Config.Price(Hull.Depot) &&
                    result.Units.Any(c=>c.Kind==Hull.Depot && c.X==x && c.BuildTicks==0),
                    $"Blocked exit not respected at tick {game.Tick}, worker {worker} {Actor(game,seat,worker).State}");
                Console.WriteLine($"PASS seat {seat} solid overlap refused, player legally blocked an exit at {exit}");
                return;
            }
            throw new InvalidOperationException("Missing free lot alongside an unoccupied exit");
        }

        private static void KnowledgeIsolation()
        {
            var d=CapacityGame();
            using var proof=Scenario.Record(d,watch:true);
            CapacityStart(d);
            var before=d.SaveState();
            foreach(int pov in new[]{0,1,RidgeWatch.All})
            {
                var preview=d.WatchReport(pov);
                var replacement=new RidgeSite(123,0,Hull.Depot,RidgeLayout.OriginX,0);
                var retained=preview.Layout;
                Require(ReferenceEquals(retained,d.WatchReport(pov).Layout),"Repeated publication detached sites");
                void Private(object rows)
                {
                    Require(rows is not System.Collections.IList && rows is not System.Collections.ICollection &&
                        rows is not System.Collections.Generic.IList<RidgeSite>,"Writable or recoverable row storage");
                }
                Private(retained.Structures);
                Private(retained.Supports);
                // The permit directory is a read-only span. Editing a
                // detached copy must not alter the survey or the next cut.
                ReadOnlySpan<RidgeMap.TidalSpan> permits=retained.Spans;
                var slots=permits.ToArray();
                for(int id=0;id<slots.Length;id++)
                {
                    var beforeEdit=slots[id];
                    slots[id]=default;
                    var fresh=preview.Layout.Spans[id];
                    Require(fresh.X<fresh.TX && (fresh.X,fresh.Y,fresh.TX,fresh.TY)==
                        (beforeEdit.X,beforeEdit.Y,beforeEdit.TX,beforeEdit.TY),
                        "Permit edit reached a published crossing");
                }
                var edited=retained.Structures.ToArray();
                edited[0]=replacement;
                var next=retained.WithSites(edited,retained.Supports);
                edited[0]=default;
                Require(!retained.HasPrivateDeposits && !next.HasPrivateDeposits && retained.SameDeposits(next),
                    "Editing a published footprint recovered or replaced private ore");
                Require(next.Structures[0].SameOccupancy(replacement) &&
                    !retained.Structures[0].SameOccupancy(replacement),"External edit retained by site generation");
                Require(before.SequenceEqual(d.SaveState()),"Reader changed authoritative sites for perspective "+pov);
            }
            Require(!d.Apply(RidgeWatch.All,Ready) && !d.Apply(2,Ready),"Watch or out-of-range seat submitted an order");
            bool rejected=false;
            try { _=d.View(RidgeWatch.All); }
            catch(ArgumentOutOfRangeException) { rejected=true; }
            Require(rejected,"Live client requested audience");
            Console.WriteLine("PASS immutable site publication and Watch authority");
        }
        internal static void RidgeKnowledgeChecks()
        {
            for(int seat=0;seat<2;seat++)
            {
                DeliberateObstruction(seat);
                HiddenBranches(seat);
                KnowledgeScout(seat);
                PlayedTwins(seat);
            }
            KnowledgeIsolation();
        }
    }
}
