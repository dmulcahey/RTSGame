#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal void StageAuthorityVolley()
        {
            using var edit = new Scenario.Edit(this);
            units.RemoveAll(u=>u.Kind!=Hull.Base);
            foreach (var u in units)
            {
                u.Health=1;
                u.X=OriginX-172000+u.Seat*20500;
                u.Y=SouthY-28500;
            }
            RefreshBuildings();
            GridAllocate();
        }

        // Stage only the paid job's final deployment tick, a passenger already
        // aboard and damage due this volley. The ordinary phases own the result.
        internal int StageAuthorityLoss(int producer, bool lethal)
        {
            using var edit = new Scenario.Edit(this);
            var factory = Find(producer)!;
            factory.QueueTicks = 0;
            factory.DeployTicks = 1;
            var carrier = RidgeAdd(0,Hull.Procession,(OriginX-172000,SouthY-28500));
            var passenger = units.First(u => u.Seat==0 && u.Kind==Hull.Worker);
            units.Remove(passenger);
            var room = new Quarters(carrier);
            room.Guests.Add(new Guest(passenger) { Manual=true });
            quarters.Add(room);
            if (lethal)
            {
                factory.Pending = factory.Health;
                carrier.Pending = carrier.Health;
                // Keep both seats in play. Processing must omit the casualties
                // even though surviving factories still get their normal turn.
                RidgeAdd(0,Hull.Depot,(OriginX-90000,SouthY-20000));
            }
            RefreshBuildings();
            GridAllocate();
            return passenger.Id;
        }
    }

    public static partial class DuelChecks
    {
        private static void RejectAuthority(Action action, string reason)
        {
            try { action(); }
            catch (InvalidOperationException) { return; }
            throw new InvalidOperationException("Ridge authority accepted " + reason);
        }

        private static Duel AuthorityMatch(RidgeScaleSnapshot scale) =>
            new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,solo:true,survey:RidgeMap.Reference.WithScale(scale));

        private static void AuthorityVolley()
        {
            var game=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,solo:true);
            Scenario.Order(game,0,Ready);
            Scenario.Order(game,1,Ready);
            game.StageAuthorityVolley();
            var phases=new List<RidgePhase>();
            game.PhaseChanged+=phases.Add;
            game.Step();
            Require(game.Winner == RidgeOutcome.Draw && phases.SkipWhile(p=>p!=RidgePhase.Shelter).SequenceEqual(new[]{
                RidgePhase.Shelter,RidgePhase.Escort,RidgePhase.Observation,RidgePhase.Allocation,
                RidgePhase.Victory,RidgePhase.Idle}),"Terminal volley entered a later phase");
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
                Require(game.View(seat).Events.Count(e=>e.Lethal && e.Tick==1)==2,
                    "Both seats must observe the two lethal hits");
        }

        private static void AuthorityPhases(bool lethal)
        {
            var game = Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,solo:true);
            Scenario.Order(game,0,Ready);
            Scenario.Order(game,1,Ready);
            int producer = Own(game,0,Hull.Base).Id;
            Scenario.Order(game,0,new Directive(Maneuver.Train,producer,(int)Hull.Patrol));
            int passenger = game.StageAuthorityLoss(producer,lethal);
            var before = game.View(0);
            int paid = before.Stock;
            int Guards() => game.View(0).Units.Count(u=>u.Seat==0 && u.Kind==Hull.Patrol);
            int guards = Guards();
            var trace = new List<RidgePhase>();
            int work = -1, research = -1;
            game.PhaseChanged += phase =>
            {
                trace.Add(phase);
                if (phase == RidgePhase.Work) work = Guards();
                if (phase == RidgePhase.Research) research = Guards();
            };
            game.Step();
            var view = game.View(0);
            Require(trace.SequenceEqual(new[]
            {
                RidgePhase.Clock,RidgePhase.Grid,RidgePhase.Pursuit,RidgePhase.Travel,
                RidgePhase.Combat,RidgePhase.Features,RidgePhase.Engineering,RidgePhase.Casualties,
                RidgePhase.Shelter,RidgePhase.Escort,RidgePhase.Works,RidgePhase.Observation,
                RidgePhase.Allocation,RidgePhase.Victory,RidgePhase.Economy,RidgePhase.Work,
                RidgePhase.Research,RidgePhase.FinalObservation,RidgePhase.Standing,RidgePhase.Intents,
                RidgePhase.End,RidgePhase.Idle
            }),"Mutation order changed: "+string.Join(",",trace));
            Require(game.Winner==-1 && game.Tick==1 && view.Stock==paid && work==guards &&
                research==guards+(lethal?0:1) && Guards()==research,"Paid deployment phase or duplicate payment");
            Require(view.Units.Any(c=>c.Id==producer)!=lethal && view.LostCrew==(lethal?1:0) &&
                view.Units.Any(c=>c.Id==passenger)!=lethal && view.Residents.Length==0,
                "Passenger released after carrier loss or missing from live control");
            if (lethal)
                Require(view.PowerSupply==game.Config.DepotPower,"Lost factory contributed post-volley power");
        }

        private static void AuthorityFixture()
        {
            var a = RidgeScale.Default;
            var b = a.With(new RidgeScaleEdit("CU-Base",width:16010));
            var fixture = new RidgeFixture(a,AuthorityMatch);
            var first = fixture.Current;
            var before = first.View(0);
            var events = new List<string>();
            fixture.Replacing += candidate => events.Add("prepare/" + candidate.PhysicalRevision);
            fixture.Replaced += candidate => events.Add("publish/" + candidate.Scale.PhysicalRevision);
            fixture.Replace(b,0);
            var next = fixture.Current;
            Require(next.Scale == b && first.Scale == a && before.Layout.Scale == a,"Independent snapshots");
            for (int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                var v=next.View(seat);
                Require(v.Layout.Scale==b && v.Units.All(u=>u.Scale==b) &&
                    new RidgeSite(v.Units.First(c=>c.Kind==Hull.Base)).LocalHalfX==8005,
                    "Seat did not receive its resolved foundation");
            }
            Require(events.SequenceEqual(new[]{"prepare/"+b.PhysicalRevision,"publish/"+b.PhysicalRevision}),"Revision order");
            RejectAuthority(()=>fixture.Reset(0),"stale generation");
            RejectAuthority(()=>next.View(0).Layout.WithScale(a),"in-place occupancy swap");
            fixture.Reset(1);
            var game = fixture.Current;
            Require(game.Scale==a && !ReferenceEquals(game,first) && fixture.Generation==2 &&
                game.SaveState().SequenceEqual(first.SaveState()),"Cold reset");
            var wrong = new RidgeFixture(a,s=>s==a ? AuthorityMatch(a) :
                new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,solo:true,survey:RidgeMap.Reference.WithScale(s)));
            var original = wrong.Current;
            RejectAuthority(()=>wrong.Replace(b,0),"seat change");
            Require(wrong.Current==original && wrong.Generation==0,"Partial adoption after failed rebuild");
            var veto=new RidgeFixture(a,AuthorityMatch);
            veto.Replaced+=_=>throw new InvalidOperationException("Injected refresh failure");
            RejectAuthority(()=>veto.Replace(b,0),"failed refresh");
            Require(veto.Current.Scale==a && veto.Generation==0,"Failed publication was not rolled back");
            Require(game.Apply(0,Ready) && game.Apply(1,Ready),"Starting orders");
            game.Step();
            RejectAuthority(()=>fixture.Replace(b,2),"live replacement");
            Scenario.Order(game,0,new Directive(Maneuver.Pause,1));
            long operation = game.Operation, revision = game.Revision;
            int producer = Own(game,0,Hull.Base).Id;
            Scenario.Order(game,0,new Directive(Maneuver.Train,producer,(int)Hull.Worker));
            int paid = game.View(0).Stock;
            long reserved = game.Revision;
            Scenario.Order(game,0,new Directive(Maneuver.Grid,producer,RidgeGrid.Suspended));
            game.Step();
            var held = Actor(game,0,producer);
            Require(game.Tick==1 && game.Operation==operation+2 && reserved>revision &&
                game.Revision>reserved && held.Queued==1 && held.GridHeld!=0,"Same-tick payment and suspension");
            Scenario.Order(game,0,new Directive(Maneuver.Step));
            RejectAuthority(()=>fixture.Reset(2),"pending step");
            game.Step();
            Require(game.Tick==2 && Actor(game,0,producer).QueueTicks==held.QueueTicks &&
                game.View(0).Stock==paid,"Suspended job advanced or charged twice");
            Scenario.Order(game,0,new Directive(Maneuver.Grid,producer,RidgeGrid.Normal));
            Scenario.Order(game,0,new Directive(Maneuver.Step));
            game.Step();
            Require(Actor(game,0,producer).QueueTicks==held.QueueTicks-1,"Released job did not resume");
            var restored = Duel.RestoreState(game.SaveState());
            Require(restored.Scale==a && restored.Phase==RidgePhase.Idle && restored.Operation==0 &&
                restored.Revision==0 && restored.SaveState().SequenceEqual(game.SaveState()),"Restored derived data");
        }

        private static void AuthorityGeometry()
        {
            var a = RidgeScale.Default;
            var tie = a.With(new RidgeScaleEdit("CU-Heavy",width:1600));
            var b = tie.With(new RidgeScaleEdit("CU-Heavy",width:1700),
                new RidgeScaleEdit("FS-Tower",width:13200,depth:12600,height:10900),
                new RidgeScaleEdit("CU-Base",width:18000),
                new RidgeScaleEdit("CU-Dock",width:26400,depth:33000),
                new RidgeScaleEdit("CU-Ferry",width:8250,depth:18700),
                new RidgeScaleEdit("CU-Procession",width:12500),
                new RidgeScaleEdit("CU-Service",width:26200),
                new RidgeScaleEdit("FS-Travelling",width:27000));
            Require(tie.Sweep(Hull.Heavy)==1350 && a.Sweep(Hull.Heavy)==1350 &&
                b.Sweep(Hull.Heavy)==1400 && a.For(Side.FarShore,Hull.Heavy).Equals(b.For(Side.FarShore,Hull.Heavy)) &&
                a.For(Side.Custodians,Hull.Tower).Height==b.For(Side.Custodians,Hull.Tower).Height,
                "Shared sweep or independent height");
            var chart = RidgeMap.Generate(68231);
            RidgeMap Map(RidgeScaleSnapshot s) => chart.WithScale(s).WithSites(Array.Empty<RidgeSite>());
            var first = Map(a);
            var changed = Map(b);
            var reset = changed.Survey.WithScale(a).WithSites(Array.Empty<RidgeSite>());
            var fresh = Map(b.With(new RidgeScaleEdit("CU-Heavy",width:1700)));
            Require(ReferenceEquals(changed.Survey.Scale,b) && first.Code==changed.Code &&
                changed.WithPassages(0).Scale==b && changed.Survey.ForDeployment().Scale==b,
                "Map layer lost dimensions");
            // Reuse one legal anchor and one bearing on both surveys. A ferry
            // socket moves with the pier, leaving the original channel intact.
            ShoreSite Harbor()
            {
                var home=first.Pad(Candidate(0,0));
                foreach (var p in first.Coast.Beaches(0,home.X,home.Y,true))
                {
                    int heading=(p.Heading+73)%RidgeHeading.Turn;
                    if (first.Coast.TryDock(p.X,p.Y,out var site,heading:heading) &&
                        changed.Coast.TryDock(p.X,p.Y,out _,heading:heading)) return site;
                }
                throw new InvalidOperationException("No common bearing for the pier comparison");
            }
            var anchor = Harbor();
            // Exact queries share immutable survey geometry. A pointer projection
            // still checks the shoreline, even for a previously seen location.
            var sea=first.Coast!;
            for(int turn=0;turn<2;turn++)
            for(int h=0;h<=3600;h+=5)
            {
                bool exact=sea.TryDock(anchor.X,anchor.Y,out var dock,heading:h);
                bool preview=sea.TryDock(anchor.X,anchor.Y,out var projected,1,h);
                Require(exact==preview && (!exact || dock.Heading==h && dock.X==anchor.X &&
                    dock.Y==anchor.Y && dock.Berth==projected.Berth && dock.Scale==anchor.Scale),
                    "A dock bearing inherited a different heading or survey");
            }
            int xOff=anchor.X,yOff=anchor.Y;
            if(Math.Abs(anchor.DX)>Math.Abs(anchor.DY)) xOff+=Math.Sign(anchor.DX);
            else yOff+=Math.Sign(anchor.DY);
            Require(!sea.TryDock(xOff,yOff,out _,heading:anchor.Heading) &&
                sea.TryDock(xOff,yOff,out var snap,1,anchor.Heading) &&
                sea.TryDock(snap.X,snap.Y,out var exactSnap,heading:anchor.Heading) &&
                snap.Berth==exactSnap.Berth && !sea.TryDock(anchor.X,anchor.Y,out _,-1,anchor.Heading),
                "A dock bearing confused pointer reach and committed coordinates");
            Duel Rematch() => new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,survey:RidgeMap.Generate(68231).WithScale(b));
            var host=Rematch();
            var rematch=Rematch();
            Require(host.Scale==b && rematch.Scale==b &&
                !ReferenceEquals(host.View(0).Layout.Coast,rematch.View(0).Layout.Coast),"Rematch reused coastal cache");
            foreach (var map in new[]{first,changed,first,fresh,reset})
            {
                var scale=map.Scale;
                bool edited=scale.PhysicalRevision==b.PhysicalRevision;
                Require(map.Coast.Beaches(0,anchor.X,anchor.Y,true).Any(p=>p.Scale==scale && p.X==anchor.X && p.Y==anchor.Y),
                    "Shore sample lost its local dimensions");
                var site=RidgeSiting.Site(map,0,0,Hull.Dock,anchor.X,anchor.Y,anchor.Heading);
                Require(site.Scale==scale && RidgeSiting.TryShore(map,site,out var shore) &&
                    shore.Scale==scale && shore.Pier.DryLength==(edited?9900:9000) &&
                    shore.Pier.WetLength==(edited?23100:21000) && shore.Pier.DockHalf==(edited?13200:12000) &&
                    shore.Berth==anchor.At(edited?11550:10500) && shore.Service==anchor.At(edited?-11900:-11000) &&
                    shore.Exit==anchor.At(edited?34100:32000),"Stale dock dimensions or sockets");
                // Edited hull sweeps 10,250 mm. At 45 degrees 600 mm of
                // square sounding requires 849 mm plus 50 mm stop margin.
                // At the dry end a square 1,450/1,500 mm Heavy clearance
                // needs 2,051/2,122 mm at 45 degrees, plus 2 mm rounding.
                int length=RidgeGangway.Length(Side.Custodians,7,scale);
                Require(RidgeGangway.Point(Side.Custodians,7,0,scale)==(edited?(1210,6490):(1100,5900)) &&
                    map.Marine.FerryDistance==(edited?11149:RidgeCoast.FerryDistance) &&
                    RidgeGangway.Point(Side.Custodians,7,length,scale)==(0,map.Marine.FerryDistance+(edited?2124:2053)),
                    "Stale ferry station or landing");
                var tower=RidgeSiting.Site(map,21,1,Hull.Tower,OriginX-172000,SouthY-28500);
                var field=map.WithSites(new[]{tower});
                int x=tower.X+7550;
                Require(tower.Contains(tower.X+6200,tower.Y)==edited &&
                    RidgeConvoy.Fits(field,Hull.Heavy,x,tower.Y)!=edited &&
                    RidgeConvoy.Door(tower,Hull.Heavy,0)==tower.ToWorld(-(edited?8250:7600),0),
                    "Stale occupancy, movement wall or service edge");
                var hq=RidgeSiting.Site(map,3,0,Hull.Base,tower.X,tower.Y,900);
                var door=RidgeConvoy.Door(hq,Hull.Worker,0);
                Require(door==hq.ToWorld(edited?10300:9300,0) &&
                    RidgeActions.CivicExit(map.WithSites(new[]{hq}),Hull.Base,hq.X,hq.Y,
                        Hull.Worker,door.X,door.Y,heading:hq.Heading),"Rotated civic door and release disagree");
                var body=RidgeBody.From(Hull.Tower,0,0,0,0,0,Side.FarShore,scale);
                Require(body.Radius==(edited?6300:6000) && RidgeBody.Bound(Hull.Tower,scale)>body.Radius &&
                    body.To(RidgeBody.Point(11000,0)).Square==(edited?4700L*4700:5000L*5000),
                    "Broad bound used in place of a legal weapon surface");
                var sweep=RidgeConvoy.SweepBody(Hull.Procession,0,0,0,100,0,scale);
                Require(sweep.LocalHalfX==(edited?6252:5502) &&
                    CampusReport.Service(0,map).LocalHalfX==(edited?13100:13000) &&
                    CampusReport.Proposed(0,Side.FarShore,0,0,false,0,scale).LocalHalfX==(edited?13500:12976),
                    "Stale convoy or workyard dimensions");
            }
            Require(ReferenceEquals(first.Coast,chart.Coast) && !ReferenceEquals(first.Coast,changed.Coast) &&
                !ReferenceEquals(changed.Coast,fresh.Coast),"Coast leaked across physical contexts");
        }

        private static void AuthorityRules()
        {
            for (int i=0;i<RidgeConfig.Count;i++)
            {
                string key=RidgeConfig.Setting(i).Key;
                Require(RidgeConfig.IndexOf(key)==i && RidgeConfig.Setting(i).Initial==RidgeConfig.Standard[i],"Misbound "+key);
            }
            Require(RidgeConfig.IndexOf("unknown")==-1,"Unknown key alias");
            var a=RidgeScale.Default;
            var limited=a.WithProfile(RidgeCapacity.Resolve(mobile:101,sites:20));
            var d=AuthorityMatch(limited);
            Require(d.Config.Capacity==101 && d.Config.QueueLimit==101 && d.Config.BuildingLimit(Hull.Base)==20 &&
                AuthorityMatch(a).Config.Capacity==RidgeCapacity.InitialMobile,"Capacity crossed a fixture boundary");
            Scenario.Order(d,0,Ready);
            Scenario.Order(d,1,Ready);
            d.Step();
            Require(!d.Apply(0,new Directive(Maneuver.Tune,RidgeConfig.IndexOf("capacity"),102,d.ConfigRevision)),
                "Live edit exceeded the physical profile");
            var overlay=a.WithFits(new RidgeScaleFit("CU-Base/gun","Elevation","Muzzle",RidgeFitPolicy.Battery,1300,null,null));
            Require(overlay.PhysicalRevision==a.PhysicalRevision && overlay.PresentationRevision!=a.PresentationRevision,
                "Cosmetic edit contaminated physical identity");
            var left=AuthorityMatch(a);
            var right=AuthorityMatch(overlay);
            using var recording=left.Record(30,15,watch:true);
            right.OpenAudience();
            for(int i=0;i<120;i++)
            {
                left.WatchTick();
                right.WatchTick();
                if(i%15==0) Require(left.SaveState().SequenceEqual(right.SaveState()),"Cosmetic change affected decisions");
            }
            var branch=recording.Capture().Fork(left.Tick);
            Require(branch.Scale==a && branch.SaveState().SequenceEqual(right.SaveState()) &&
                d.Scale==limited && right.Scale==overlay && AuthorityMatch(a).Scale==a,"Branch or rematch leaked context");
        }

        internal static void RidgeAuthority()
        {
            AuthorityFixture();
            AuthorityGeometry();
            AuthorityRules();
            AuthorityPhases(false);
            AuthorityPhases(true);
            AuthorityVolley();
            Console.WriteLine("PASS Ridge phases, simultaneous losses, paused work, isolated scale, dock and rollback");
        }
    }
}
