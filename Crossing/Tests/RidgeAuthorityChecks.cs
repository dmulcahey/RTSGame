#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class RidgeMap
    {
        internal bool SurveyedAnchor(in RidgeSite site) => Survey.access.CanExpand(site);

        // Deliberately invalid detached survey. The fields and scale are
        // correct, but an independent reconstruction moved a yard by 1 mm.
        internal static RidgeMap ShiftedFixtureYard(RidgeScaleSnapshot scale)
        {
            var copy=new RidgeMap(Reference.plan,scale);
            copy.pads[copy.Homelands[0]].X++;
            copy.SurveyStamp=copy.StampSurvey();
            return copy;
        }
    }

    public sealed partial class Duel
    {
        // Only these in-process diagnostics compare two unfinished phases.
        // Do not publish a report on a player or network reader to inspect it.
        internal DuelView InspectPhaseView(int seat)
        {
            if (!IsParticipantSeat(seat) || Phase==RidgePhase.Interrupted)
                throw new InvalidOperationException("No readable diagnostic phase.");
            return BuildRidgeView(seat);
        }

        internal void StageAuthorityVolley()
        {
            using var edit = new Scenario.Edit(this);
            const int spacing=20500;
            var pad=DuelChecks.AuthorityGunPad(CurrentPassages,spacing);
            units.RemoveAll(u=>u.Kind!=Hull.Base);
            foreach (var u in units)
            {
                u.Health=1;
                u.X=u.TargetX=pad.X+u.Seat*spacing;
                u.Y=u.TargetY=pad.Y;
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
            var pads=DuelChecks.AuthorityPositions(CurrentPassages,RidgeConvoy.Bearing(factory.FaceX,factory.FaceY),lethal);
            var carrier=RidgeAdd(0,Hull.Procession,pads.Carrier);
            // Match RidgeProduce. Service doors use Heading, while mobile
            // collisions use the chassis bearing derived from its facing.
            carrier.FaceX=factory.FaceX; carrier.FaceY=factory.FaceY;
            carrier.Heading=TravelHeading(carrier);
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
                RidgeAdd(0,Hull.Depot,pads.Depot);
            }
            RefreshBuildings();
            GridAllocate();
            var door=RidgeConvoy.Door(SiteOf(carrier),passenger.Kind,0);
            if(!RidgeConvoy.Fits(CurrentPassages,carrier.Kind,carrier.MapX,carrier.MapY,carrier.Heading) ||
                !RidgeConvoy.Fits(CurrentPassages,carrier.Kind,carrier.MapX,carrier.MapY) ||
                !GroundDoorOpen(carrier,passenger,passenger.Kind,door,false))
                throw new InvalidOperationException($"Procession turn or exit {door} blocked at {pads.Carrier} " +
                    $"heading {carrier.Heading} on {layout.Code}");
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

        private static Duel AuthorityMatch(RidgeScaleSnapshot scale,RidgeMap? host=null)
        {
            var survey=RidgeMap.Reference.WithScale(scale);
            return new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,solo:true,
                survey:host==null ? survey : FixtureDeposits(host,survey));
        }

        // Stage the same short volley on two legal level bases. Choose by
        // support and line of fire before any combat decision or damage.
        internal static (int X,int Y) AuthorityGunPad(RidgeMap field,int spacing)
        {
            var size=field.Scale.Site(Hull.Base);
            var point=OpenStrip(field,size.HalfX+spacing/2,size.HalfY,across:true,accept:(u,v)=>
            {
                int x=u-spacing/2;
                return field.Fits(new RidgeSite(0,0,Hull.Base,x,v,scale:field.Scale)) &&
                    field.Fits(new RidgeSite(0,1,Hull.Base,x+spacing,v,scale:field.Scale)) &&
                    field.FireLine(x+size.HalfX,v,x+spacing-size.HalfX,v);
            });
            return (point.X-spacing/2,point.Y);
        }

        // Both pending-damage suites need the same traversable carrier
        // and clear release door before the volley, including lethal cases.
        internal static ((int X,int Y) Carrier,(int X,int Y) Depot) AuthorityPositions(RidgeMap field,int heading,bool lethal)
        {
            var pad=ScaleContactPad(field,(x,y)=>
            {
                var site=new RidgeSite(0,0,Hull.Procession,x,y,heading,field.Scale);
                var exit=RidgeConvoy.Door(site,Hull.Worker,0);
                int step=field.Scale.Gap(Hull.Worker,Hull.Heavy)+1;
                var away=site.ToWorld(site.LocalHalfX+field.Scale.Service(Hull.Worker)+step,0);
                return RidgeConvoy.Fits(field,Hull.Procession,x,y) &&
                    RidgeConvoy.Fits(field,Hull.Procession,x,y,heading) &&
                    RidgeConvoy.Clear(field,Hull.Worker,exit.X,exit.Y,away.X,away.Y);
            });
            if(!lethal) return (pad,default);
            var reserve=ScaleContactPad(field,(x,y)=>
                Math.Max(Math.Abs(pad.X-x),Math.Abs(pad.Y-y))>2*ScalePadRadius &&
                field.Fits(new RidgeSite(0,0,Hull.Depot,x,y,scale:field.Scale)));
            return (pad,reserve);
        }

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
            var restored=Duel.RestoreState(game.SaveState(),game.Scale);
            var before = game.View(0);
            int paid = before.Stock;
            int Guards() => game.InspectPhaseView(0).Units.Count(u=>u.Seat==0 && u.Kind==Hull.Patrol);
            int guards = Guards();
            var trace = new List<RidgePhase>();
            int work = -1, research = -1;
            game.PhaseChanged += phase =>
            {
                trace.Add(phase);
                if (phase is RidgePhase.Features or RidgePhase.Shelter)
                    Require(game.PhaseBytes().Length>0,"Missing casualty diagnostic");
                if (phase == RidgePhase.Work) work = Guards();
                if (phase == RidgePhase.Research) research = Guards();
            };
            game.Step();
            restored.Step();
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
                $"Passenger release lethal={lethal}, lost={view.LostCrew}, aboard={view.Residents.Length}");
            if (lethal)
                Require(view.PowerSupply==game.Config.DepotPower,"Lost factory contributed post-volley power");
            Require(game.SaveState().SequenceEqual(restored.SaveState()),
                $"Restored passenger or paid deployment diverged, lethal={lethal}");
        }

        internal static void AuthorityFaultCommit()
        {
            var baseline = new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,solo:false,survey:RidgeMap.Reference);
            Scenario.Order(baseline,0,Ready);
            Scenario.Order(baseline,1,Ready);
            baseline.Step();
            var opening = baseline.CaptureCheckpoint();
            int tick = baseline.Tick;
            int producer = Own(baseline,0,Hull.Base).Id;
            var train = new Directive(Maneuver.Train,producer,(int)Hull.Worker);
            int stock = baseline.View(0).Stock;
            int price = baseline.Config.Price(Hull.Worker);
            var seats = Enumerable.Range(0,baseline.SeatCount).ToArray();
            var priorSeats = seats.Select(seat=>SeatPacket(baseline.View(seat))).ToArray();

            using (var normal = baseline.Record(1,1))
            {
                Require(baseline.Apply(0,train,out var decision) &&
                    decision.Stage==RidgeOrderStage.Reserved && decision.Ticket>0 &&
                    Actor(baseline,0,producer).Queued==1 && baseline.View(0).Stock==stock-price,
                    "Legal Train did not reserve one paid ticket");
                baseline.Step();
                var played = normal.Capture();
                played.Verify();
                Require(baseline.Tick==tick+1 && played.InputCount==1 &&
                    played.Fork(tick+1).SaveState().SequenceEqual(baseline.SaveState()),
                    "Clean command and step did not replay exactly");
            }

            var exposed = new List<string>();
            foreach (bool command in new[]{false,true})
            {
                var game = opening.Restore();
                using var journal = game.Record(1,1);
                var publish = game.NetworkPublisher();
                var held = publish(game.Participants.All);
                var heldSeats = seats.Select(seat=>SeatPacket(held.View(seat))).ToArray();
                string cut = command ? "command after reservation" : "tick after clock";
                int interruptions = 0;

                void Interrupt()
                {
                    interruptions++;
                    CheckHeld("reservation or tick in progress: snapshot",()=>game.SaveState()==null);
                    CheckHeld("reservation or tick in progress: report",()=>game.View(0)==null);
                    CheckHeld("reservation or tick in progress: publication",()=>publish(game.Participants.All)==null);
                    CheckHeld("reservation or tick in progress: capture",()=>journal.Capture()==null);
                    CheckHeld("reservation or tick in progress: timeline",()=>journal.PublishTimeline()==null);
                    throw new InvalidDataException(cut);
                }
                void DuringTravel(RidgePhase phase)
                {
                    if (phase==RidgePhase.Travel && game.Tick==tick+1) Interrupt();
                }
                void AfterReservation(RidgeOrderResult decision)
                {
                    if (decision.Stage==RidgeOrderStage.Reserved && decision.Unit==producer &&
                        decision.Ticket>0 && decision.Alloy==price) Interrupt();
                }

                game.PhaseChanged += DuringTravel;
                game.OrderChanged += AfterReservation;
                try
                {
                    if (command) game.Apply(0,train);
                    else game.Step();
                }
                catch (InvalidDataException error) when (error.Message==cut) { }
                finally
                {
                    game.PhaseChanged -= DuringTravel;
                    game.OrderChanged -= AfterReservation;
                }
                Require(interruptions==1 && journal.InputCount==0,"Fault missed its unfinished owner cut: "+cut);

                void CheckHeld(string reader, Func<bool> refused)
                {
                    try
                    {
                        if (!refused()) exposed.Add(cut+": "+reader);
                    }
                    catch (InvalidOperationException) { }
                    catch (InvalidDataException) { }
                }

                CheckHeld("direct report",()=>game.View(0)==null);
                CheckHeld("published report",()=>publish(game.Participants.All)==null);
                CheckHeld("current capture",()=>journal.Capture()==null);
                CheckHeld("current timeline",()=>journal.PublishTimeline()==null);

                var recovered = journal.LastValid();
                recovered.Verify();
                var prior = recovered.Fork(tick);
                Require(recovered.EndTick==tick && recovered.InputCount==0 &&
                    seats.All(seat=>priorSeats[seat].SequenceEqual(SeatPacket(prior.View(seat))) &&
                        heldSeats[seat].SequenceEqual(SeatPacket(held.View(seat)))) &&
                    prior.View(0).Stock==stock && Actor(prior,0,producer).Queued==0,
                    "Fault changed the sealed or held cut: "+cut);

                CheckHeld("new save",()=>game.SaveState()==null);
                CheckHeld("new controller",()=>{ game.Think(0); return false; });
                CheckHeld("next step",()=>
                {
                    game.Step();
                    return false;
                });
                CheckHeld("next command",()=>!game.Apply(0,train));
                if (journal.InputCount!=0) exposed.Add(cut+": changed the journal");
            }
            Require(exposed.Count==0,"Interrupted authority exposed an unfinished cut: "+string.Join(", ",exposed));
            Console.WriteLine("PASS interrupted command and tick hold readers, mutation and capture at the verified prior cut");
        }

        private static void AuthorityFixture()
        {
            var a = RidgeScale.Default;
            var b = a.With(new RidgeScaleEdit("CU-Base",width:16010));
            var host=RidgeMap.Reference.WithPrivateDeposits();
            Duel Build(RidgeScaleSnapshot scale)=>AuthorityMatch(scale,host);
            var fixture = new RidgeFixture(a,Build);
            var first = fixture.Current;
            var before = first.View(0);
            var events = new List<string>();
            fixture.Replacing += candidate => events.Add("prepare/" + candidate.PhysicalRevision);
            fixture.Replaced += candidate => events.Add("publish/" + candidate.Scale.PhysicalRevision);
            fixture.Replace(b,0);
            var next = fixture.Current;
            Require(next.Scale == b && first.Scale == a && before.Layout.Scale == a,"Independent snapshots");
            var rebuilt=Duel.RestoreState(next.SaveState(),b);
            Require(!first.SameFixture(next) && next.SameFixture(rebuilt) &&
                next.SaveState().SequenceEqual(rebuilt.SaveState()),"Resized survey or checkpoint identity");
            var shifted=RidgeMap.ShiftedFixtureYard(b);
            var invalid=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,solo:true,survey:FixtureDeposits(host,shifted));
            Require(Enumerable.Range(0,RidgeMap.Fields).All(i=>shifted[i]==next.CheckpointSurvey[i]) &&
                shifted.SurveyStamp!=next.CheckpointSurvey.SurveyStamp && !next.SameFixture(invalid),
                "Shared survey fields masked a changed yard");
            var mismatch=new RidgeFixture(a,s=>s==a ? Build(a) : invalid);
            var prior=mismatch.Current;
            RejectAuthority(()=>mismatch.Replace(b,0),"same fields with changed geometry");
            Require(mismatch.Current==prior && mismatch.Generation==0,"Changed yard was published");
            var badCheckpoint=invalid.SaveState();
            RejectRecording(()=>Duel.RestoreState(badCheckpoint,b),"checkpoint with changed yard");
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
            var wrong = new RidgeFixture(a,s=>s==a ? Build(a) :
                new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,solo:true,survey:FixtureDeposits(host,RidgeMap.Reference.WithScale(s))));
            var original = wrong.Current;
            RejectAuthority(()=>wrong.Replace(b,0),"seat change");
            Require(wrong.Current==original && wrong.Generation==0,"Partial adoption after failed rebuild");
            var veto=new RidgeFixture(a,Build);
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
            foreach(var branch in new[]{game,restored})
            {
                Scenario.Order(branch,0,new Directive(Maneuver.Step));
                branch.Step();
                Require(branch.Tick==4 && Actor(branch,0,producer).QueueTicks==held.QueueTicks-2 &&
                    branch.View(0).Stock==paid,"Restored paid work did not advance exactly once");
            }
            Require(game.SaveState().SequenceEqual(restored.SaveState()),"Restored work diverged after a live step");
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
            Require(ReferenceEquals(changed.Survey.Scale,b) &&
                Enumerable.Range(0,RidgeMap.Fields).All(i=>first[i]==changed[i]) &&
                first.SurveyStamp!=changed.SurveyStamp && !first.SameSurvey(changed) &&
                first.SameSurvey(reset) && changed.SameSurvey(fresh) &&
                changed.WithPassages(default).Scale==b && changed.Survey.ForDeployment().Scale==b,
                "Map layer lost dimensions");
            // Reuse one legal anchor and one bearing on both surveys. A ferry
            // socket moves with the pier, leaving the original channel intact.
            ShoreSite Harbor()
            {
                var home=first.Pad(first.PairedHomes(0).First);
                for(int section=0;section<RidgeMap.Banks;section++)
                foreach (var p in first.Coast.Beaches(section,home.X,home.Y,true))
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
            // Isolate the resized footprint from generated terrain. Both
            // profiles must support either building on the same empty patch.
            static bool Foundations(RidgeMap land,int u,int v) =>
                land.Fits(RidgeSiting.Site(land,21,1,Hull.Tower,u,v)) &&
                land.Fits(RidgeSiting.Site(land,3,0,Hull.Base,u,v,900));
            var pad=ScaleContactPad(first,(u,v)=>Foundations(first,u,v) && Foundations(changed,u,v) &&
                changed.OpenTravel(Hull.Heavy,u-ScalePadRadius,v-ScalePadRadius,u+ScalePadRadius,v+ScalePadRadius));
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
                var tower=RidgeSiting.Site(map,21,1,Hull.Tower,pad.X,pad.Y);
                int x=tower.X+7550;
                Require(RidgeConvoy.Fits(map,Hull.Heavy,x,tower.Y),"Terrain blocked the empty tower control");
                var field=map.WithSites(new[]{tower});
                Require(tower.Contains(tower.X+6200,tower.Y)==edited,"Stale tower footprint");
                Require(RidgeConvoy.Blocks(tower,Hull.Heavy,x,tower.Y)==edited &&
                    RidgeConvoy.Fits(field,Hull.Heavy,x,tower.Y)!=edited,"Stale tower movement wall");
                Require(RidgeConvoy.Door(tower,Hull.Heavy,0)==tower.ToWorld(-(edited?8250:7600),0),
                    "Stale tower service edge");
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
                    CampusReport.ServiceForHome(0,map,map.Homelands.ToArray().First(p=>map.TryCampusForHome(p,3,out _))).LocalHalfX==(edited?13100:13000) &&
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
            var right=AuthorityMatch(overlay,left.CheckpointTerrain);
            // Separate the recorder's effect from the cosmetic edit. Both
            // comparisons run fresh controllers with the same Watch audience.
            var live=AuthorityMatch(a,left.CheckpointTerrain);
            using var recording=left.Record(30,15,watch:true);
            right.OpenAudience();
            live.OpenAudience();
            var original=left.CheckpointSurvey;
            var fitted=right.CheckpointSurvey;
            Require(original.SameSurvey(fitted),
                $"Cosmetic fit changed survey {original.SurveyStamp:X16} to {fitted.SurveyStamp:X16}");
            // The public grant to displace roots belongs only to a surveyed
            // footprint. A fit neither revokes it nor grants the next lot.
            var anchor=original.CampusForHome(original.Homelands.ToArray().First(p=>original.TryCampusForHome(p,0,out _)),0);
            RidgeSite Plate(RidgeScaleSnapshot scale,int offset=0) =>
                CampusReport.Proposed(1,Side.FarShore,anchor.X+offset,anchor.Y,true,scale:scale);
            var plate=Plate(a);
            var resized=a.With(new RidgeScaleEdit("CU-Base",width:16010));
            Require(plate.SameOccupancy(Plate(overlay)) && original.SurveyedAnchor(plate) &&
                fitted.SurveyedAnchor(Plate(overlay)) && !fitted.SurveyedAnchor(Plate(overlay,1)) &&
                !fitted.SurveyedAnchor(Plate(limited)) && !fitted.SurveyedAnchor(Plate(resized)),
                "Surveyed anchor lost a valid cosmetic fit or accepted a changed footprint, profile or physical scale");
            var cold=Duel.RestoreState(right.SaveState(),overlay);
            void Compare(Duel other,string label,byte[] l)
            {
                var r=other.SaveState();
                if(l.AsSpan().SequenceEqual(r)) return;
                int index=0;
                while(index<l.Length && index<r.Length && l[index]==r[index]) index++;
                throw new InvalidOperationException($"{label} affected decisions at ticks {live.Tick}/{other.Tick}, " +
                    $"first checkpoint difference {index}, sizes {l.Length}/{r.Length}");
            }
            void CompareDecisions()
            {
                var expected=live.SaveState();
                Compare(left,"Recording",expected);
                Compare(right,"Cosmetic fit",expected);
                Compare(cold,"Restored cosmetic fit",expected);
            }
            CompareDecisions();
            for(int i=0;i<120;i++)
            {
                left.WatchTick();
                right.WatchTick();
                live.WatchTick();
                cold.WatchTick();
                if(i==1 || i%15==0) CompareDecisions();
            }
            CompareDecisions();
            var branch=recording.Capture().Fork(left.Tick);
            Require(branch.Scale==a && branch.SaveState().SequenceEqual(right.SaveState()) &&
                d.Scale==limited && right.Scale==overlay && AuthorityMatch(a).Scale==a,"Branch or rematch leaked context");
        }

        // One independently read public survey may serve both seats. Every report
        // still needs its own wire, knowledge, scale and placement checks.
        private static void StandaloneSurveyPackets()
        {
            var survey=RidgeMap.Generate(0);
            Duel Start()=>Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,survey:survey);
            var d=Start();
            var west=d.View(0);
            var east=d.View(1);
            int eastNode=RidgeLayout.HomeNode(east.HomePad);
            var bytes=SeatPacket(west,out var first);
            var repeated=SeatPacket(west,out var warm);
            var ground=first.Layout.Survey;
            Require(!ReferenceEquals(survey,ground) && !ground.SourceSeed.HasValue &&
                ReferenceEquals(warm.Layout.Survey,ground) && !ReferenceEquals(first.Layout,warm.Layout) &&
                repeated.SequenceEqual(bytes) && first.Layout.SameDeposits(west.Layout) &&
                !first.Layout.TrySite(eastNode,out _) && !warm.Layout.TrySite(eastNode,out _),"Invalid cold/warm disclosure");
            var control=SeatPacket(west,out var independent,previous:null);
            Require(!ReferenceEquals(independent.Layout.Survey,ground) && control.SequenceEqual(bytes) &&
                independent.Layout.SameDeposits(warm.Layout) && independent.Remaining.SequenceEqual(warm.Remaining) &&
                independent.Units.Select(c=>c.Id).SequenceEqual(warm.Units.Select(c=>c.Id)),"Independent cold receiver changed");
            SeatPacket(east,out var opposite);
            Require(ReferenceEquals(opposite.Layout.Survey,ground) && opposite.Layout.TrySite(eastNode,out _) &&
                !opposite.Layout.TrySite(RidgeLayout.HomeNode(west.HomePad),out _) &&
                !first.Layout.TrySite(eastNode,out _),"Opposite authorizations collided");
            var other=Start();
            var peer=other.View(0);
            SeatPacket(peer,out var changed);
            Require(!other.TestPhysicalDeposits.SameDeposits(d.TestPhysicalDeposits) &&
                ReferenceEquals(changed.Layout.Survey,ground) && changed.Layout.SameDeposits(peer.Layout) &&
                !changed.Layout.HasPrivateDeposits && !first.Layout.TrySite(eastNode,out _),"A different draw reused private rows");
            SeatPacket(first,out var detached);
            Require(!ReferenceEquals(detached.Layout.Survey,ground),"A detached packet bypassed cold verification");
            Scenario.Audience(d);
            RejectRecording(()=>SeatPacket(d.AudienceView()),"observer as a player packet");
            void Refuse(RidgeMap stale,string reason) {
                try { SeatPacket(west,out _,preparedSurvey:stale); }
                catch(System.IO.InvalidDataException e) when(e.Message==reason) { return; }
                throw new InvalidOperationException("Accepted a stale public survey");
            }
            var shifted=RidgeMap.ShiftedFixtureYard(west.Layout.Scale);
            Require(Enumerable.Range(0,RidgeMap.Fields).All(i=>shifted[i]==survey[i]) &&
                shifted.SurveyStamp!=survey.SurveyStamp,"Missing independent geometry control");
            Refuse(shifted,"Changed public survey geometry.");
            Refuse(RidgeMap.Generate(68231),"Changed public survey.");
            Require(SeatPacket(west,out var again).SequenceEqual(bytes) &&
                ReferenceEquals(again.Layout.Survey,ground) && !again.Layout.TrySite(eastNode,out _),"Rejected read changed the valid receiver");
        }

        internal static void RidgeAuthority()
        {
            StandaloneSurveyPackets();
            AuthorityFixture();
            AuthorityGeometry();
            AuthorityRules();
            AuthorityPhases(false);
            AuthorityPhases(true);
            AuthorityVolley();
            Scenario.Isolated(AuthorityFaultCommit);
            Console.WriteLine("PASS Ridge phases, simultaneous losses, paused work, isolated scale, dock and rollback");
        }
    }
}
