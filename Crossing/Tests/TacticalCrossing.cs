#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Use the same point optics and prospective bridge geometry as the
        // completed-deck publication. An unbuilt field site remains private.
        internal bool CrossingScoutSight(int seat,RidgeMap ground,(int X,int Y) from,(int X,int Y) to)
        {
            var sensor=RidgeAdvance.Observe(Config,0,sides[seat],Hull.Scout,study[seat].Fit,false,false);
            return GroundSight(new SensorOrigin(from.X,from.Y,sensor),to.X,to.Y,proposal:ground);
        }

        internal bool CrossingScoutSeesDeck(int seat,RidgeMap ground,int span,(int X,int Y) from) =>
            new[]{-1,0,1}.Any(edge=>CrossingScoutSight(seat,ground,from,SpanPoint(ground,span,edge)));
    }

    public static partial class DuelChecks
    {
        internal static void RecordedCrossings()
        {
            for(int bank=0;bank<2;bank++) TacticalCrossing(bank);
        }

        private sealed record CrossingStands(int HomeEnd,(int X,int Y) HomeCrew,(int X,int Y) RivalCrew,
            (int X,int Y) Gun,(int X,int Y) Enemy,(int X,int Y) Guard,(int X,int Y) Load,
            (int X,int Y) Exposed,(int X,int Y) Goal,(int X,int Y) Park,(int X,int Y) Observe);

        // Commit both legal openings first. An ambush in firing range is
        // intentionally invalid as an opening. Stage only the encounter,
        // then use the ordinary player orders and simulation ticks.
        private static void TacticalCrossing(int bank)
        {
            var settings=RiverSettings().ToArray();
            settings[GridField("weatherTicks")]=600;
            settings[GridField("rainSight")]=50;
            settings[GridField("magazine")]=4;
            settings[GridField("veteranKills")]=1;
            settings[GridField("Patrol.hp")]=120;
            settings[GridField("heavyVsGuard")]=200;
            settings[GridField("repairAmount")]=96;
            Require(RidgeConfig.TryCreate(settings,out var cfg),"Crossing settings");
            int rival=1-bank;
            // Check the whole encounter in the actual deck frame. An open
            // span does not certify the nearby ground, gun lines or withdrawal.
            CrossingStands? Stands(RidgeMap m,int span,Duel? occupied)
            {
                int homeEnd=bank;
                if(occupied!=null)
                {
                    var own=occupied.View(bank);
                    var home=m.Pad(own.HomePad);
                    homeEnd=RidgeBridgePermit.EndOf(m,span,home.X,home.Y);
                }
                int direction=homeEnd==0 ? -1 : 1;
                var homeCrew=CrewStand(m,span,homeEnd);
                var rivalCrew=CrewStand(m,span,1-homeEnd);
                var nearGun=DeckStation(m,span,direction*6000);
                var farGun=DeckStation(m,span,-direction*6000);
                bool Fits(Hull kind,(int X,int Y) pt) => occupied!=null
                    ? occupied.OpenProjectStand(kind,pt.X,pt.Y) : RidgeConvoy.Fits(m,kind,pt.X,pt.Y);
                bool Line((int X,int Y) from,(int X,int Y) to)=>m.FireLine(from.X,from.Y,to.X,to.Y);
                if(!Fits(Hull.Worker,homeCrew) || !Fits(Hull.Worker,rivalCrew) ||
                    !Fits(Hull.Heavy,nearGun) || !Fits(Hull.Heavy,farGun) || !Line(nearGun,farGun)) return null;
                int half=(int)Math.Ceiling(m.Spans[span].Length/2.0);
                var park=DeckStation(m,span,direction*(half+RidgeSite.Access),LaneHalfWidth);
                var watch=DeckStation(m,span,direction*(half+2*RidgeSite.Access),-LaneHalfWidth);
                if(!Fits(Hull.Heavy,park) || !Fits(Hull.Heavy,watch) || !Line(watch,homeCrew)) return null;
                int pitch=RidgeMap.ReliefPitch;
                var goal=DeckStation(m,span,direction*20000);
                if(!Fits(Hull.Worker,goal)) return null;
                foreach(int lateral in new[]{0,-pitch,pitch,-2*pitch,2*pitch})
                foreach(int edge in new[]{2200,-2200})
                {
                    var patrol=DeckStation(m,span,-direction*18000,lateral);
                    var cargo=DeckStation(m,span,-direction*20500,lateral);
                    var exposedWorker=DeckStation(m,span,-direction*18000,lateral+edge);
                    if(!Fits(Hull.Patrol,patrol) || !Fits(Hull.Worker,cargo) || !Fits(Hull.Worker,exposedWorker) ||
                        !Line(farGun,patrol) || !Line(patrol,exposedWorker) ||
                        occupied!=null && (!occupied.TacticalProbeShot(bank,patrol,Hull.Worker,exposedWorker) ||
                            !occupied.TacticalProbeSight(rival,Hull.Heavy,farGun,bank,Hull.Patrol,patrol))) continue;
                    var primary=RidgeConvoy.Plan(m,Hull.Worker,cargo.X,cargo.Y,goal.X,goal.Y);
                    if(primary!=null && Duel.CrossesDeck(m,span,cargo.X,cargo.Y,primary))
                        return new CrossingStands(homeEnd,homeCrew,rivalCrew,nearGun,farGun,patrol,cargo,
                            exposedWorker,goal,park,watch);
                }
                return null;
            }

            // A crossing and its receiver are one test input. The game's
            // receiver can use either bank of bays or a working side face.
            // Requiring a single preferred bay would discard legal services.
            int receiverLots=0,receiverDoors=0,receiverRoutes=0;
            string receiverRefusal="";
            (RidgeSite Site,(int X,int Y) Face)? Receiver(Duel game,RidgeMap paid,int entry,int link,int end,
                (int X,int Y) exit,(int X,int Y) builder,CrossingStands lane)
            {
                var view=game.View(bank);
                int founderId=Own(game,bank,Hull.Worker).Id;
                var ground=game.OccupiedFixtureGround;
                var inner=paid.BridgeAnchor(link,1-end);
                long dx=exit.X-inner.X,dy=exit.Y-inner.Y;
                bool Inland((int X,int Y) pt)=>(pt.X-exit.X)*dx+(pt.Y-exit.Y)*dy>0;
                int limit=8*RidgeMap.BridgeHalfWidth;
                var actors=new[]{(Hull.Worker,builder),(Hull.Worker,lane.RivalCrew),
                    (Hull.Heavy,lane.Gun),(Hull.Heavy,lane.Enemy),(Hull.Patrol,lane.Guard),
                    (Hull.Worker,lane.Load),(Hull.Worker,lane.Exposed)};
                foreach(var sitePoint in SurveyStands(paid,exit))
                {
                    if(Math.Max(Math.Abs(sitePoint.X-exit.X),Math.Abs(sitePoint.Y-exit.Y))>limit) break;
                    if(!Inland(sitePoint)) continue;
                    var site=RidgeSiting.Site(ground,0,bank,Hull.Base,sitePoint.X,sitePoint.Y);
                    if(!ground.Fits(site) || !paid.Fits(site) || RidgeSiting.InUse(view,site,founderId) ||
                        RidgeConvoy.Blocks(site,Hull.Worker,exit.X,exit.Y) ||
                        actors.Any(a=>RidgeConvoy.Blocks(site,a.Item1,a.Item2.X,a.Item2.Y))) continue;
                    receiverLots++;
                    string refusal=RidgeSiting.Probe(view,founderId,Hull.Base,site.X,site.Y);
                    if(refusal.Length!=0) { receiverRefusal=refusal; continue; }
                    var withSite=paid.WithSites(paid.Structures.Append(site).ToArray(),paid.Supports);
                    var doors=Enumerable.Range(0,SlotCount).SelectMany(i=>new[]{site.Delivery(i,true),site.Delivery(i,false)})
                        .Concat(Enumerable.Range(0,RidgeSite.Faces).Select(site.Approach));
                    if(!doors.Any(door=>!withSite.Blocked(door.X,door.Y) &&
                        withSite.Visible(door.X,door.Y,site.X,site.Y) &&
                        RidgeConvoy.Plan(withSite,Hull.Worker,exit.X,exit.Y,door.X,door.Y)!=null)) continue;
                    receiverDoors++;
                    var before=withSite.WithPassages(withSite.OpenMask.With(entry));
                    var primary=RidgeConvoy.Plan(before,Hull.Worker,lane.Load.X,lane.Load.Y,lane.Goal.X,lane.Goal.Y);
                    var bypass=RidgeConvoy.Plan(withSite,Hull.Worker,lane.Load.X,lane.Load.Y,exit.X,exit.Y);
                    if(primary==null || !Duel.CrossesDeck(before,entry,lane.Load.X,lane.Load.Y,primary) ||
                        bypass==null || !Duel.CrossesDeck(withSite,link,lane.Load.X,lane.Load.Y,bypass)) continue;
                    receiverRoutes++;
                    foreach(var face in RidgeSiting.WorkFaces(ground,site))
                    {
                        if(!Inland(face) || !game.OpenForStage(founderId,face.X,face.Y) ||
                            !RidgeConvoy.Fits(withSite,Hull.Worker,face.X,face.Y) ||
                            actors.Any(a=>Math.Max(Math.Abs(a.Item2.X-face.X),Math.Abs(a.Item2.Y-face.Y))<
                                ground.Scale.Gap(a.Item1,Hull.Worker))) continue;
                        return (site,face);
                    }
                }
                return null;
            }

            // Scout from outside sight and the work area after completion.
            // The lookout cannot interfere with the build before discovery.
            ((int X,int Y) Eye,(int X,int Y) Retreat)? Witness(Duel game,RidgeMap paid,int link,int end,
                (int X,int Y) builder,CrossingStands lane,(int X,int Y) delivery)
            {
                var opposite=paid.Approach(link,1-end);
                var inner=paid.BridgeAnchor(link,end);
                long dx=opposite.X-inner.X,dy=opposite.Y-inner.Y;
                int radius=cfg.Sight(Hull.Scout);
                int roundTrip=cfg.WeatherTicks-3*cfg.Period(Hull.Heavy)-
                    cfg.BridgeTicks(game.View(bank).Own,true)-2-Duel.Rate;
                int reach=roundTrip*cfg.Speed(Hull.Scout,game.View(rival).Own)/(2*Duel.Rate);
                var unopened=game.OccupiedFixtureGround;
                int sweep=unopened.Scale.Sweep(Hull.Scout);
                foreach(var eye in SurveyStands(paid,opposite))
                {
                    if(Math.Max(Math.Abs(eye.X-opposite.X),Math.Abs(eye.Y-opposite.Y))>radius) break;
                    if(!game.OpenProjectStand(Hull.Scout,eye.X,eye.Y) ||
                        !game.CrossingScoutSeesDeck(rival,paid,link,eye)) continue;
                    foreach(var shelter in SurveyStands(paid,eye))
                    {
                        long mx=shelter.X-eye.X,my=shelter.Y-eye.Y;
                        if(Math.Max(Math.Abs(mx),Math.Abs(my))>reach) break;
                        if(mx*dx+my*dy<=0 || mx*mx+my*my>(long)reach*reach ||
                            !game.OpenProjectStand(Hull.Scout,shelter.X,shelter.Y) ||
                            paid.MeetsLanding(link,paid.SpanNearY(link),paid.SpanFarY(link),
                                new RidgeSite(0,rival,Hull.Scout,shelter.X,shelter.Y,sweep,sweep,scale:paid.Scale)) ||
                            !RidgeConvoy.Clear(unopened,Hull.Scout,shelter.X,shelter.Y,eye.X,eye.Y) ||
                            !RidgeConvoy.Clear(paid,Hull.Scout,eye.X,eye.Y,shelter.X,shelter.Y) ||
                            game.CrossingScoutSeesDeck(rival,paid,link,shelter) ||
                            game.CrossingScoutSight(rival,unopened,shelter,builder) ||
                            new[]{delivery,lane.Gun,lane.Guard,lane.Load}
                                .Any(p=>game.CrossingScoutSight(rival,paid,shelter,p))) continue;
                        return (eye,shelter);
                    }
                }
                return null;
            }

            // The paid route must carry this same cargo from the same stand
            // across a different deck once the first crossing is gone.
            (int Entry,int Link,int End,int First,int Far,CrossingStands Stands,
                (RidgeSite Site,(int X,int Y) Face)? Service,
                ((int X,int Y) Eye,(int X,int Y) Retreat)? Observer)? PairFor(RidgeMap m,Duel? occupied=null)
            {
                var candidates=from i in Enumerable.Range(0,m.PublicCount)
                    where m.Open(i)
                    let encounter=Stands(m,i,occupied)
                    where encounter!=null
                    from j in Enumerable.Range(m.PublicCount,m.FieldCount)
                    from end in new[]{0,1}
                    let a=m.BridgeAnchor(i,encounter!.HomeEnd)
                    let b=m.BridgeAnchor(j,end)
                    let c=m.BridgeAnchor(i,1-encounter!.HomeEnd)
                    let e=m.BridgeAnchor(j,1-end)
                    orderby Math.Abs(a.X-b.X)+Math.Abs(a.Y-b.Y)+Math.Abs(c.X-e.X)+Math.Abs(c.Y-e.Y)
                    select (i,j,end,encounter!);
                foreach(var (i,j,end,encounter) in candidates)
                foreach(int move in new[]{1,-1})
                {
                    int first=m.SpanNearY(j)+move,far=m.SpanFarY(j)+move;
                    if(!m.CanBridge(j,first,far)) continue;
                    var builder=RidgeBridgePermit.BridgeFace(m,j,end,first,far,Hull.Worker,0);
                    if(!RidgeConvoy.Fits(m,Hull.Worker,builder.X,builder.Y) ||
                        occupied!=null && !occupied.OpenProjectStand(Hull.Worker,builder.X,builder.Y)) continue;
                    var paid=m.WithGround(m.OpenMask.Without(i).With(j),j,first,m.ClearedMask,farY:far);
                    var exit=paid.Approach(j,end);
                    if(!RidgeConvoy.Fits(paid,Hull.Patrol,exit.X,exit.Y) ||
                        occupied!=null && (!occupied.OpenProjectStand(Hull.Worker,exit.X,exit.Y) ||
                            !occupied.OpenProjectStand(Hull.Patrol,exit.X,exit.Y))) continue;
                    var cargo=encounter.Load;
                    var path=RidgeConvoy.Plan(paid,Hull.Worker,cargo.X,cargo.Y,exit.X,exit.Y);
                    if(path==null || !Duel.CrossesDeck(paid,j,cargo.X,cargo.Y,path) ||
                        RidgeConvoy.Plan(paid,Hull.Worker,exit.X,exit.Y,encounter.HomeCrew.X,encounter.HomeCrew.Y)==null ||
                        RidgeConvoy.Plan(paid,Hull.Heavy,encounter.Gun.X,encounter.Gun.Y,encounter.Park.X,encounter.Park.Y)==null ||
                        RidgeConvoy.Plan(paid,Hull.Heavy,encounter.Enemy.X,encounter.Enemy.Y,encounter.Observe.X,encounter.Observe.Y)==null)
                        continue;
                    if(occupied==null) return (i,j,end,first,far,encounter,null,null);
                    var service=Receiver(occupied,paid,i,j,end,exit,builder,encounter);
                    if(!service.HasValue) continue;
                    var observer=Witness(occupied,paid,j,end,builder,encounter,exit);
                    if(observer.HasValue) return (i,j,end,first,far,encounter,service,observer);
                }
                return null;
            }
            var survey=PassageBoard(m=>PairFor(m.ForDeployment()).HasValue,"paid tactical bypass",firstSeed:615);
            int seed=survey.SourceSeed??throw new InvalidOperationException("Missing tactical seed");
            var d=new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,survey,freePlacement:true);
            // The rain checkpoint precedes the rejected attack and the detour.
            // The staged crossing also supplies offscreen inspection of the
            // breach, collapse and repair. Enroll its audience before staging.
            using var recording=Scenario.Record(d,snapshotEvery:cfg.WeatherTicks,watch:true);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready) && d.AllActiveSeatsReady,"Crossing deployment");
            var live=d.View(bank);
            var map=live.Layout;
            const int goods=7;
            int founder=Own(d,bank,Hull.Worker).Id;
            string readyToBuild=RidgeSiting.Ready(live,founder,Hull.Base);
            Require(readyToBuild.Length==0,$"Cannot commission a forward HQ on {map.Code} seat {bank}: {readyToBuild}");
            var (entry,link,linkEnd,first,far,encounter,service,observer)=PairFor(map,d) ??
                throw new InvalidOperationException($"No occupied tactical bypass with a receiving HQ on {map.Code} seat {bank}: " +
                    $"{receiverLots} supported lots, {receiverDoors} accessible receiving frontages, " +
                    $"{receiverRoutes} with both routes intact. A lawful rival witness is also required. {receiverRefusal}");
            var (receiver,workFace)=service!.Value;
            var (lookout,retreat)=observer!.Value;
            var stand=encounter.HomeCrew;
            var preview=map.WithGround(map.OpenMask.With(link),link,first,map.ClearedMask,farY:far);
            var exit=preview.Approach(link,linkEnd);
            int y=exit.Y;
            Require(d.OpenProjectStand(Hull.Worker,exit.X,exit.Y) &&
                d.OpenProjectStand(Hull.Patrol,exit.X,exit.Y),$"Blocked landing on {map.Code} bank {bank}");
            int builder, other, gun, enemy, guard, load, exposed, witness;
            int Place(int seat,Hull kind,(int X,int Y) p,bool ore=false)
            {
                Require(d.OpenProjectStand(kind,p.X,p.Y),$"No open {kind} stand at {p} on {map.Code}");
                return d.StageCrossingActor(seat,kind,p.X,p.Y,ore);
            }
            using (new Scenario.Edit(d))
            {
                builder=Place(bank,Hull.Worker,RidgeBridgePermit.BridgeFace(map,link,linkEnd,first,far,Hull.Worker,0));
                other=Place(rival,Hull.Worker,encounter.RivalCrew);
                gun=Place(bank,Hull.Heavy,encounter.Gun);
                enemy=Place(rival,Hull.Heavy,encounter.Enemy);
                guard=Place(bank,Hull.Patrol,encounter.Guard);
                load=Place(bank,Hull.Worker,encounter.Load,true);
                exposed=Place(rival,Hull.Worker,encounter.Exposed);
                witness=Place(rival,Hull.Scout,retreat);
                d.StageReach(founder,workFace);
                var refusal=RidgeSiting.Probe(d.View(bank),founder,Hull.Base,receiver.X,receiver.Y);
                Require(refusal.Length==0,$"Forward HQ no longer qualifies after staging on {map.Code}: {refusal}");
            }

            static bool Private(DuelView v)=>v.Units.All(c=>c.Seat==v.Seat ||
                c.Crew.Lineage==0 && c.EscortId==0 && c.Cargo==0 && !c.RouteHeld &&
                c.TargetX==c.X && c.TargetY==c.Y);
            // Decode each seat's wire stream with its own survey. Preserve
            // the complete snapshot bytes for the delivery comparison.
            (DuelView Home,DuelView Away,byte[] HomeBytes,byte[] AwayBytes) Pair()
            {
                var left=PermitPacket(d,bank,out var a);
                var right=PermitPacket(d,rival,out var b);
                Require(a.Tick==d.Tick && b.Tick==d.Tick && a.Seat==bank && b.Seat==rival &&
                    Private(a) && Private(b),
                    $"Crossing {bank} mismatched tick or private crew leak at {d.Tick}");
                return (a,b,left,right);
            }

            // The opening duel outlasts the retained event tail. Read each
            // seat before any launch or impact drops out of its stream.
            void FightUntil(int tick)
            {
                while(tick-d.Tick>BattleEvent.RetentionTicks)
                {
                    Advance(d,BattleEvent.RetentionTicks);
                    Pair();
                }
                Advance(d,tick-d.Tick);
            }

            var start=Pair();
            int price=cfg.BridgePrice(start.Home.Own,true), duration=cfg.BridgeTicks(start.Home.Own,true);
            int balance=cfg.StartAlloy-price-cfg.Price(Hull.Base);
            Require(start.Home.Layout.FreePlacement &&
                first!=map.SpanNearY(link) && !start.Home.Layout.Open(link),"Expected an unbuilt free crossing");
            Order(d,bank,Maneuver.Found,0,(int)WorksAction.Commission);
            Order(d,bank,Maneuver.PlaceBase,founder,receiver.X,receiver.Y);
            CheckPermit(d,bank,RidgeBridgePermit.Place(map,builder,link,first,far),true);
            Order(d,bank,Maneuver.Attack,guard,exposed);
            bool UnknownLink(DuelView v)=>!v.Layout.Open(link) && !v.Passages[link].Seen &&
                v.Passages[link].Builder==0 && v.Passages[link].Y==map.SpanNearY(link) &&
                v.Passages[link].FarY==map.SpanFarY(link);
            bool ExactLink(DuelView v)=>v.Layout.Open(link) &&
                v.Layout.SpanNearY(link)==first && v.Layout.SpanFarY(link)==far;
            string Link(DuelView v)
            {
                var r=v.Passages[link];
                return $"open={r.Open} seen={r.Seen} endpoints={r.Y}/{r.FarY} builder={r.Builder} work={r.Left}/{r.Total} stock={v.Stock}";
            }
            FightUntil(duration-1);
            var work=Pair();
            Require(!work.Home.Layout.Open(link) && work.Home.Passages[link].Builder==builder &&
                work.Home.Passages[link].Left==1 && work.Home.Stock==balance &&
                UnknownLink(work.Away) && work.Away.Stock==cfg.StartAlloy,
                $"Free bridge quote or hidden construction at {d.Tick}: owner {Link(work.Home)}, rival {Link(work.Away)}");
            d.Step();
            var installed=Pair();
            Require(ExactLink(installed.Home) && installed.Home.Stock==balance && UnknownLink(installed.Away) &&
                installed.Away.Stock==cfg.StartAlloy,
                $"Completion changed hidden crossing or charges at {d.Tick}: owner {Link(installed.Home)}, rival {Link(installed.Away)}");
            March(d,bank,builder,stand);
            March(d,rival,witness,lookout);
            Until(d,OrderedTravelTicks(d,rival,witness,lookout)+Duel.Rate,()=>At(Actor(d,rival,witness),lookout),
                $"Rival scout failed to reach the field crossing lookout on {map.Code}");
            var open=Pair();
            Require(ExactLink(open.Home) && ExactLink(open.Away) && open.Away.Passages[link].Seen &&
                open.Home.Stock==balance && open.Away.Stock==cfg.StartAlloy,
                $"Wrong discovered endpoints or charge at {d.Tick}: owner {Link(open.Home)}, rival {Link(open.Away)}");
            March(d,rival,witness,retreat);

            // Start one attack and three regular breach volleys so the span
            // closes to new routes exactly one tick before rainfall.
            int period=cfg.Period(Hull.Heavy);
            int breach=cfg.WeatherTicks-2-3*period;
            Require(d.Tick<=breach,"Post-completion discovery ran past the pre-rain breach");
            FightUntil(breach);
            var ready=Pair();
            int rack=ready.Home.Own==Side.Custodians ? Math.Min(cfg.WorksRelease,ready.Home.HomeWorks.Rack) : 0;
            int total=goods+rack;
            var veteran=ready.Home.Units.Single(c=>c.Id==guard).Crew;
            Require(ready.Home.HomeWorks.Online && ready.Home.Units.Any(c=>c.Seat==bank &&
                c.Kind==Hull.Base && c.BuildTicks==0 && c.X==receiver.X && c.Y==receiver.Y),
                "Commissioning incomplete before the return");
            Require(At(ready.Away.Units.Single(c=>c.Id==witness),retreat),"Rival witness exposed the later approach by failing to withdraw");
            Require(veteran.Rank>0 && veteran.Lineage==guard &&
                veteran.Originals==CrewInfo.Size && veteran.Credits==1 && ready.Home.HonourRoll.Length==0 &&
                ready.Away.HonourRoll.Count(c=>c.Lineage==exposed && c.Members==0)==1 &&
                At(ready.Home.Units.Single(c=>c.Id==builder),stand),"Expected veteran and clear landing");
            Order(d,bank,Maneuver.Escort,guard,load);
            March(d,bank,load,encounter.Goal);
            Order(d,rival,Maneuver.Attack,enemy,guard);
            d.Step();
            var hit=Pair();
            var hurt=hit.Home.Units.Single(c=>c.Id==guard);
            bool Wound(BattleEvent e)=>e.Tick==hit.Home.Tick && e.Source==enemy && e.Target==guard &&
                !e.Lethal && e.Damage==hurt.Maximum-hurt.Health;
            Require(hurt.Crew.Originals>0 && hurt.Crew.Originals<CrewInfo.Size &&
                hurt.Crew.Members==hurt.Crew.Originals && hurt.Crew.Replacements==0 &&
                hurt.EscortId==load && hurt.Standby==Standby.Unsafe &&
                RidgeStanding.Support(hit.Home,hurt).Status.Contains("enemy") &&
                hit.Away.Units.Single(c=>c.Id==guard).Health==hurt.Health &&
                hit.Home.Events.Count(Wound)==1 && hit.Away.Events.Count(Wound)==1,
                $"Expected a surviving escort casualty at {d.Tick} hp={hurt.Health} crew={hurt.Crew.Members}");
            CheckPermit(d,rival,new Directive(Maneuver.Breach,enemy,entry),true);
            Order(d,bank,Maneuver.Attack,gun,enemy);
            Advance(d,3*period);
            var warning=Pair();
            var held=warning.Home.Units.Single(c=>c.Id==load);
            Require(d.Tick==cfg.WeatherTicks-1 && warning.Home.Passages[entry].Warning==cfg.CollapseTicks &&
                warning.Away.Passages[entry].Warning==cfg.CollapseTicks && held.RouteHeld && held.Cargo==goods &&
                warning.Away.Units.Single(c=>c.Id==enemy).Rounds==0 &&
                warning.Home.Events.Count(e=>e.Source==gun && e.Target==enemy)==3 &&
                warning.Home.Units.Single(c=>c.Id==gun).AttackId==enemy,
                $"Breach at {d.Tick} held={held.RouteHeld} warning={warning.Home.Passages[entry].Warning}");
            d.Step();
            var rain=Pair();
            Require(rain.Home.Units.All(c=>c.Id!=enemy) && rain.Home.Units.Single(c=>c.Id==gun).AttackId<0 &&
                rain.Away.Units.All(c=>c.Id!=gun) && rain.Away.Units.Single(c=>c.Id==enemy).Health>0 &&
                !d.Apply(bank,new Directive(Maneuver.Attack,gun,enemy)),"Rain left a legal target");
            Order(d,bank,Maneuver.Stance,gun,(int)FirePolicy.Hold);
            Advance(d,cfg.CollapseTicks-1);
            var cut=Pair();
            var resumed=cut.Home.Units.Single(c=>c.Id==guard);
            Require(!cut.Home.Layout.Open(entry) && !cut.Away.Layout.Open(entry) &&
                cut.Home.Units.Single(c=>c.Id==load).RouteHeld && resumed.EscortId==load &&
                resumed.Standby==Standby.Ready && resumed.Crew.Equals(hurt.Crew),
                "Expected held load and automatic escort recovery after contact loss");

            // One replacement March for the carrier only. Leave the escort
            // assignment on the wounded veteran from the hit to the receipt.
            March(d,bank,load,exit);
            var redirect=Pair().Home.Units.Single(c=>c.Id==load);
            Require(!redirect.RouteHeld && redirect.State==Work.Move && (redirect.TargetX,redirect.TargetY)==exit,
                "Manual order failed to supersede the hold");
            int loadTick=0,guardTick=0,delivery=0;
            byte[] midspan=Array.Empty<byte>();
            bool returning=false;
            void OnDeck(int x,int row,ref int tick)
            {
                var paid=open.Home.Layout.Deck(link);
                if(!paid.Contains(x,row)) return;
                double along=paid.Along(x,row);
                if(tick==0 && (2*linkEnd-1)*(along-paid.Length*.5)>=0 &&
                    Math.Abs(along-paid.Length*.5)<=RidgeMap.BreakHalf) tick=d.Tick;
            }
            int limit=d.Tick+400000*Duel.Rate/cfg.Speed(Hull.Worker,start.Home.Own);
            while(d.Tick<limit && d.Winner<0)
            {
                d.Step();
                var p=d.CrewStepSample(load,guard);
                if(!p.Free || !p.InSight || p.Escort!=load || p.Status!=Standby.Ready ||
                    (p.Cargo==goods ? p.Stock!=balance : !returning || p.Cargo!=0 || p.Stock!=balance+total))
                    throw new InvalidOperationException($"Crossing {bank} lost convoy at {d.Tick} {p}");
                OnDeck(p.X,p.Y,ref loadTick);
                OnDeck(p.GX,p.GY,ref guardTick);
                if(loadTick==d.Tick)
                {
                    midspan=d.SaveState();
                    var deck=Pair();
                    Require(!deck.Home.Layout.Open(entry) && deck.Home.Layout.Open(link) &&
                        deck.Home.Units.Single(c=>c.Id==load).Cargo==goods && deck.Home.Delivered==0 &&
                        deck.Away.Units.All(c=>c.Id!=load && c.Id!=guard),"Detour receipt or hidden crossing");
                }
                if(!returning && (p.X,p.Y)==exit)
                {
                    Require(loadTick>0 && guardTick>0,"Wrong detour");
                    Order(d,bank,Maneuver.Gather,load,HomeNode(start.Home.HomePad));
                    returning=true;
                }
                if(p.Cargo==0) { delivery=d.Tick; break; }
            }
            var paid=Pair();
            byte[] receipt=d.SaveState();
            var carrier=paid.Home.Units.Single(c=>c.Id==load);
            Require(delivery>0,$"No delivery bank={bank} t={d.Tick} {d.CrewStepSample(load,guard)} " +
                $"{carrier.State}/{carrier.Standby} to ({carrier.TargetX},{carrier.TargetY}) " +
                $"online={paid.Home.HomeWorks.Online}");
            var home=paid.Home.Units.Single(c=>c.Seat==bank && c.Kind==Hull.Base && c.BuildTicks==0 &&
                c.X==receiver.X && c.Y==receiver.Y);
            Require(AtFace(home,(carrier.X,carrier.Y)),"Credit away from a receiving face");
            Require(paid.Home.HomeWorks.Rack==ready.Home.HomeWorks.Rack-rack && paid.Home.Delivered==total &&
                paid.Home.Units.Single(c=>c.Id==guard).Crew.Equals(hurt.Crew) &&
                paid.Away.Units.All(c=>c.Id!=load && c.Id!=guard),"Delivery, crew or fog");
            Order(d,bank,Maneuver.Stop,guard);
            Order(d,bank,Maneuver.Stop,load);
            Order(d,bank,Maneuver.Repair,load,guard);
            int deadline=d.Tick+20*Duel.Rate;
            while(d.Tick<deadline && d.Winner<0 && Actor(d,bank,guard).Health<hurt.Maximum) d.Step();
            var recovery=Pair();
            var restored=recovery.Home.Units.Single(c=>c.Id==guard);
            Require(restored.Health==hurt.Maximum,$"No crew recovery {bank} t={d.Tick} hp={restored.Health} " +
                $"members={restored.Crew.Members} {d.CrewStepSample(load,guard)}");
            var crew=restored.Crew;
            Require(crew.Lineage==guard && crew.Members==CrewInfo.Size && crew.Originals==hurt.Crew.Originals &&
                crew.Replacements==CrewInfo.Size-crew.Originals && crew.Honours==veteran.Honours &&
                crew.Credits==veteran.Credits && crew.Rank==hurt.Crew.Rank && recovery.Home.HonourRoll.Length==0 &&
                recovery.Home.Stock==balance+total-cfg.RepairCost && recovery.Home.Delivered==total &&
                recovery.Home.Events.Count(e=>e.Tick==d.Tick && e.Source==load && e.Target==guard &&
                    e.Repaired==hurt.Maximum-hurt.Health)==1 &&
                recovery.Away.Events.All(e=>e.Source!=load && e.Target!=guard),"Paid crew replacement or hidden service");

            // The two guns still occupy the damaged deck. Both orders
            // reserve alloy but neither side can start work through a gun.
            int cost=cfg.BridgePrice(start.Home.Own,false);
            int rivalCost=cfg.BridgePrice(start.Away.Own,false);
            void Bid()
            {
                CheckPermit(d,bank,new Directive(Maneuver.Engineer,builder,entry),true);
                CheckPermit(d,rival,new Directive(Maneuver.Engineer,other,entry),true);
                var quote=Pair();
                Require(quote.Home.Passages[entry].Builder==builder && quote.Away.Passages[entry].Builder==other &&
                    quote.Home.Stock==recovery.Home.Stock-cost && quote.Away.Stock==cfg.StartAlloy-rivalCost,
                    "Two private escrows");
            }
            Bid();
            d.Step();
            var blocked=Pair();
            Require(Actor(d,bank,builder).Standby==Standby.Unsafe && Actor(d,rival,other).Standby==Standby.Unsafe &&
                blocked.Home.Passages[entry].Left==cfg.BridgeTicks(start.Home.Own,false) &&
                blocked.Away.Passages[entry].Left==cfg.BridgeTicks(start.Away.Own,false),"Worked through occupied steel");
            Order(d,bank,Maneuver.Stop,builder);
            Order(d,rival,Maneuver.Stop,other);
            var refund=Pair();
            Require(refund.Home.Stock==recovery.Home.Stock && refund.Away.Stock==cfg.StartAlloy,
                "Blocked repair lost a reservation");

            // Withdraw on orders. Observe the winning crew from the field
            // crossing so the losing side sees the job, never its duration.
            var park=encounter.Park;
            var observe=encounter.Observe;
            March(d,bank,gun,park);
            March(d,rival,enemy,observe);
            Until(d,90*Duel.Rate,()=>At(Actor(d,bank,gun),park) && At(Actor(d,rival,enemy),observe),
                "Guns did not clear the damaged deck");
            Require(Pair().Away.Units.Any(c=>c.Id==builder),"No witness to contested repair");
            Bid();
            d.Step();
            var handoff=Pair();
            Require(handoff.Home.Passages[entry].Builder==builder && handoff.Away.Stock==cfg.StartAlloy &&
                handoff.Home.Passages[entry].Left==cfg.BridgeTicks(start.Home.Own,false)-1 &&
                handoff.Away.Passages[entry].Builder==builder && handoff.Away.Passages[entry].Total==0 &&
                handoff.Away.Units.Single(c=>c.Id==other).Standby==Standby.NoLane,"Contested repair handoff");
            Advance(d,cfg.BridgeTicks(start.Home.Own,false)-1);
            var end=Pair();
            Require(end.Home.Layout.Open(entry) && end.Away.Layout.Open(entry) && end.Home.Layout.Open(link) &&
                end.Home.Delivered==total && end.Home.Stock==recovery.Home.Stock-cost && end.Away.Stock==cfg.StartAlloy,
                "Missing reopening or duplicate payment");
            // Reuse the live crossing, including the rejected rain order. Rewind
            // from the repaired deck to a point between checkpoints, then stop
            // just the carrier in a fork. Both branches retain the same crew.
            var bytes=recording.Capture().Encode();
            var archive=RecordedMatch.Read(bytes);
            archive.Verify();
            Require(archive.Inputs.TakeWhile(i=>i.Origin!=InputOrigin.Fixture)
                .Where(i=>i.Accepted && i.Order.Action==Maneuver.Commit).Select(i=>i.Seat).SequenceEqual(new[]{0,1}),
                "Crossing ambush preceded a legal two-seat deployment");
            Require(archive.Staged && archive.Seed==seed && archive.Inputs.Count(i=>i.Origin==InputOrigin.Fixture)==1 &&
                archive.Inputs.Any(i=>i.Tick==rain.Home.Tick && i.Order.Action==Maneuver.Attack && !i.Accepted),
                $"Crossing {bank} lost staging, seed or rejected rain order");
            var original=archive.Open(archive.EndTick);
            Require(original.Game.CanWatch,"Crossing recording lost its inspection audience");
            Require(original.Game.SaveState().SequenceEqual(d.SaveState()),$"Crossing {bank} reopening changed");
            original.Seek(loadTick);
            int checkpoint=original.RestoredTick;
            var stopped=archive.Fork(loadTick);
            Require(checkpoint==rain.Home.Tick && checkpoint<loadTick && loadTick-checkpoint<archive.SnapshotEvery &&
                original.Game.SaveState().SequenceEqual(midspan) && stopped.SaveState().SequenceEqual(midspan),
                $"Crossing {bank} seek from {checkpoint} to {loadTick} changed convoy state");
            var carried=Actor(stopped,bank,load);
            Order(stopped,bank,Maneuver.Stop,load);
            Advance(stopped,delivery-loadTick);
            var waiting=stopped.View(bank);
            var waitingLoad=waiting.Units.Single(c=>c.Id==load);
            var waitingGuard=waiting.Units.Single(c=>c.Id==guard);
            Require(waiting.Tick==delivery && At(waitingLoad,(carried.X,carried.Y)) && waitingLoad.Cargo==goods &&
                waitingLoad.Crew.Lineage==load && waitingLoad.Crew.Equals(carried.Crew) && waitingGuard.Crew.Equals(hurt.Crew) &&
                waitingGuard.EscortId==load && waiting.Delivered==0 && waiting.Stock==balance &&
                original.Game.SaveState().SequenceEqual(midspan),
                $"Crossing {bank} fork lost crew, credited a stationary load or changed its source at {delivery}");
            // Continue this restored convoy without loading a later checkpoint.
            original.Advance(delivery,archive.Position(delivery,beforeOrders:true));
            Require(original.Game.SaveState().SequenceEqual(receipt) &&
                SeatPacket(original.Game.View(bank)).SequenceEqual(paid.HomeBytes) &&
                SeatPacket(original.Game.View(rival)).SequenceEqual(paid.AwayBytes),
                $"Crossing {bank} original delivery or fog changed after branching at {loadTick}");
            Console.WriteLine($"PASS recorded crossing bank={bank} checkpoint={checkpoint} fork={loadTick} " +
                $"stopped/delivered=0/{total}@{delivery} inputs={archive.InputCount} bytes={bytes.Length} " +
                $"fingerprint={archive.FinalFingerprint}");
            Console.WriteLine($"PASS free crossing bank={bank} {start.Home.Own} {map.Code} y={y} open={open.Home.Tick} " +
                $"hit={hit.Home.Tick} survivors={hurt.Crew.Originals} " +
                $"warning={warning.Home.Tick} rain={rain.Home.Tick} cut={cut.Home.Tick} " +
                $"load/guard={loadTick}/{guardTick} credit={goods}+{rack}@{delivery} " +
                $"replacements={crew.Replacements}@{recovery.Home.Tick} " +
                $"contested repair={d.Tick} stock={end.Home.Stock}/{end.Away.Stock}.");
        }
    }
}
