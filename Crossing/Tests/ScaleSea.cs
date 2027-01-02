#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static void ScaleSea()
        {
            ResizeHarbor();
            MarineSpacing();
            foreach(int seat in new[]{0,1})
            {
                var chart=RidgeMap.Generate(68231,seat==1);
                // The station reached on the first tick lies outside the
                // unedited hull. Exercise the packet and a mid-ramp restore.
                string ship=RidgeScale.For(seat==0?Side.FarShore:Side.Custodians,Hull.Ferry).Key;
                var ferry=RidgeScale.Get(ship);
                var scaled=RidgeScale.Default.With(new RidgeScaleEdit(ship,ferry.Width*11/10,ferry.Depth*11/10));
                ScaleTransfer(chart.WithScale(scaled),seat,Hull.Heavy,1);
                ScaleTransfer(chart.WithScale(scaled),seat,Hull.Patrol,8);
                ScaleDock(chart.WithScale(scaled),seat);
                ClosedDock(chart,seat);
                ScaleDock(chart,seat);
                ScaleTransfer(chart,seat,Hull.Worker,1);
                ScaleTransfer(chart,seat,Hull.Lead,1);
                ScaleTransfer(chart,seat,Hull.Scout,1);
                ScaleTransfer(chart,seat,Hull.Heavy,2);
                ScaleTransfer(chart,seat,Hull.Heavy,4);
                ScaleTransfer(chart,seat,Hull.Patrol,8);
                ScaleTransfer(chart,seat,Hull.Heavy,5,mixed:true);
            }
        }

        private static void MarineSpacing()
        {
            var chart=RidgeMap.Generate(68231,true);
            var basis=RidgeScale.Default;
            var ship=basis.Get("CU-Ferry");
            var deeper=basis.With(new RidgeScaleEdit(ship.Key,depth:ship.Depth*11/10));
            var larger=deeper.With(new RidgeScaleEdit(ship.Key,width:ship.Width*11/10));
            var reset=larger.With(new RidgeScaleEdit(ship.Key,ship.Width,ship.Depth));
            var smaller=basis.With(new RidgeScaleEdit(ship.Key,ship.Width*9/10,ship.Depth*9/10));
            foreach(var scale in new[]{basis,deeper,larger,smaller,reset})
            {
                int radius=Math.Max(RidgeCoast.HullRadius,scale.Sweep(Hull.Ferry));
                int gap=2*radius+2;
                Require(scale.Gap(Hull.Ferry,Hull.Ferry)==gap,
                    $"Marine spacing {scale.Gap(Hull.Ferry,Hull.Ferry)} mm does not cover {radius} mm turns");
                var resized=chart.WithScale(scale);
                var game=PortTrial(resized,1,4);
                var map=game.View(1).Layout;
                var sea=map.Coast!;
                var beach=FleetLanding(map,1);
                var berth=beach.LandingBerth;
                int stop=map.Marine.StandOff;
                // Map bounds use inclusive stand-off. A rounded oblique
                // shore normal cannot define exact one-millimetre tangency.
                var edge=(X:OriginX,Y:sea.Top+stop-1);
                var clear=(X:OriginX,Y:sea.Top+stop);
                int outward=beach.Exit.X<beach.Berth.X ? -1 : 1;
                var inside=(X:beach.Exit.X+outward*(gap-1),beach.Exit.Y);
                var tangent=(X:beach.Exit.X+outward*gap,beach.Exit.Y);
                Require(map.Marine.HullRadius==radius && map.Marine.Separation==gap &&
                    scale.Gap(Hull.Cutter,Hull.Skimmer)==gap && resized.Marine.Separation==gap && chart.Marine.Separation==basis.Marine.Separation &&
                    !sea.Navigable(edge.X,edge.Y) && sea.Navigable(clear.X,clear.Y) &&
                    RidgeFleet.TryRamp(map,berth.X,berth.Y,out var ramp) && ramp.Landing==beach.Landing &&
                    RidgeFleet.InApproach(beach,inside.X,inside.Y) && !RidgeFleet.InApproach(beach,tangent.X,tangent.Y),
                    $"Marine approach, landing or resized drift at {radius} mm");
                // A real march can reach exact tangency, never one mm closer.
                // Exercise the moving grid as well as the short roster scan.
                int y=sea.Top+2*gap;
                Require(sea.Clear(OriginX,y,OriginX+gap+1,y),"Missing open water for spacing control");
                int moving=game.StageEstuary(1,Hull.Ferry,(OriginX+gap+1,y));
                game.StageEstuary(0,Hull.Ferry,(OriginX,y));
                if(scale==larger) game.StageMarchingLines(Duel.IndexedRoster,false);
                March(game,1,moving,(OriginX+gap,y));
                game.Step();
                Require(At(Actor(game,1,moving),(OriginX+gap,y)),"Blocked legal hull spacing");
                Require(game.TravelBuilds==(scale==larger ? 1 : 0),"Unexpected marine travel grid count");
                March(game,1,moving,(OriginX+gap-1,y));
                game.Step();
                Require(At(Actor(game,1,moving),(OriginX+gap,y)),"Ferry entered an occupied sweep");
            }
            Require(reset.PhysicalRevision==basis.PhysicalRevision && reset.Marine.Separation==19002 &&
                larger.Marine.Separation>deeper.Marine.Separation && deeper.Marine.Separation>19002 &&
                smaller.Marine.Separation==19002,"Marine enlargement, safety floor or rollback drift");
            // An untouched ferry must still work when the opposite design
            // determines the shared anchorage and the length of the walk.
            ScaleTransfer(chart.WithScale(larger),0,Hull.Patrol,8);
            Console.WriteLine($"PASS S7 marine spacing {basis.Marine.Separation}/{deeper.Marine.Separation}/"+
                $"{larger.Marine.Separation} mm, swept motion, approach, alternate boarding and reset");
        }

        private static void ResizeHarbor()
        {
            foreach(var side in new[]{Side.Custodians,Side.FarShore})
            {
                var design=RidgeScale.For(side,Hull.Dock);
                var edited=design.Resized(26080,31200,design.Height+33).Resized(26400,33000,design.Height);
                var pier=new RidgePier(edited);
                Require(pier.DockHalf==13200 && pier.SlipHalf==6050 && pier.DryLength==9900 &&
                    pier.WetLength==23100 && pier.Offset==6600 && pier.BerthDistance==11550 &&
                    pier.ServiceDistance==11900 && pier.ExitDistance==34100,"Dock sockets compounded a prior resize");
                var ferry=RidgeScale.For(side,Hull.Ferry);
                var second=ferry.Resized(ferry.SourceWidth+71,ferry.SourceDepth+17,ferry.Height+73)
                    .Resized(ferry.SourceWidth*11/10,ferry.SourceDepth*11/10,ferry.SourceHeight);
                int[] socketZ={-1540,1760,4125,6490};
                var heavy=RidgeScale.For(side,Hull.Heavy);
                for(int i=0;i<RidgeGangway.Stations;i++)
                {
                    Require(RidgeGangway.Station(second,i)==((i&1)==0 ? -1210 : 1210,socketZ[i/2]) &&
                        RidgeGangway.Point(side,i,0)==RidgeGangway.Station(side,i) &&
                        RidgeGangway.Point(side,i,RidgeGangway.Length(side,i))==(0,RidgeGangway.Landing),
                        $"Scaled {side} deck socket {i} misaligned");
                    // Even the largest passenger must clear all accessible
                    // parked places with the review's 85 mm per-side margin.
                    int length=RidgeGangway.Length(side,i);
                    var last=RidgeGangway.Station(side,i);
                    for(int mm=0;mm<=length;mm++)
                    {
                        var point=RidgeGangway.Point(side,i,mm);
                        Require(Math.Abs(point.X-last.X)<=1 && point.Z>=last.Z && point.Z<=last.Z+1,
                            "Ramp discontinuity");
                        last=point;
                        for(int j=0;j<RidgeGangway.Stations;j++)
                        {
                            if(i<=j && ((i^j)&1)==0) continue;
                            var other=RidgeGangway.Station(side,j);
                            Require(Math.Abs(point.X-other.X)>heavy.Width+170 ||
                                Math.Abs(point.Z-other.Z)>heavy.Depth+170,"Ramp crosses an occupied station");
                        }
                    }
                }
            }
            Console.WriteLine("PASS S7 second resize, both piers and all 16 deck sockets");
        }

        private static Duel PortTrial(RidgeMap chart,int seat,int capacity,int? draw=null)
        {
            var cfg=Preset((GridField("startAlloy"),1200),(GridField("weatherTicks"),0),
                (GridField("ferryCapacity"),capacity));
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,chart,draw??0);
            Require(!draw.HasValue || d.StartDraw==draw.Value,$"Reassigned port draw on {chart.Code}: {draw} to {d.StartDraw}");
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Scaled harbor readiness");
            d.Step();
            Require(d.View(seat).Layout.Scale.PhysicalRevision==chart.Scale.PhysicalRevision,"Harbor trial lost the requested scale");
            return d;
        }

        // The survey partitions the shoreline for lookup. Both crews can
        // reach either section, including when their starting roles swap.
        private static ShoreSite[] MainlandShores(RidgeCoast coast,Contact home,bool dock) =>
            coast.Beaches(home.X,home.Y,dock).Where(p=>p.Region<RidgeMap.Banks)
                .OrderBy(s=>(long)(s.X-home.X)*(s.X-home.X)+(long)(s.Y-home.Y)*(s.Y-home.Y)).ToArray();

        private static void ClosedDock(RidgeMap chart,int seat)
        {
            var d=PortTrial(chart,seat,4);
            var survey=d.View(seat);
            var map=survey.Layout;
            var sea=map.Coast!;
            int worker=Own(d,seat,Hull.Worker).Id;
            // Both pier fingers and the berth fit. A neighbouring headland
            // obstructs the turn before the new ship can make open water.
            var home=Own(d,seat,Hull.Base);
            foreach(var p in MainlandShores(sea,home,dock:true))
            foreach(int yawOffset in new[]{0,73,-73,130,-130})
            {
                int heading=(p.Heading+yawOffset+RidgeHeading.Turn)%RidgeHeading.Turn;
                if(!sea.TryDock(p.X,p.Y,out var s,heading:heading) || !sea.Navigable(s.Berth.X,s.Berth.Y) ||
                   sea.Navigable(s.Exit.X,s.Exit.Y) || map.Blocked(s.Service.X,s.Service.Y)) continue;
                int x=s.X;
                var body=RidgeSiting.Site(map,0,seat,Hull.Dock,x,s.Y,heading);
                if(!map.Fits(body)) continue;
                Require(map.Fits(body) && sea.Navigable(s.Berth.X,s.Berth.Y) &&
                    !sea.Navigable(s.Exit.X,s.Exit.Y) && !RidgeFleet.CanLaunch(map,s,seat) &&
                    RidgeSiting.Probe(survey,worker,Hull.Dock,x,s.Y,heading).Length==0,
                    "A closed launch corridor cannot veto a supported pier");
                d.StageReach(worker,s.Service);
                Scenario.Order(d,seat,new Directive(Maneuver.PlaceDock,worker,x,s.Y,heading));
                Until(d,1400,()=>d.View(seat).Units.Any(u=>u.Kind==Hull.Dock && u.BuildTicks==0),
                    "Intentionally obstructed pier");
                int dock=Own(d,seat,Hull.Dock).Id;
                Order(d,seat,Maneuver.Train,dock,(int)Hull.Ferry);
                int ticket=Actor(d,seat,dock).Jobs.Single().Id,stock=d.View(seat).Stock;
                Advance(d,survey.Config.Duration(Hull.Ferry)+30);
                Require(Actor(d,seat,dock).State==Work.Blocked && Actor(d,seat,dock).Jobs.Single().Id==ticket &&
                    stock==d.View(seat).Stock && d.View(seat).Units.All(u=>u.Kind!=Hull.Ferry),
                    "An intentionally closed launch must hold its paid job");
                Console.WriteLine($"PASS S7 blocked pier {chart.Code} seat {seat} retained ticket {ticket}");
                return;
            }
            throw new InvalidOperationException($"Missing obstructed shore {chart.Code} seat {seat}");
        }

        private static void ScaleDock(RidgeMap chart,int seat)
        {
            var d=PortTrial(chart,seat,4);
            var opening=d.View(seat);
            int worker=Own(d,seat,Hull.Worker).Id;
            var map=opening.Layout;
            var sea=map.Coast!;
            ShoreSite Find()
            {
                var home=Own(d,seat,Hull.Base);
                foreach(var p in MainlandShores(sea,home,dock:true))
                foreach(int yawOffset in new[]{73,-73})
                {
                    int heading=(p.Heading+yawOffset+RidgeHeading.Turn)%RidgeHeading.Turn;
                    if(!sea.TryDock(p.X,p.Y,out var s,heading:heading) ||
                       !RidgeFleet.CanLaunch(map,s,seat) || map.Blocked(s.Service.X,s.Service.Y)) continue;
                    var rally=s.At(62000);
                    var park=s.At(52000,seat==0 ? 26000 : -26000);
                    if(!sea.Clear(s.Exit.X,s.Exit.Y,rally.X,rally.Y) ||
                       !sea.Clear(s.Exit.X,s.Exit.Y,park.X,park.Y)) continue;
                    if(RidgeSiting.Probe(opening,worker,Hull.Dock,s.X,s.Y,s.Heading).Length==0) return s;
                }
                throw new InvalidOperationException($"No physical oblique harbor on {chart.Code} seat {seat}");
            }
            var site=Find();
            var pier=RidgeSiting.Site(map,0,seat,Hull.Dock,site.X,site.Y,site.Heading);
            var size=RidgeScale.Site(Hull.Dock);
            Require(pier.Heading==site.Heading && pier.LocalHalfX==size.HalfX &&
                pier.LocalHalfY==size.HalfY && RidgeSiting.TryShore(map,pier,out var reverse) &&
                (reverse.X,reverse.Y)==(site.X,site.Y) && reverse.Berth==site.Berth,"Lost rotated dock anchor");
            Require(!sea.TryDock(site.X,site.Y,out _,heading:(site.Heading+1800)%3600) &&
                !sea.TryDock(site.X,site.Y,out _,heading:3600),"Unsupported or inverted slip");
            d.StageReach(worker,site.Service);
            Scenario.Order(d,seat,new Directive(Maneuver.PlaceDock,worker,site.X,site.Y,site.Heading));
            Until(d,1400,()=>d.View(seat).Units.Any(u=>u.Kind==Hull.Dock && u.BuildTicks==0),"Installed oblique dock");
            var dock=ShelterPacket(d,seat).Units.Single(u=>u.Kind==Hull.Dock);
            Require(dock.Heading==site.Heading && (dock.X,dock.Y)==(site.X,site.Y),"Installed dock moved its order");
            int obstacle=d.StageEstuary(seat,Hull.Cutter,site.Exit);
            var target=site.At(62000);
            Order(d,seat,Maneuver.Rally,dock.Id,target.X,target.Y);
            Order(d,seat,Maneuver.Train,dock.Id,(int)Hull.Ferry);
            int ticket=Actor(d,seat,dock.Id).Jobs.Single().Id,stock=d.View(seat).Stock;
            Advance(d,opening.Config.Duration(Hull.Ferry)+20);
            var held=Actor(d,seat,dock.Id);
            Require(held.State==Work.Blocked && held.Jobs.Single().Id==ticket && stock==d.View(seat).Stock &&
                d.View(seat).Units.All(u=>u.Kind!=Hull.Ferry),"Blocked approach consumed a paid launch");
            var clear=site.At(52000,seat==0 ? 26000 : -26000);
            March(d,seat,obstacle,clear);
            Until(d,1400,()=>d.View(seat).Units.Any(c=>c.Kind==Hull.Ferry),"Freed paid launch");
            var ship=Own(d,seat,Hull.Ferry);
            Require(At(ship,site.Berth) && (ship.TargetX,ship.TargetY)==target &&
                Actor(d,seat,dock.Id).Jobs.Length==0 && d.View(seat).Stock==stock,"Launch lost berth, rally or payment");
            Until(d,1800,()=>At(Actor(d,seat,ship.Id),target),"Oblique launch to manual rally");
            Require(d.View(seat).Units.Count(u=>u.Kind==Hull.Ferry)==1,"Duplicate launch");
            Console.WriteLine($"PASS S7 dock {chart.Code} seat {seat} bearing {site.Heading} paid ticket {ticket}");
        }

        private static void ScaleTransfer(RidgeMap chart,int seat,Hull kind,int count,bool mixed=false)
        {
            var d=PortTrial(chart,seat,count<=2?4:8);
            var map=d.View(seat).Layout;
            var side=d.View(seat).Own;
            // Select a dry queue, a separate receiving apron and open
            // water between their actual moorings on this scaled survey.
            bool Clear(ShoreSite site,Hull actor,(int X,int Y) goal)
            {
                var lip=site.Landing;
                return RidgeConvoy.Clear(map,actor,lip.X,lip.Y,goal.X,goal.Y);
            }
            bool Usable(ShoreSite p)
            {
                var berth=p.LandingBerth;
                return RidgeFleet.TryLanding(map,p.X,p.Y,out var land) && land.Landing==p.Landing &&
                    RidgeFleet.TryRamp(map,berth.X,berth.Y,out var ramp) && ramp.Landing==p.Landing &&
                    RidgeConvoy.Fits(map,kind,p.Landing.X,p.Landing.Y);
            }
            bool Receive(ShoreSite p)
            {
                if(!Usable(p)) return false;
                if(kind==Hull.Worker) return Clear(p,Hull.Patrol,p.At(-7200,-5700)) &&
                    Clear(p,Hull.Worker,p.At(-9200,1500));
                if(count==1) return true;
                int step=map.Scale.Gap(kind,kind)+2;
                for(int i=-2;i<=2;i++)
                    if(!Clear(p,kind,p.At(-p.Step-2*step,i*step))) return false;
                return true;
            }
            // A queue may run across the dry face as well as straight inland.
            // Keep the nearest passenger first and require each loaded approach.
            (int X,int Y)[]? Queue(ShoreSite p)
            {
                if(!Usable(p)) return null;
                int pitch=Math.Max(3200,map.Scale.Gap(kind,kind)+2);
                int diagonal=(int)Math.Ceiling(pitch/Math.Sqrt(2));
                var row=new (int X,int Y)[count];
                foreach(var (depth,across) in new[]{(pitch,0),(diagonal,diagonal),(diagonal,-diagonal),(0,pitch),(0,-pitch)})
                {
                    int i=0;
                    for(;i<count;i++)
                    {
                        row[i]=p.At(-5000-i*depth,i*across);
                        var actor=mixed && i%2!=0 ? Hull.Patrol : kind;
                        if(!RidgeConvoy.Fits(map,actor,row[i].X,row[i].Y) || !Clear(p,actor,row[i])) break;
                    }
                    if(i==count) return row;
                }
                return null;
            }
            (ShoreSite Home,ShoreSite Other,(int X,int Y)[] Queue) Pair()
            {
                var coast=map.Coast;
                var origin=Own(d,seat,Hull.Base);
                var starts=MainlandShores(coast,origin,dock:false);
                var targets=starts.AsEnumerable();
                if(kind==Hull.Scout)
                {
                    var lips=coast.Beaches(origin.X,origin.Y,dock:false);
                    targets=coast.Cuts.ToArray().Select(c=>c.Region)
                        .Concat(coast.Shores.ToArray().Select(s=>s.Region))
                        .Where(r=>r>=RidgeMap.Banks).Distinct()
                        .SelectMany(r=>lips.Where(p=>p.Region==r));
                }
                var landing=targets.Where(Receive).ToArray();
                long min=(long)map.Marine.Separation*map.Marine.Separation;
                var choices=from a in starts
                    let row=Queue(a)
                    where row!=null
                    from b in landing
                    where kind!=Hull.Scout || (a.Normal.X*b.Normal.X+a.Normal.Y*b.Normal.Y<0 &&
                        coast.Island(b.Landing.X,b.Landing.Y))
                    let dx=(long)a.LandingBerth.X-b.LandingBerth.X
                    let dy=(long)a.LandingBerth.Y-b.LandingBerth.Y
                    let length=dx*dx+dy*dy
                    where length>=min
                    orderby length
                    select (a,b,row);
                foreach(var (a,b,row) in choices)
                {
                    var from=a.LandingBerth;
                    var to=b.LandingBerth;
                    if(RidgeFleet.Route(map,from.X,from.Y,to.X,to.Y,seat)!=null) return (a,b,row!);
                }
                throw new InvalidOperationException($"Missing {kind} x{count} crossing on {chart.Code} seat {seat}, {landing.Length} receiving ramps");
            }
            var (home,other,line)=Pair();
            Require(home.Step>d.Scale.Wall(Hull.Heavy) && RidgeFleet.Separation==19002 &&
                RidgeGangway.Point(side,0,RidgeGangway.Length(side,0,d.Scale),d.Scale)==
                    (0,home.Marine.FerryDistance+home.Step),"The heavy ramp or marine clearance regressed");
            int ferry=d.StageEstuary(seat,Hull.Ferry,home.LandingBerth);
            int blocker=kind==Hull.Worker ? d.StageCrossingActor(seat,Hull.Patrol,
                other.Landing.X,other.Landing.Y) : 0;
            var people=new int[count];
            for(int i=0;i<count;i++)
            {
                var p=line[i];
                if(kind==Hull.Lead)
                {
                    people[i]=Own(d,seat,Hull.Lead).Id;
                    d.StageReach(people[i],p);
                }
                else people[i]=d.StageCrossingActor(seat,mixed && i%2!=0 ? Hull.Patrol : kind,
                    p.X,p.Y,kind==Hull.Worker);
            }
            int first=people[0];
            int speed=Actor(d,seat,first).Speed;
            var speeds=people.ToDictionary(id=>id,id=>Actor(d,seat,id).Speed);
            Resident Passenger(int id)=>d.View(seat).Residents.Single(r=>r.Id==id);
            foreach(int id in people) Order(d,seat,Maneuver.Shelter,id,ferry);
            Until(d,350,()=>d.View(seat).Residents.Any(r=>r.Id==first && r.Ramp>0),"First entrance");
            var packet=ShelterPacket(d,seat);
            Require(packet.Layout.Scale.PhysicalRevision==chart.Scale.PhysicalRevision &&
                packet.Units.All(c=>c.Scale.PhysicalRevision==chart.Scale.PhysicalRevision),"Seat changed the ferry dimensions");
            var boarding=packet.Residents.Single();
            Require(boarding.DeckSlot==1 && boarding.Ramp==RidgeGangway.Length(side,0,d.Scale) && !boarding.Leaving &&
                !d.Apply(1-seat,new Directive(Maneuver.Stop,first)) && ShelterPacket(d,1-seat).Residents.Length==0,
                "Ramp occupant or order authority leaked");
            if(kind==Hull.Worker)
            {
                Advance(d,20);
                int before=Passenger(first).Ramp;
                Order(d,seat,Maneuver.Stop,first);
                d.Step();
                Require(Passenger(first).Ramp>before && Passenger(first).Ramp-before<=speed/Duel.Rate+1,
                    "Canceled boarding jumped to shore");
                Order(d,seat,Maneuver.Shelter,first,ferry);
                d.Step();
                Require(!Passenger(first).Leaving && Passenger(first).Ramp<=before+1,"Failed to resume boarding");
            }
            Until(d,4800,()=>d.View(seat).Residents.Length==count &&
                d.View(seat).Residents.All(r=>r.Ramp==0),"Serialized loading");
            var loaded=ShelterPacket(d,seat);
            Require(loaded.Residents.Select(r=>r.DeckSlot).Distinct().Count()==count &&
                loaded.Residents.All(r=>r.Host==ferry && r.DeckSlot>=1 && r.DeckSlot<=8),
                "Overlapping deck stations");
            // Waiting passengers may legitimately arrive in a different
            // order. Use the actual ship manifest, not the fixture ids.
            int last=loaded.Residents.Single(r=>r.DeckSlot==count).Id;
            if(count>2)
            {
                var blocked=Duel.RestoreState(d.SaveState(),d.Scale);
                int rear=loaded.Residents.Single(r=>r.DeckSlot==1).Id;
                Order(blocked,seat,Maneuver.Evacuate,ferry,rear);
                Advance(blocked,90);
                Require(Actor(blocked,seat,ferry).BlockedExit &&
                    blocked.View(seat).Residents.All(r=>r.Ramp==0 && r.Leaving==(r.Id==rear)),
                    "Requested rear passenger displaced another rider");
            }
            Order(d,seat,Maneuver.Evacuate,ferry,last);
            Until(d,80,()=>Passenger(last).Ramp>0,"Partial departure");
            Advance(d,12);
            var checkpoint=d.SaveState();
            var branch=Duel.RestoreState(checkpoint,d.Scale);
            Require(checkpoint.SequenceEqual(branch.SaveState()),"Restored gangway state differs");
            for(int i=0;i<7;i++) { d.Step();branch.Step(); }
            Require(d.SaveState().SequenceEqual(branch.SaveState()),"Restored passenger diverged while crossing");
            int started=Passenger(last).Ramp;
            if(count==2)
            {
                var stopped=Duel.RestoreState(branch.SaveState(),d.Scale);
                Order(stopped,seat,Maneuver.Stop,ferry);
                Advance(stopped,60);
                Require(At(Actor(stopped,seat,ferry),home.LandingBerth) && stopped.View(seat).Evacuated==0 &&
                    stopped.View(seat).Residents.All(r=>r.Ramp==0 && !r.Leaving),"Stop kept unloading");
                Until(branch,650,()=>branch.View(seat).Evacuated==1,"Requested single release");
                Advance(branch,30);
                Require(branch.View(seat).Residents.Single().Id==first &&
                    branch.View(seat).Units.Any(u=>u.Id==last),"Single release moved the wrong crew");
            }
            Order(d,seat,Maneuver.Land,ferry,other.X,other.Y);
            d.Step();
            var reversing=Passenger(last);
            Require(!reversing.Leaving && reversing.Ramp<started && reversing.Ramp>0 &&
                started-reversing.Ramp<=speeds[last]/Duel.Rate+1 && At(Actor(d,seat,ferry),home.LandingBerth),
                "Redirected ferry sailed through an occupied ramp");
            Until(d,300,()=>Passenger(last).Ramp==0,"Backing away from interrupted release");
            var boat=Actor(d,seat,ferry);
            var path=RidgeFleet.Route(map,boat.X,boat.Y,other.LandingBerth.X,other.LandingBerth.Y,seat)!;
            int trip=(int)Math.Ceiling(RidgeStanding.RouteLength(boat.X,boat.Y,path)*Duel.Rate/boat.Speed);
            Until(d,trip+2*Duel.Rate,()=>At(Actor(d,seat,ferry),other.LandingBerth) &&
                Actor(d,seat,ferry).State==Work.Idle,"Redirected ferry arrival");
            if(kind==Hull.Worker)
            {
                Advance(d,RidgeGangway.OpenTicks+5);
                Require(Actor(d,seat,ferry).BlockedExit && Passenger(first).Ramp==0 &&
                    Passenger(first).Leaving && d.View(seat).Evacuated==0,
                    "Landing displaced an obstructing crew");
                March(d,seat,blocker,other.At(-7200,-5700));
                Until(d,250,()=>Passenger(first).Ramp>5000,"Worker crossing for march");
                int before=Passenger(first).Ramp;
                var target=other.At(-9200,1500);
                March(d,seat,first,target);
                d.Step();
                int after=Passenger(first).Ramp;
                Require(after>before && after-before<=speed/Duel.Rate+1,"Onward march jumped from ramp");
                Until(d,900,()=>d.View(seat).Units.Any(u=>u.Id==first && At(u,target)),"Onward march");
                Require(Actor(d,seat,first).Cargo==7,"Rider lost cargo");
            }
            else
            {
                int total=0;
                for(int ticks=0;ticks<5000 && total<count;ticks++)
                {
                    d.Step();
                    var view=d.View(seat);
                    Require(view.Residents.Count(r=>r.Ramp>0)<=1,"Multiple passengers on narrow ramp");
                    if(view.Evacuated==total) continue;
                    Require(view.Evacuated==total+1 && view.Units.Any(c=>people.Contains(c.Id) && At(c,other.Landing)),
                        "Wrong dry handoff or simultaneous release");
                    total++;
                }
                Require(total==count,$"Only {total}/{count} {kind} passengers cleared the beach");
            }
            var final=ShelterPacket(d,seat);
            Require(final.Residents.Length==0 && final.Evacuated==count && final.LostCrew==0 &&
                people.All(id=>final.Units.Count(u=>u.Id==id)==1),"Lost or duplicated transferred actor");
            Console.WriteLine($"PASS S7 {side} {(mixed ? "mixed" : kind.ToString())} x{count}, transfer restore, reverse and release");
        }
    }
}
