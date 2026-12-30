#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal void StageNarrowTravel(int x,int y)
        {
            using var edit=new Scenario.Edit(this);
            int offset=RidgeScale.Site(Hull.Tower).HalfX+2600;
            RidgeAdd(1,Hull.Tower,(x-offset,y));
            RidgeAdd(1,Hull.Tower,(x+offset,y));
            RefreshBuildings();
        }

        internal int StageProcessionDoor(int x,int y)
        {
            using var edit=new Scenario.Edit(this);
            var train=RidgeAdd(0,Hull.Procession,(x,y),heading:900);
            if (!RidgeConvoy.Fits(CurrentPassages,train.Kind,x,y,train.Heading))
                throw new InvalidOperationException("Parked Procession needs a clear side.");
            return train.Id;
        }

        // Stage a single usable exit on a rotated producer. The two flanking
        // workers cover only the side stands. The last worker either parks
        // inside the Heavy's gap or approaches from several metres away.
        internal (int Worker,(int X,int Y) Door,(int X,int Y) Away) StageScaleDoor(int id,bool parked,(int X,int Y) stand)
        {
            using var edit=new Scenario.Edit(this);
            var host=Find(id)!;
            units.RemoveAll(u=>u.Seat==host.Seat && u!=host);
            host.X=host.TargetX=stand.X;
            host.Y=host.TargetY=stand.Y;
            host.Heading=347;
            RefreshBuildings();
            var site=SiteOf(host);
            var door=RidgeConvoy.Door(site,Hull.Heavy,0);
            (int X,int Y) Outside(int across,int outward) =>
                site.ToWorld(site.LocalHalfX+RidgeScale.Service(Hull.Heavy)+outward,across);
            int Crew((int X,int Y) p)
            {
                if (!RidgeConvoy.Fits(CurrentPassages,Hull.Worker,p.X,p.Y))
                    throw new InvalidOperationException($"Occupied scale fixture stand {p}.");
                return RidgeAdd(host.Seat,Hull.Worker,p).Id;
            }
            for (int i=1;i<4;i++) Crew(RidgeConvoy.Door(site,Hull.Heavy,i));
            Crew(Outside(-2500,0));
            Crew(Outside(2500,0));
            var away=Outside(0,5800);
            return (Crew(parked ? Outside(0,2100) : away),door,away);
        }
    }

    public static partial class DuelChecks
    {
        internal static void ScaleCollisionChecks()
        {
            ScaleApertures();
            ScaleMixedTraffic();
            ScaleNarrowTravel();
            ScaleShelterDoor();
            ScaleProcessionDoor();
            ScalePaidDoor(false);
            ScalePaidDoor(true);
            Console.WriteLine("PASS scaled movement, rotated doors, straight clearance, paid hold, resume and cancellation.");
        }

        private static Duel ScaleDoorMatch()
        {
            var game=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,SiegeRules());
            Require(game.Apply(0,Ready) && game.Apply(1,Ready) && game.AllActiveSeatsReady &&
                ReferenceEquals(game.View(0).Layout.Scale,game.Scale),"Scaled collision fixture did not start.");
            return game;
        }

        // The original collision fixture extends 13 m beyond the depot.
        // Require a clear pad around it before staging the actual doors
        // and obstacles. Never select by the result of a route search.
        private const int ScalePadRadius=13000;
        private static (int X,int Y) ScaleContactPad(RidgeMap field,Func<int,int,bool>? accepts=null) =>
            OpenStrip(field,ScalePadRadius,ScalePadRadius,accept:(x,y)=>
                field.OpenTravel(Hull.Heavy,x-ScalePadRadius,y-ScalePadRadius,x+ScalePadRadius,y+ScalePadRadius) &&
                (accepts==null || accepts(x,y)));

        private static void ScaleApertures()
        {
            Require(RidgeScale.Sweep(Hull.Worker)==800 && RidgeScale.Sweep(Hull.Scout)==800 &&
                RidgeScale.Sweep(Hull.Patrol)==1000 && RidgeScale.Sweep(Hull.Heavy)==1350 &&
                RidgeScale.Wall(Hull.Heavy)==1450 && RidgeScale.Service(Hull.Heavy)==1600,
                "Light, Guard or Heavy swept scale drifted.");
            Require(RidgeScale.Gap(Hull.Worker,Hull.Scout)==1702 && RidgeScale.Gap(Hull.Worker,Hull.Heavy)==2250 &&
                RidgeScale.Gap(Hull.Patrol,Hull.Heavy)==2450 && RidgeScale.Gap(Hull.Heavy,Hull.Heavy)==2800,
                "Mixed-hull spacing lost the extreme travel envelope or the historical minimum.");
            var scaled=RidgeMap.Reference;
            var ground=scaled.ForDeployment();
            var (x,y)=ScaleContactPad(ground,(u,v)=>ground.Fits(new RidgeSite(11,0,Hull.Depot,u,v,377)));
            var host=new RidgeSite(11,0,Hull.Depot,x,y,377);
            var field=ground.WithSites(new[]{host});
            foreach (var kind in new[]{Hull.Worker,Hull.Scout,Hull.Patrol,Hull.Heavy})
            for (int i=0;i<RidgeSite.ExitCount;i++)
            {
                var p=RidgeConvoy.Door(host,kind,i);
                Require(Math.Abs(host.Distance(p.X,p.Y)-RidgeScale.Service(kind))<1 &&
                    !RidgeConvoy.Blocks(host,kind,p.X,p.Y),$"Rotated {kind} door {i} clipped its host.");
                Require(RidgeConvoy.Fits(ground,kind,p.X,p.Y),
                    $"Unoccupied ground blocked {kind} door {i} on {ground.Code} at {p}.");
                Require(RidgeConvoy.Fits(field,kind,p.X,p.Y),
                    $"Installing the depot closed a clear rotated {kind} door {i} at {p}.");
            }
            // Move the Heavy 200 mm inward on the same face, leaving a
            // worker-sized stand. Only the depot may invalidate this goal.
            var close=host.ToWorld(host.LocalHalfX+1400,0);
            Require(!RidgeConvoy.Blocks(host,Hull.Worker,close.X,close.Y) &&
                RidgeConvoy.Blocks(host,Hull.Heavy,close.X,close.Y),
                "The rotated depot no longer separates Worker and Heavy clearance.");
            Require(RidgeConvoy.Fits(ground,Hull.Heavy,close.X,close.Y) &&
                RidgeConvoy.Fits(field,Hull.Heavy,x+ScalePadRadius,y) &&
                RidgeConvoy.Plan(ground,Hull.Heavy,x+ScalePadRadius,y,close.X,close.Y)!=null,
                $"Heavy needs an open approach before siting the depot on {ground.Code} at {close}.");
            Require(RidgeConvoy.Fits(field,Hull.Worker,close.X,close.Y) &&
                !RidgeConvoy.Fits(field,Hull.Heavy,close.X,close.Y) &&
                RidgeConvoy.Plan(field,Hull.Heavy,x+ScalePadRadius,y,close.X,close.Y)==null,
                "A Heavy used a worker-only stand.");
            // Choose a real diagonal crossing with usable approaches. A
            // legal dry detour says nothing about a particular cable's rating.
            var survey=BridgeSurvey(true);
            var empty=survey.ForDeployment();
            var (slot,west,east)=SkewLanding(empty);
            var (padX,padY)=ScaleContactPad(empty,(u,v)=>empty.OpenTravel(Hull.Procession,u,v,u,v));
            var opened=empty.OpenMask.With(slot);
            var steel=empty.WithGround(opened,slot,west,0,farY:east);
            var cable=empty.WithGround(opened,slot,west,0,true,east);
            var deck=steel.Deck(slot);
            int deckHeading=RidgeConvoy.Bearing(deck.TX-deck.X,east-west);
            int centre=steel.SpanX(slot);
            var centreY=steel.SpanYAt(slot,centre);
            (int X,int Y) Stand(Hull kind,int end)
            {
                var shoe=steel.BridgeAnchor(slot,end);
                int sign=end==0 ? -1 : 1;
                for(int arm=steel.Scale.Wall(kind)+Battlefield.CornerPad;arm<=empty.LandMargin;arm+=RidgeMap.ReliefPitch)
                {
                    int u=shoe.X+sign*arm,z=(int)Math.Round(steel.SpanYAt(slot,u));
                    if(!empty.Contains(u,z))break;
                    if(RidgeConvoy.Fits(empty,kind,u,z) && RidgeConvoy.Fits(steel,kind,u,z) &&
                        RidgeConvoy.Fits(cable,kind,u,z)) return (u,z);
                }
                throw new InvalidOperationException($"No {kind} stand at {empty.Code} crossing {slot}, end {end}.");
            }
            foreach(var design in RidgeDesigns.All)
            {
                if(design.Speed<=0)continue;
                var offset=RidgeConvoy.Door(host,design.Kind,0);
                Require(Math.Abs(host.Distance(offset.X,offset.Y)-RidgeScale.Service(design.Kind))<1 &&
                    !RidgeConvoy.Blocks(host,design.Kind,offset.X,offset.Y),
                    $"{design.Kind} service point no longer follows the rotated bay.");
                Require(RidgeConvoy.Fits(empty,design.Kind,padX,padY,0),
                    $"{design.Kind} failed a clear stationary placement.");
                var from=Stand(design.Kind,0);
                var to=Stand(design.Kind,1);
                foreach(var span in new[]{steel,cable})
                {
                    var surface=span.Deck(slot);
                    double enter=0,leave=1;
                    int half=RidgeConvoy.Half(design.Width);
                    bool fits=half<=span.LaneClearance(slot);
                    bool aligned=surface.Clip(deck.X,west,deck.TX,east,half,RidgeConvoy.Half(design.Depth),
                        ref enter,ref leave,heading:deckHeading);
                    Require(aligned==fits && (!aligned || enter<=.5 && leave>=.5),
                        $"Physical opening disagrees with the rating for {design.Kind}.");
                    var route=RidgeConvoy.Plan(span,design.Kind,from.X,from.Y,to.X,to.Y);
                    Require(!fits || route!=null,$"{design.Kind} lost its supported route on {span.LaneClearance(slot)*2} mm.");
                    if(route==null)continue;
                    int px=from.X,py=from.Y,heading=-1;
                    foreach(var p in route)
                    {
                        Require(RidgeConvoy.Clear(span,design.Kind,px,py,p.X,p.Y,heading),
                            $"{design.Kind} could not turn or traverse its planned segment at {px},{py}.");
                        // A legal alternative cannot cross the centre line
                        // of a deck too narrow for this hull.
                        if(!fits && (px<=centre && p.X>=centre || px>=centre && p.X<=centre))
                        {
                            double fraction=p.X==px ? 0 : (centre-(double)px)/(p.X-px);
                            double at=py+fraction*(p.Y-py);
                            Require(!surface.Contains(centre,at),$"{design.Kind} used a forbidden cable.");
                        }
                        heading=RidgeConvoy.Bearing(p.X-px,p.Y-py);
                        (px,py)=p;
                    }
                    Require((px,py)==to,"Aligned route lost its exact goal.");
                }
            }
            int next=FieldSlot(steel,i=>i!=slot);
            Require(next>=0,"Missing independent cable for the alternate-route control");
            var twoDecks=steel.WithGround(opened.With(next),next,steel.SpanNearY(next),0,true,steel.SpanFarY(next));
            double ShuttleCost(RidgeMap map)
            {
                var from=Stand(Hull.Shuttle,0);
                var to=Stand(Hull.Shuttle,1);
                var route=RidgeConvoy.Plan(map,Hull.Shuttle,from.X,from.Y,to.X,to.Y);
                return route==null ? double.PositiveInfinity : RidgeStanding.RouteLength(from.X,from.Y,route);
            }
            double direct=ShuttleCost(steel);
            Require(!double.IsInfinity(direct) && ShuttleCost(twoDecks)<=direct+1,
                "An extra cable diverted a Shuttle off a nearer road.");
            foreach(int end in new[]{0,1})
            {
                var exit=Stand(Hull.Ward,end);
                Require(RidgeConvoy.Plan(steel,Hull.Ward,centre,centreY,exit.X,exit.Y,heading:deckHeading)!=null,
                    "An interrupted Ward could neither continue nor back off the skew deck.");
            }
            // A 5.2 m mouth admits a straight Sifter. Six degrees of yaw
            // projects over 5.22 m of its actual width and length.
            const Hull rig=Hull.Sifter;
            var pinch=scaled.WithSites(new[]{
                new RidgeSite(1,0,Hull.Tower,x-3600,y,1000,4000),
                new RidgeSite(2,0,Hull.Tower,x+3600,y,1000,4000)});
            Require(!RidgeConvoy.Fits(pinch,rig,x,y) && RidgeConvoy.Fits(pinch,rig,x,y,0) &&
                !RidgeConvoy.Fits(pinch,rig,x,y,60) &&
                RidgeConvoy.Plan(pinch,rig,x,y+9000,x,y,heading:0)!=null &&
                RidgeConvoy.Plan(pinch,rig,x,y,x,y+9000,heading:0)!=null &&
                !RidgeConvoy.Clear(pinch,rig,x,y,x+1,y,0),
                "A Sifter missed the straight aisle, turned broadside or failed to back out.");
        }

        private static void ScaleMixedTraffic()
        {
            foreach (var pair in new[]{(Hull.Worker,Hull.Heavy),(Hull.Patrol,Hull.Heavy),(Hull.Heavy,Hull.Heavy)})
            {
                var game=ScaleDoorMatch();
                var field=game.View(0).Layout;
                const int half=6000;
                int flank=field.Scale.Gap(Hull.Heavy,Hull.Heavy)+RidgeMap.ReliefPitch;
                var (x,y)=OpenStrip(field,half,flank,across:true,accept:(u,v)=>
                    field.OpenTravel(Hull.Heavy,u-half,v-flank,u+half,v+flank));
                var p=(X:x-half,Y:y);
                var q=(X:x+half,Y:y);
                int a=game.FleetActor(0,pair.Item1,p),b=game.FleetActor(0,pair.Item2,q);
                int gap=RidgeScale.Gap(pair.Item1,pair.Item2);
                March(game,0,a,q);
                March(game,0,b,p);
                var pa=Actor(game,0,a);
                var pb=Actor(game,0,b);
                for (int i=0;i<900 && (!At(pa,q) || !At(pb,p));i++)
                {
                    game.Step();
                    var na=Actor(game,0,a);
                    var nb=Actor(game,0,b);
                    Require(!RidgeFleet.Obstructs(0,0,pa.X-pb.X,pa.Y-pb.Y,na.X-nb.X,na.Y-nb.Y,gap),
                        $"Scaled {pair} lost {gap} mm swept separation at {game.Tick}.");
                    pa=na;
                    pb=nb;
                }
                Require(At(pa,q) && At(pb,p),$"Scaled {pair} could not pass on open ground.");
            }
        }

        private static void ScaleNarrowTravel()
        {
            var game=ScaleDoorMatch();
            var field=game.View(1).Layout;
            int offset=field.Scale.Site(Hull.Tower).HalfX+2600;
            var (x,y)=OpenStrip(field,17000,15000,accept:(u,v)=>
                field.OpenTravel(Hull.Sifter,u-offset,v,u+15000,v+16000) &&
                field.Fits(new RidgeSite(-1,1,Hull.Tower,u-offset,v)) &&
                field.Fits(new RidgeSite(-2,1,Hull.Tower,u+offset,v)));
            game.StageNarrowTravel(x,y);
            var start=(x,y+12500);
            int actor=game.FleetActor(1,Hull.Sifter,start);
            March(game,1,actor,(x,y));
            Until(game,20*Rate,()=>At(Actor(game,1,actor),(x,y)),"Sifter missed an aligned 5.2 m aisle.");
            Order(game,1,Maneuver.Stop,actor);
            Require(!Go(game,1,actor,x+100,y),"Stopped Sifter turned broadside in a narrow aisle.");
            March(game,1,actor,start);
            Advance(game,Rate);
            var backing=Actor(game,1,actor);
            Require(backing.Y>y && backing.FaceX==0 && backing.FaceY<0,
                "The Sifter flipped or stopped instead of backing out.");
            Until(game,20*Rate,()=>At(Actor(game,1,actor),start),"Interrupted Sifter failed to clear the mouth.");
            // The entire chassis passes an idle worker, but cannot rotate
            // broadside at the same point. Neither actor should be pushed.
            var worker=(x+7500,start.Item2+3500);
            int parked=game.FleetActor(1,Hull.Worker,worker);
            var finish=(x+15000,start.Item2);
            March(game,1,actor,finish);
            for (int i=0;i<20*Rate && !At(Actor(game,1,actor),finish);i++)
            {
                game.Step();
                Require(Actor(game,1,actor).Y==start.Item2 && At(Actor(game,1,parked),worker),
                    "A parked worker forced a detour through clear side space.");
            }
            Require(At(Actor(game,1,actor),finish),"A passing Sifter reserved a turning circle all the way.");
        }

        private static void ScaleShelterDoor()
        {
            var game=ScaleDoorMatch();
            int host=Own(game,0,Hull.Base).Id;
            Order(game,0,Maneuver.Train,host,(int)Hull.Heavy);
            Until(game,20*Rate,()=>Actor(game,0,host).Queued==0,"Heavy could not deploy at the opening HQ.");
            int rider=Own(game,0,Hull.Heavy).Id;
            Order(game,0,Maneuver.Shelter,rider,host);
            Until(game,20*Rate,()=>game.View(0).Residents.Any(c=>c.Id==rider),"Heavy could not enter its own HQ.");
            Order(game,0,Maneuver.Evacuate,host,rider);
            game.Step();
            var guest=Actor(game,0,rider);
            var site=game.View(0).Layout.Structures.Single(s=>s.Id==host);
            Require(Math.Abs(site.Distance(guest.X,guest.Y)-RidgeScale.Service(Hull.Heavy))<1 &&
                game.View(0).Residents.All(c=>c.Id!=rider),"The returning Heavy did not clear its door.");
        }

        private static void ScaleProcessionDoor()
        {
            var game=ScaleDoorMatch();
            var field=game.View(0).Layout;
            var (x,y)=ScaleContactPad(field,(u,v)=>RidgeConvoy.Fits(field,Hull.Procession,u,v,900));
            int host=game.StageProcessionDoor(x,y);
            var site=new RidgeSite(Actor(game,0,host));
            var door=site.ToWorld(site.LocalHalfX+RidgeScale.Service(Hull.Heavy),0);
            int rider=game.FleetActor(0,Hull.Heavy,(door.X,door.Y+3400));
            Order(game,0,Maneuver.Shelter,rider,host);
            var walk=Actor(game,0,rider);
            Require((walk.TargetX,walk.TargetY)==door,"A stopped Procession reserved a full turn for boarding.");
            Until(game,10*Rate,()=>game.View(0).Residents.Any(c=>c.Id==rider),
                "Heavy couldn't walk to the side of a stopped Procession.");
            Order(game,0,Maneuver.Evacuate,host,rider);
            game.Step();
            Require(At(Actor(game,0,rider),door),"A Procession dropped its passenger beyond the actual door.");
        }

        private static void ScalePaidDoor(bool parked)
        {
            var game=ScaleDoorMatch();
            int host=Own(game,0,Hull.Base).Id;
            var field=game.View(0).Layout;
            var stand=ScaleContactPad(field,(u,v)=>field.Fits(new RidgeSite(host,0,Hull.Base,u,v,347)));
            var setup=game.StageScaleDoor(host,parked,stand);
            var start=game.View(0);
            Order(game,0,Maneuver.Train,host,(int)Hull.Heavy);
            var job=Actor(game,0,host).Jobs.Single();
            int paid=start.Stock-job.Alloy,rare=start.Rare-job.Rare;
            Require(job.Alloy==start.Config.Price(Hull.Heavy) && job.Rare==start.Config.RareCost(Hull.Heavy) &&
                game.View(0).Stock==paid && game.View(0).Rare==rare,"Incorrect Heavy payment.");
            Advance(game,job.Duration+job.DeployTicks-1);
            if (!parked) March(game,0,setup.Worker,setup.Door);
            game.Step();
            if (parked)
            {
                game.DamagePost(host,Actor(game,0,host).Health-1);
                Advance(game,2*job.Duration+5*Rate);
                var waiting=Actor(game,0,host);
                Require(waiting.State==Work.Blocked && waiting.Jobs.Single().Equals(job) &&
                    game.View(0).Units.All(c=>c.Seat!=0 || c.Kind!=Hull.Heavy) &&
                    game.View(0).Stock==paid && game.View(0).Rare==rare,
                    "Actual occupant failed to hold the original paid Heavy through damage.");
                var checkpoint=game.CaptureCheckpoint();
                var other=Scenario.Staged(checkpoint.Restore());
                Require(checkpoint.State.SequenceEqual(other.SaveState()) && other.View(0).Layout.Scale.PhysicalRevision==game.Scale.PhysicalRevision,
                    "Blocked ticket failed exact scaled restoration.");
                var cancel=new Directive(Maneuver.CancelJob,host,job.Id);
                Require(game.Apply(0,cancel) && !game.Apply(0,cancel),"Repeated blocked cancellation refunded twice.");
                March(game,0,setup.Worker,setup.Away);
                March(other,0,setup.Worker,setup.Away);
                Advance(game,3*Rate);
                Require(game.View(0).Units.All(c=>c.Seat!=0 || c.Kind!=Hull.Heavy) &&
                    game.View(0).Stock==start.Stock && game.View(0).Rare==start.Rare,
                    "Cancellation duplicated the original payment or child.");
                game=other;
                Until(game,Rate,()=>Actor(game,0,host).Queued==0,"Paid Heavy failed to release after clearance.");
            }
            var child=Own(game,0,Hull.Heavy);
            Require(At(child,setup.Door) && Actor(game,0,host).Queued==0,
                "A distant destination vetoed the clear door or the Heavy used a worker-sized stand.");
            Advance(game,3*Rate);
            Require(game.View(0).Units.Single(c=>c.Seat==0 && c.Kind==Hull.Heavy).Id==child.Id &&
                game.View(0).Stock==paid && game.View(0).Rare==rare,
                "Deployment duplicated a child or charged the same ticket twice.");
        }
    }
}
