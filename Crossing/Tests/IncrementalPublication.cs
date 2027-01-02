#nullable enable
using System;
using System.Linq;
using System.Threading.Tasks;

namespace Crossing
{
    public sealed partial class Duel
    {
        private sealed partial class CandidateGrid
        {
            internal long OriginRows;
            partial void CountOriginWalk(int count) => OriginRows+=count;
        }

        internal long DiagnosticOrigins => sightings?[0]?.Readers?.OriginRows??0;
        // Publication borrows live columns. Check both directions after a
        // packed move and reject spare capacity in the map and pose reader.
        internal void CheckPublicationColumns(DuelView full)
        {
            int count=units.Count;
            var hot=units.Hot;
            var inputs=new PresentationInputs(hot);
            var cut=new Contact.PoseVersion.Stream().Next();
            if(inputs.Row(count-1)!=units[count-1].Row)
                throw new InvalidOperationException("Last roster rank missed its packed row");
            int index=hot.Rank(count-1);
            var actor=units[index];
            var basis=full.ReportedContact(actor.Id)!;
            var last=inputs.Project(inputs.Row(index),basis,cut);
            if(actor.Row!=count-1 || inputs.Row(index)!=count-1 ||
                last.X!=actor.MapX || last.Y!=actor.MapY || last.FaceX!=actor.FaceX || last.FaceY!=actor.FaceY ||
                last.Health!=actor.Health || last.Maximum!=actor.Maximum || last.Heading!=actor.Heading ||
                last.FiringAt!=actor.FiringAt)
                throw new InvalidOperationException("Short or displaced publication column");
            try { inputs.Row(count); throw new Exception("Accepted an unused roster rank"); }
            catch(IndexOutOfRangeException) { }
            try { inputs.Project(count,basis,cut); throw new Exception("Read spare pose capacity"); }
            catch(IndexOutOfRangeException) { }
        }

        // Deliberately staged. Leave the displaced worker clean while
        // changing the rest, including the replacement under the same ID.
        internal void StagePackedChanges(int quiet)
        {
            using var edit=new Scenario.Edit(this);
            foreach(var actor in units)
                if(actor.Id!=quiet) actor.Heading=actor.Heading==0 ? 1 : 0;
        }

        // Independent of the published page directories. Use the live
        // roster and direct authorized reports before replacement or loss.
        internal ulong[] ExpectedAttachments(params DuelView[] reports)
        {
            var keys=new ulong[units.Count];
            for(int p=0;p<keys.Length;p++)
            {
                var actor=units[p];
                if(reports.Length==0 || reports.Any(view=>view.ReportedContact(actor.Id)!=null))
                    keys[p]=actor.Generation;
            }
            return keys;
        }

        internal void CheckPublicationRanges()
        {
            PrepareKnowledge();
            var scratch=dependencies.Knowledge!.Publication;
            int last=SeatCount-1, mask=1|(1<<last);
            using(var lease=scratch.Begin(this,1,1,mask))
            {
                lease.Lens(0)[0]=7;
                lease.Lens(last)[0]=8;
                lease.Masks[0].Private=ulong.MaxValue;
                if(lease.Lens(0)[0]!=7 || lease.Joined[0]!=7 || lease.Masks.Length!=1)
                    throw new InvalidOperationException("Publication ranges overlap");
                try
                {
                    scratch.Begin(this,1,2,mask);
                    throw new Exception("Second writer stole publication scratch");
                }
                catch(InvalidOperationException e) when(e.Message=="Publication scratch is in use.") { }
            }
            using var next=scratch.Begin(this,1,1,1<<last);
            next.Lens(last)[0]=9;
            if(next.Masks[0].Private!=0 || next.Joined[0]!=9)
                throw new InvalidOperationException("Stale changes survived a new seat mask");
            try { next.Lens(0); throw new Exception("Undemanded seat had a scratch lane"); }
            catch(InvalidOperationException e) when(e.Message=="Unrequested sight range.") { }
        }

        internal int PublicationSites => units.Sites.Count;
        internal int OwnerMaskBytes => units.Hot.OwnerMaskBytes;
        internal int OwnerSites(int seat) => units.Sites.Count(actor=>actor.Seat==seat);

        // Staged history transition. Use the real crew roster and service
        // thresholds, then mutate the same record without replacing its owner.
        internal void StagePublishedService(int id)
        {
            using var edit=new Scenario.Edit(this);
            var actor=Find(id)!;
            int credits=CrewThreshold(actor.Kind);
            for(int i=0;i<credits;i++) CrewCredit(actor);
        }

        // Staged visibility control. Make the weapon sight-limited so
        // changing the fitting must change the owner's reported reach.
        internal void StageScoutReach(int id,bool fit)
        {
            using var edit=new Scenario.Edit(this);
            var scout=Find(id)!;
            if(fit) CompleteStudy(scout.Seat,RidgeAdvance.Optics);
            else
            {
                // A fitting can only follow a completed doctrine.
                CompleteStudy(scout.Seat,1);
                scout.Range=RidgeAdvance.Observe(Config,Tick,sides[scout.Seat],scout.Kind,
                    RidgeAdvance.Optics,false).Radius;
            }
        }

        internal (int X,int Y) StagePublicationScoutLane(int id,int jammer)
        {
            var scout=Find(id)!;
            var emitter=Find(jammer)!;
            var known=TravelFor(scout.Seat);
            var ground=CurrentPassages;
            int step=2*Scale.Wall(scout.Kind);
            int reach=Math.Min(Config.JamRadius,FieldSight(scout));
            var bearings=new[]{(1,0),(0,1),(-1,0),(0,-1),(1,1),(-1,1),(-1,-1),(1,-1)};
            // Transfer fixtures crowd one point. Give the listener a real
            // lane within reciprocal sight of the same counter-signal.
            for(int distance=step;distance<=reach;distance+=step)
            foreach(var (dx,dy) in bearings)
            {
                int x=emitter.MapX+dx*distance,y=emitter.MapY+dy*distance;
                if(!RidgeSees(emitter,x,y,reach) || !ground.FireLine(x,y,emitter.MapX,emitter.MapY) ||
                    !RidgeOpen(scout,x,y)) continue;
                foreach(var (vx,vy) in bearings)
                {
                    int tx=x+vx*step,ty=y+vy*step;
                    if(!RidgeConvoy.Clear(known,scout.Kind,x,y,tx,ty) ||
                        !RidgeConvoy.Clear(ground,scout.Kind,x,y,tx,ty) ||
                        units.Any(u=>u.Id!=id && u.Health>0 && u.Speed>0 &&
                            RidgeFleet.Obstructs(u.X,u.Y,x,y,tx,ty,Gap(scout,u)))) continue;
                    StageReach(id,(x,y));
                    return (tx,ty);
                }
            }
            throw new InvalidOperationException("No clear scout lane in range of its staged counter-signal.");
        }

        internal void StageLink(int lab,bool complete)
        {
            using var edit=new Scenario.Edit(this);
            var depot=Find(lab)!;
            int seat=depot.Seat,project=RidgeAdvance.Network;
            study[seat].Branch=1;
            if(complete)
            {
                CompleteStudy(seat,project);
                depot.Lab=default;
            }
            else
            {
                int duration=Config.ProjectTicks(project);
                depot.Lab=new RidgeStudy { Id=project, Left=duration, Total=duration,
                    Paid=Config.ProjectAlloy(project), PaidRare=Config.ProjectRare(project) };
            }
            RefreshStudy(seat);
            InvalidateDerived();
        }

        internal void StageLinkLoss(int id)
        {
            using var edit=new Scenario.Edit(this);
            var depot=Find(id)!;
            depot.ConstructionTicks=Config.Duration(depot.Kind);
            depot.BuildTicks=1;
        }

        internal (int First,int Count,int Team) StageSignalField(int listener,int jammer)
        {
            using var edit=new Scenario.Edit(this);
            var eye=Find(listener)!;
            var front=Find(jammer)!;
            int x=eye.MapX,y=eye.MapY;
            int reach=Config.JamRadius+1;
            int distant=y+reach<=layout.Bottom ? y+reach : y-reach;
            front.Y=distant;
            int owner=front.Seat;
            var others=new Unit[CandidateGrid.MinRoster];
            for(int i=0;i<others.Length;i++)
                others[i]=RidgeAdd(owner,Hull.Scout,(x,i==others.Length-1 ? y : distant));
            var team=units.ForSeat(owner);
            foreach(var source in others) source.SetJamming(units,true);
            return (others[^1].Id,others.Length+1,team.Actors.Count);
        }

        internal int StageEvacuationNotice(int seat,int left)
        {
            using var edit=new Scenario.Edit(this);
            var host=units.ForSeat(seat).Actors.First(u=>u.Kind==Hull.Base);
            var room=new Quarters(host) { Hold=true };
            room.Departed(Tick-RidgeShelter.EvacuationTicks+left);
            quarters.Add(room);
            return host.Id;
        }

        internal void StageColdDetail(int id,int amount)
        {
            using var edit=new Scenario.Edit(this);
            Find(id)!.FieldCharge=amount;
        }

        // Deliberately exercise a full codec queue at a fixed simulation
        // tick. The recorded controls below cover ordinary accepted orders.
        internal void StageOrderWindow(int id,Action<Directive[],Func<Directive>> inspect)
        {
            using var edit=new Scenario.Edit(this);
            var actor=Find(id)!;
            var queue=new Unit.PendingOrders(actor);
            var expected=Enumerable.Range(0,DirectiveCodec.QueueLimit).Select(i=>
                new Directive(Maneuver.March,id,actor.MapX,actor.MapY,i,OrderFlags.Append)).ToArray();
            foreach(var leg in expected) queue.Enqueue(leg);
            actor.Orders=queue;
            inspect(expected,queue.Dequeue);
            ulong version=units.Hot.ReportVersion;
            try { queue.Dequeue(); throw new Exception("Consumed an exhausted order queue"); }
            catch(InvalidOperationException) { }
            if(queue.Version!=null || units.Hot.ReportVersion!=version)
                throw new InvalidOperationException("An empty dequeue kept a pin or dirtied the actor");
            actor.Orders=null;
            version=units.Hot.ReportVersion;
            queue.Enqueue(expected[0]);
            queue.Clear();
            if(units.Hot.ReportVersion!=version) throw new InvalidOperationException("A detached queue wrote its former owner");
        }

        internal void ReplaceHeldOrders(int id,Func<WorldGeneration> publish)
        {
            using var edit=new Scenario.Edit(this);
            var actor=Find(id)!;
            var queue=actor.Orders=new Unit.PendingOrders(actor);
            Directive Leg(int heading) =>
                new Directive(Maneuver.March,id,actor.MapX,actor.MapY,heading,OrderFlags.Append);
            queue.Enqueue(Leg(0));
            var held=publish();
            var first=held.View(actor.Seat);
            queue.Dequeue();
            queue.Enqueue(Leg(1));
            var next=publish();
            if(next.View(actor.Seat).ReportedContact(id)!.Orders.Single().Heading!=1 ||
                first.ReportedContact(id)!.Orders.Single().Heading!=0)
                throw new InvalidOperationException("A retained queue bypassed publication or changed history");

            // Deliberately mutate only the flags of the tail in a retained
            // two-leg queue. No property assignment accompanies this edit.
            queue.Enqueue(Leg(0));
            var pair=publish().View(actor.Seat).ReportedContact(id)!;
            queue.Clear();
            queue.Enqueue(Leg(1));
            queue.Enqueue(new Directive(Maneuver.March,id,actor.MapX,actor.MapY,
                flags:OrderFlags.Append|OrderFlags.Cautious));
            var changed=publish().View(actor.Seat).ReportedContact(id)!;
            if(!pair.OrderInputs.Pending || !changed.OrderInputs.Pending ||
                !changed.SharesOwnerValues(pair) || changed.SharesPrivate(pair) ||
                changed.Orders[1].Flags!=(OrderFlags.Append|OrderFlags.Cautious) ||
                pair.Orders[1].Flags!=OrderFlags.Append || changed.Orders[0].Heading!=1)
                throw new InvalidOperationException("A same-length queue hid a flag edit or changed its predecessor");
        }

        // Put a whole page after a visible row so a single retirement
        // shifts both page-local indices and the following page boundary.
        internal int StageShiftedRows(int owner,int front)
        {
            using var edit=new Scenario.Edit(this);
            var first=Find(front)!;
            int tail=0;
            for(int i=0;i<PublicationWidth;i++)
                tail=RidgeAdd(owner,Hull.Worker,(first.MapX,first.MapY)).Id;
            return tail;
        }

        // Deliberately invalid. The route is absent from a private row,
        // but the existing boarding check must also run on pose refresh.
        internal void CheckIdleProcessionRoute()
        {
            int id=CapacityFixture(0,Hull.Procession,1).Single();
            var actor=Find(id)!;
            var publish=LivePublisher();
            var parked=publish(0).View(0).ReportedContact(id)!;
            StageRevertedPosition(id);
            var valid=publish(0);
            if(parked.State!=Work.Idle || valid.Workload.OwnerReuses!=1 ||
                valid.View(0).ReportedContact(id)!=parked)
                throw new Exception("Parked Procession missed presentation reuse");
            using var edit=new Scenario.Edit(this);
            actor.SetPreparedPath(new[]{(actor.MapX,actor.MapY)});
            StageRevertedPosition(id);
            try { publish(0); }
            catch(InvalidOperationException e) when(e.Message=="Idle Procession still has a route at publication.") { return; }
            finally { actor.SetPath(null); }
            throw new Exception("Private reuse skipped idle boarding validation");
        }

        // Deliberate motion without a tick, including adjacent changed
        // and redacted ranks in the same leased page.
        internal void StagePublicationFacing(params int[] ids)
        {
            using var edit=new Scenario.Edit(this);
            foreach(int id in ids)
            {
                var actor=Find(id)!;
                actor.FaceX=actor.FaceX==0 ? 1 : -actor.FaceX;
            }
        }

        internal void StageFiringTarget(int id,int target)
        {
            using var edit=new Scenario.Edit(this);
            Find(id)!.FiringAt=target;
        }

        internal void StageRevertedPosition(int id)
        {
            using var edit=new Scenario.Edit(this);
            var actor=Find(id)!;
            double x=actor.X;
            actor.X=x+1;
            actor.X=x;
        }

        internal void StageDensePresentation()
        {
            using var edit=new Scenario.Edit(this);
            foreach(var actor in units)
                actor.Health=actor.Health>1 ? actor.Health-1 : actor.Maximum;
        }

        internal void StageProjection(int id,bool pose,int heading)
        {
            using var edit=new Scenario.Edit(this);
            var actor=Find(id)!;
            if(pose) actor.Heading=heading;
            else
            {
                var orders=actor.Orders ??= new Unit.PendingOrders(actor);
                orders.Clear();
                orders.Enqueue(new Directive(Maneuver.March,id,actor.MapX,actor.MapY,heading,OrderFlags.Append));
            }
        }
    }

    public static partial class DuelChecks
    {
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static ReportPages<Contact> LeaveSharedReader(Contact visible)
        {
            var previous=new ReportPages<Contact>(2,null);
            previous.Write(0,Duel.PublicationWidth)[0]=new Contact { Id=47, Seat=1 };
            previous.Write(1,Duel.PublicationWidth)[0]=visible;
            var reader=new ReportPages<Contact>(2,previous);
            reader.Share(1,previous);
            return reader;
        }

        // Deliberately stage alternating holes, revocations and dense
        // replacements. A page editor is single-use and must never write
        // an already committed prefix, even after an invalid request.
        private static void OrderedPageWrites()
        {
            const int width=Duel.PublicationWidth;
            var first=new ReportPages<Contact>(1,null);
            var old=first.Write(0,width);
            for(int i=0;i<width;i++) old[i]=new Contact { Id=i+1 };
            var next=new ReportPages<Contact>(1,first);
            var patch=new ReportPages<Contact>.Patch(next,first,0,width);
            for(int k=1;k<width;k+=2) patch.Put(k,null!);
            bool rejected=false;
            try { patch.Put(width-1,old[0]); }
            catch(InvalidOperationException) { rejected=true; }
            Require(rejected && patch.Finish()==width,"A repeated page rank was accepted");
            rejected=false;
            try { patch.Finish(); }
            catch(InvalidOperationException) { rejected=true; }
            Require(rejected,"A completed page editor was reused");
            var dense=new ReportPages<Contact>(1,next);
            var replace=new ReportPages<Contact>.Patch(dense,next,0,width);
            for(int i=0;i<width;i++) replace.Put(i,old[width-i-1]);
            Require(replace.Finish()==width,"A dense replacement also copied the old page");
            first.Retire();
            for(int i=0;i<width;i++)
                Require(dense.At(0,i).Id==width-i && (i%2==0 ? next.At(0,i).Id==i+1 : next.At(0,i)==null),
                    "An edited page lost a gap, revealed a dropped row or changed a successor");
            next.Retire();
            dense.Retire();
        }

        private static void PublicationLeases()
        {
            const int width=Duel.PublicationWidth;
            var hidden=new Contact { Id=41, Seat=1 };
            var visible=new Contact { Id=17, Seat=0 };
            var survivor=LeaveSharedReader(visible);
            System.GC.Collect();
            System.GC.WaitForPendingFinalizers();
            Require(survivor.Idle==1 && survivor.At(1,0)==visible,
                "Finalizer released a shared page or retained an unreferenced page");
            var cleared=survivor.Write(0,width);
            Require(survivor.Reused==1 && cleared.All(c=>c==null) && survivor.At(1,0)==visible,
                "Last-reader recycling leaked private data or overwrote the held reader");
            survivor.Retire();
            var first=new ReportPages<Contact>(2,null);
            first.Write(0,width)[0]=hidden;
            first.Write(1,width)[width-1]=visible;
            var retained=new ReportPages<Contact>(2,first);
            retained.Share(0,first);
            retained.Share(1,first);
            first.Retire();
            first.Retire();
            Require(retained.Idle==0 && retained.Shared==2,"Live reader released or duplicated a page");
            var current=new ReportPages<Contact>(2,retained);
            current.Share(1,retained);
            var edited=new ReportPages<Contact>.Patch(current,retained,0,width);
            edited.Put(0,visible);
            Require(edited.Finish()==width,"A page replacement copied its predecessor twice");
            Require(retained.At(0,0)==hidden && current.At(0,0)==visible &&
                current.At(1,width-1)==visible,"Page edit crossed a generation");
            retained.Retire();
            var next=new ReportPages<Contact>(2,current);
            var reset=next.Write(0,width);
            Require(next.Reused==1 && reset.All(c=>c==null) && next.Idle==0,"Returned page exposed stale contacts");
            next.Share(1,current);
            current.Retire();
            bool refused=false;
            try { _=current.At(1,width-1); }
            catch(InvalidOperationException) { refused=true; }
            Require(refused && next.At(1,width-1)==visible,"Old lease read a later generation");
            for(int i=0;i<width;i++)
            {
                var successor=new ReportPages<Contact>(2,next);
                successor.Share(1,next);
                var changed=successor.Write(0,width);
                Require(successor.Created==0 && successor.Reused==1 && changed.All(c=>c==null),
                    "Warm publication grew or retained private data");
                changed[0]=hidden;
                next.Retire();
                next=successor;
            }
            var tail=new ReportPages<Contact>(1,next);
            tail.Write(0,width-1);
            bool repeated=false;
            try { tail.Share(0,next); }
            catch(InvalidOperationException) { repeated=true; }
            Require(repeated && tail[0].Length==width-1 && tail.Reused==0,
                "Partial page extended or acquired a second owner");
            tail.Retire();
            next.Retire();
            Require(next.Idle<=next.Length,"Idle publication storage grew beyond one generation");
        }

        // The codec defines the logical representation. Deliberately flip
        // one bit of each byte, including reserved or invalid values. The
        // publication comparison must reject each without executing it.
        private static void DirectiveIdentity()
        {
            using var stream=new System.IO.MemoryStream();
            using var writer=new System.IO.BinaryWriter(stream);
            var order=new Directive(Maneuver.March,1,flags:OrderFlags.Append);
            DirectiveCodec.Write(writer,order);
            var bytes=stream.ToArray();
            using var input=new System.IO.MemoryStream(bytes);
            using var reader=new System.IO.BinaryReader(input);
            Require(order.Same(DirectiveCodec.Read(reader)),"Identical directive did not survive the codec");
            for(int i=0;i<bytes.Length;i++)
            {
                input.Position=0;
                bytes[i]^=1;
                Require(!order.Same(DirectiveCodec.Read(reader)),$"Publication ignored directive byte {i}");
                bytes[i]^=1;
            }
        }

        internal static void WorldPublication()
        {
            using var timing=Scenario.MeasureTiming("WORLD_PUBLICATION");
            DirectiveIdentity();
            OrderedPageWrites();
            PublicationLeases();
            RecordedPoseChanges();
            RecordedScoutPublication();
            ScoutDependencies();
            FullPageReaders();
            RecordedOwnerDetails();
            RecordedInspections();
            RetiredOwnerDetails();
            RemappedNetworkOrders();
            var staged=MatchFixtures.Create(RidgeCapacity.PairedSeats);
            Scenario.Audience(staged);
            CommitRoster(staged);
            staged.CheckIdleProcessionRoute();
            foreach(int seats in new[]{RidgeCapacity.PairedSeats,RidgeCapacity.Participants})
            {
                var game=MatchFixtures.Create(seats,teamSize:seats/2,sight:true);
                Scenario.Audience(game);
                CommitRoster(game);
                int id=game.StageObservedTransfer(1);
                var stream=game.LivePublisher();
                var first=stream(1);
                Require(first.Materialized==0 && first.Number==1 && first.SeatCount==seats,
                    "Publishing or reading metadata constructed a report");
                var expected=Enumerable.Range(0,seats).Select(seat=>SeatPacket(game.WatchReport(seat))).ToArray();
                var expectedFull=RidgeWatchWorkload.ObservationHash(game.WatchReport(RidgeWatch.All));
                bool denied=false;
                try { first.View(seats); }
                catch(ArgumentOutOfRangeException) { denied=true; }
                Require(denied && first.Materialized==0,"Unknown seat opened a report");
                var initial=first.View(1);
                Parallel.For(0,seats,_=>Require(first.View(1)==initial,"Repeated demand built inconsistent reports"));
                Require(first.Materialized==1 && first.Workload.Lenses==1 && first.Workload.Surveys==1 &&
                    first.Workload.Deferred==0 && first.Workload.SwitchTests==0 &&
                    initial.ReportedContact(id)!.HasOwnerFacts,
                    "A private read constructed another lens");
                game.StageObservedTransfer(0,id);
                var next=stream(1);
                var state=game.SaveState();
                var current=next.View(1);
                Require(next.Number==2 && next.Materialized==1 && first.Materialized==1 &&
                    current.ReportedContact(id)?.HasOwnerFacts!=true &&
                    SeatPacket(current).SequenceEqual(SeatPacket(game.WatchReport(1))),
                    "Transferred ownership leaked, or eagerly rebuilt a perspective");
                // First demand for these historical seats occurs only after
                // the mutable game has transferred ownership and republished.
                Parallel.For(0,seats,i=>
                    Require(SeatPacket(first.View(i)).SequenceEqual(expected[i]),
                        "An inactive perspective used the current authority"));
                Require(first.Materialized==seats && next.Materialized==1 &&
                    expectedFull==RidgeWatchWorkload.ObservationHash(first.View(RidgeWatch.All)) &&
                    first.View(RidgeWatch.All).Selection.BorrowedPages>0 &&
                    first.Materialized==seats+1 && next.Materialized==1 &&
                    first.Workload.Deferred==seats && first.Workload.SwitchTests>0 &&
                    first.Workload.SwitchRows>0 && next.Workload.Deferred==0 &&
                    state.SequenceEqual(game.SaveState()),"Reader changed the world, history or another lens");
                Console.WriteLine($"switch seats={seats} deferred={first.Workload.Deferred} "+
                    $"visits={first.Workload.SwitchRows} tests={first.Workload.SwitchTests} pages={first.Workload.Pages} "+
                    $"pageBytes={first.Workload.PageBytes} cueBytes={first.Workload.CueBytes}");
                var full=stream(RidgeWatch.All);
                var spectator=full.View(RidgeWatch.All);
                SameFullRows(spectator,game.WatchReport(RidgeWatch.All));
                Require(full.Workload.Lenses==1 && full.Workload.Surveys==1 &&
                    full.Workload.Reports==1 && full.Workload.Deferred==0 &&
                    full.Workload.DisclosureVisits==0 && full.Workload.ObserverCandidates==0 &&
                    full.Workload.GridSites==game.PublicationSites,
                    "Omniscient display prepared private ground or looked up hidden rows");
                var remote=game.NetworkPublisher()(1<<1).View(1);
                Require(remote.Events.Length==0 && remote.EventSerial==current.EventSerial &&
                    !remote.IsAllSeatsObserver && remote.Seat==1,"Invalid network authorization boundary");
            }
            foreach(int seats in new[]{RidgeCapacity.PairedSeats,RidgeCapacity.Participants})
            {
                ShiftedPublication(seats);
                PublicationCosts(seats);
                NetworkCuts(seats);
            }
            PublicationLink();
            var shelter=MatchFixtures.Create(RidgeCapacity.PairedSeats);
            CommitRoster(shelter);
            const int gap=2;
            int post=shelter.StageEvacuationNotice(0,gap);
            var publish=shelter.NetworkPublisher();
            var alarm=publish(1).View(0);
            for(int i=0;i<gap;i++) shelter.Step();
            var expiry=publish(1);
            var expired=expiry.View(0);
            Require(alarm.ReportedContact(post)!.Evacuating && !expired.ReportedContact(post)!.Evacuating &&
                expired.Tick==alarm.Tick+gap && !expiry.Workload.WorldDense &&
                SeatPacket(expired).SequenceEqual(SeatPacket(shelter.View(0))),
                "An unpublished tick lost the evacuation deadline or changed the held alarm");
            Scenario.ObserveOutcome("evacuation-notice/2",new { Actor = post, StartTick = alarm.Tick,
                EndTick = expired.Tick, shelter.SeatCount });
            timing.Report(true);
            Console.WriteLine("PASS frozen worlds, one requested report, concurrent delayed lenses, transfer, authorized demand");
        }

        // Deliberately stage two pages and a dangling shot. Restoring the
        // raw first block after a neighbouring edit would disclose this ID.
        // A desk retires its own directory while old reports remain usable.
        private static void FullPageReaders()
        {
            var game=MatchFixtures.Create(RidgeCapacity.PairedSeats);
            Scenario.Audience(game);
            CommitRoster(game);
            int front=game.StageObservedTransfer(1);
            int tail=game.StageShiftedRows(1,front);
            var publish=game.LivePublisher();
            DuelView Read(Duel.WorldGeneration world)
            {
                var expected=game.WatchReport(RidgeWatch.All);
                var actual=world.View(RidgeWatch.All);
                SameFullRows(actual,expected);
                Require(actual==world.View(RidgeWatch.All) && actual.WatchCounts==expected.WatchCounts &&
                    actual.Tick==expected.Tick && actual.Events.SequenceEqual(expected.Events) &&
                    RidgeWatchWorkload.ObservationHash(actual)==RidgeWatchWorkload.ObservationHash(expected),
                    "Full page delivery differed from the direct view");
                return actual;
            }
            var cold=publish(RidgeWatch.All);
            var first=Read(cold);
            CheckFullMasks(first);
            string digest=RidgeWatchWorkload.ObservationHash(first);
            int shooter=first.Contacts[0].Id;
            var neighbour=first.Contacts[1];
            Require(first.Selection.BorrowedPages==cold.Workload.ActorPages &&
                first.Selection.BorrowedPages>1 && first.Selection.CopiedBytes==0 && cold.Workload.ScratchBytes==0,
                "Cold Full delivery copied a sealed block");
            bool rejected=false;
            try { neighbour.Heading++; }
            catch(InvalidOperationException) { rejected=true; }
            Require(rejected,"A Full reader could write to a world block");

            game.StageFiringTarget(shooter,int.MaxValue);
            var stale=publish(RidgeWatch.All);
            var filtered=Read(stale);
            cold.RetireDesk();
            var hidden=filtered.Contacts[0];
            long bytes=(long)Duel.PublicationWidth*IntPtr.Size;
            Require(hidden.FiringAt==-1 && filtered.Selection.CopiedBytes==bytes &&
                filtered.Selection.RebuiltPages==1 && stale.Workload.ScratchBytes==0,
                "A dangling shot escaped or copied unrelated blocks");
            var quiet=publish(RidgeWatch.All);
            var steady=Read(quiet);
            stale.RetireDesk();
            Require(steady.Contacts[0]==hidden && steady.Selection.ChangesFrom(filtered.Selection).Affected==0 &&
                steady.Selection.CopiedBytes==0,"An unchanged Full cut lost its redaction");
            void Turn(Contact c) => game.StageProjection(c.Id,true,c.Heading==0 ? 1 : 0);
            Turn(steady.ReportedContact(tail)!);
            var distant=publish(RidgeWatch.All);
            var outside=Read(distant);
            quiet.RetireDesk();
            Require(outside.Contacts[0]==hidden && outside.Selection.CopiedBytes==0 &&
                outside.Selection.ChangesFrom(steady.Selection).Affected==1,"An unrelated block lost a prior overlay");
            Turn(neighbour);
            var local=publish(RidgeWatch.All);
            var inside=Read(local);
            distant.RetireDesk();
            Require(inside.Contacts[0]==hidden && inside.Contacts[1].Heading!=neighbour.Heading &&
                inside.Selection.CopiedBytes==bytes && inside.Selection.CarriedRows==1 &&
                inside.Selection.ChangesFrom(outside.Selection).Affected==1 &&
                !inside.Selection.ChangedSince(outside.Selection,0),"Raw target returned beside a changed row");
            game.StageFiringTarget(shooter,neighbour.Id);
            var restored=publish(RidgeWatch.All);
            var latest=Read(restored);
            local.RetireDesk();
            Require(latest.Contacts[0].FiringAt==neighbour.Id && latest.Selection.CopiedBytes==0 &&
                latest.Selection.ChangesFrom(inside.Selection).Affected==1 && hidden.FiringAt==-1 &&
                RidgeWatchWorkload.ObservationHash(first)==digest &&
                SeatPacket(restored.View(1)).SequenceEqual(SeatPacket(game.WatchReport(1))),
                "Full target recovery changed a retired reader or a private report");
            Console.WriteLine($"Full blocks={first.Selection.BorrowedPages} overlayBytes={bytes} retained={digest}");

            // The raw page has a stale reference beside a trusted motion.
            // Subsequent moves of the stale row must retain its redaction
            // while replacing its pose. Never widen private disclosure.
            int peer=latest.Contacts[^2].Id,other=latest.Contacts[^3].Id;
            game.StagePublicationFacing(peer,tail);
            game.StageFiringTarget(peer,int.MaxValue);
            var altered=publish(RidgeWatch.All);
            var a=Read(altered);
            Require(a.Selection.DirectMoves==1 && altered.Workload.SelectionVisits==1 &&
                a.ReportedContact(peer)!.FiringAt<0 && a.Selection.ChangesFrom(latest.Selection).Affected==2,
                "Changed firing ID was delivered as an ordinary move");
            game.StagePublicationFacing(peer,tail);
            var shifted=publish(RidgeWatch.All);
            var b=Read(shifted);
            var sealedPeer=b.ReportedContact(peer)!;
            Require(b.Selection.DirectMoves==1 && shifted.Workload.SelectionVisits==1 &&
                sealedPeer.FiringAt<0 && sealedPeer.FaceX!=a.ReportedContact(peer)!.FaceX &&
                b.Selection.ChangesFrom(a.Selection).Affected==2,
                "A prior Full redaction escaped on a later move");
            // Reject after the change mask has acquired ordinary edits.
            // A retry must recompute the stale shot, not trust that mask.
            game.StagePublicationFacing(other,tail);
            game.StageFiringTarget(tail,int.MaxValue);
            var retry=publish(RidgeWatch.All);
            bool failed=false;
            Duel.WorldGeneration.RejectMovement=true;
            try { retry.View(RidgeWatch.All); }
            catch(InvalidOperationException e) when(e.Message=="Interrupted Full handoff.") { failed=true; }
            finally { Duel.WorldGeneration.RejectMovement=false; }
            Require(failed && retry.Materialized==0 && retry.Workload.Reports==0,
                "Rejected Full motion committed a report");
            var c=Read(retry);
            Require(c.Selection.DirectMoves==0 && retry.Workload.SelectionVisits==2+c.Selection.CarriedRows &&
                c.ReportedContact(tail)!.FiringAt<0 && c.ReportedContact(peer)==sealedPeer &&
                c.Selection.ChangesFrom(b.Selection).Affected==2 && retry.Materialized==1 &&
                SeatPacket(retry.View(1)).SequenceEqual(SeatPacket(game.WatchReport(1))),
                "Failed Full publication contaminated retry or another viewer");
            // All rows dirty. The implicit dense change set still needs
            // both stale references, and must preserve previously held cuts.
            game.StagePublicationFacing(c.Units.Select(x=>x.Id).ToArray());
            var dense=publish(RidgeWatch.All);
            var d=Read(dense);
            Require(d.Selection.DirectMoves>0 && dense.Workload.Dense==1 &&
                dense.Workload.SelectionVisits+d.Selection.DirectMoves==d.Contacts.Length &&
                d.Selection.ChangesFrom(c.Selection).Affected==d.Contacts.Length &&
                d.ReportedContact(tail)!.FiringAt<0 && d.ReportedContact(peer)!.FiringAt<0 &&
                latest.ReportedContact(tail)!.FaceX!=c.ReportedContact(tail)!.FaceX &&
                RidgeWatchWorkload.ObservationHash(first)==digest,
                "Dense pose transfer bypassed an override or changed a held report");
            Console.WriteLine($"Full moves mixed={a.Selection.DirectMoves} override={b.Selection.DirectMoves} "+
                $"retry={c.Selection.DirectMoves} dense={d.Selection.DirectMoves} checked={dense.Workload.SelectionVisits} "+
                $"total={d.Contacts.Length}");
        }

        // Deliberately invalid Full masks exercise the publication boundary,
        // including the first rank outside a partial final block.
        private static void CheckFullMasks(DuelView first)
        {
            const int count=2;
            var source=new ReportPages<Contact>(1,null);
            var rows=source.Write(0,count);
            for(int i=0;i<count;i++) rows[i]=first.Contacts[i];
            var basis=new DuelView.ContactRows(null,source,count,false,null,count);
            foreach(var bad in new[]{Array.Empty<ulong>(),new[]{1UL<<count},new[]{0UL}})
            {
                bool denied=false;
                try { _=new DuelView.ContactRows(basis,source,count,true,bad,1); }
                catch(InvalidOperationException) { denied=true; }
                Require(denied,"An invalid Full mask reached publication");
            }
            var mask=new[]{1UL<<(count-1)};
            foreach(var bad in new[]{Array.Empty<ulong>(),new[]{1UL},mask})
            {
                bool denied=false;
                try { _=new DuelView.ContactRows(basis,source,count,true,mask,1,bad); }
                catch(InvalidOperationException) { denied=true; }
                Require(denied,"An invalid or aliased motion mask reached publication");
            }
            var valid=new DuelView.ContactRows(basis,source,count,true,mask,1);
            source.Retire();
            Require(valid.ChangesFrom(basis).Affected==0 && valid[0]==basis[0] && valid[1]==basis[1],
                "Valid tail mask or retained basis changed after rejection");
        }

        // Keep a paid march live across Full and private requests. The
        // independent report and replay oracles include the same-tick stop.
        private static void RecordedScoutPublication()
        {
            const int owner=0,ally=1;
            var game=MatchFixtures.Create(RidgeCapacity.Participants,teamSize:2,sight:true);
            using var record=Scenario.Record(game,watch:true);
            CommitRoster(game);
            const string predicate="recorded-paid-scout-publication";
            int startTick=game.Tick;
            using var gameplay=Scenario.TimedGameplay(game,predicate);
            int home=Own(game,owner,Hull.Base).Id;
            Order(game,owner,Maneuver.Train,home,(int)Hull.Scout);
            Advance(game,game.Config.Duration(Hull.Scout));
            var trained=Own(game,owner,Hull.Scout);
            int scout=trained.Id;
            var known=game.View(owner);
            var ground=game.OccupiedFixtureGround;
            // The recording needs a moving scout throughout the held cuts.
            // Pick a clear local leg from its actual paid deployment.
            int run=Math.Max(known.Layout.Scale.Wall(trained.Kind),
                checked((int)(((long)trained.Speed*(game.SeatCount+1)+Duel.Rate-1)/Duel.Rate)));
            var target=(from distance in new[]{run,2*run}
                        from bearing in new[]{(1,0),(0,1),(-1,0),(0,-1),(1,1),(-1,1),(-1,-1),(1,-1)}
                        let point=(X:trained.X+bearing.Item1*distance,Y:trained.Y+bearing.Item2*distance)
                        where RidgeConvoy.Clear(known.Layout,trained.Kind,trained.X,trained.Y,point.X,point.Y) &&
                            RidgeConvoy.Clear(ground,trained.Kind,trained.X,trained.Y,point.X,point.Y) &&
                            !known.Units.Any(c=>c.Id!=scout && c.Health>0 && c.Speed>0 &&
                                RidgeFleet.Obstructs(c.X,c.Y,trained.X,trained.Y,point.X,point.Y,
                                    known.Layout.Scale.Gap(trained.Kind,c.Kind)))
                        select ((int X,int Y)?)point).FirstOrDefault() ??
                throw new InvalidOperationException($"No clear paid scout march from {(trained.X,trained.Y)} on {known.Layout.Code}.");
            Scenario.Order(game,owner,new Directive(Maneuver.March,scout,target.X,target.Y,flags:OrderFlags.Direct));
            var publish=game.LivePublisher();
            var first=publish(RidgeWatch.All);
            var start=first.View(RidgeWatch.All).ReportedContact(scout)!;
            Require(first.Workload.WorldDense && first.Workload.ScoutColumns==0 && start.State==Work.Move,
                "Missing cold scout march");
            long columns=0;
            var held=new (Duel.WorldGeneration World,byte[] Packet)[game.SeatCount];
            for(int seat=0;seat<held.Length;seat++)
            {
                game.Step();
                var world=publish(seat==ally ? ally : RidgeWatch.All);
                var live=world.View(RidgeWatch.All);
                var direct=game.WatchReport(RidgeWatch.All);
                SameFullRows(live,direct);
                Require(RidgeWatchWorkload.ObservationHash(live)==RidgeWatchWorkload.ObservationHash(direct),
                    "March changed the published tick, pose or events");
                columns+=world.Workload.ScoutColumns;
                held[seat]=(world,SeatPacket(game.WatchReport(seat)));
            }
            var last=held[^1].World.View(RidgeWatch.All).ReportedContact(scout)!;
            int before=record.InputCount;
            var moving=SeatPacket(game.WatchReport(owner));
            Order(game,owner,Maneuver.Stop,scout);
            var halt=publish(owner);
            var stopped=SeatPacket(game.WatchReport(owner));
            Require(columns>0 && (start.X!=last.X || start.Y!=last.Y) && last.State==Work.Move &&
                halt.Workload.ScoutColumns==0 && halt.View(owner).ReportedContact(scout)!.State==Work.Idle &&
                stopped.SequenceEqual(SeatPacket(halt.View(owner))) && !moving.SequenceEqual(stopped),
                "Scout movement was rebuilt or a stop retained the moving owner");
            Parallel.For(0,held.Length,i=>
            {
                var view=held[i].World.View(i);
                Require(PrivateRows(view) && SeatPacket(view).SequenceEqual(held[i].Packet),
                    "A held scout observation inherited another cut or audience");
            });
            using var verification=Scenario.TimingVerification();
            var bytes=record.Capture().Encode();
            var replay=RecordedMatch.Decode(bytes,game.Scale,game.Config);
            replay.Verify();
            Require(!replay.Staged && replay.FinalFingerprint==ScenarioFiles.Hash(game.SaveState()),
                "Paid scout march failed to replay");
            var watch=new RidgeWatch(replay);
            foreach(int cursor in new[]{before,record.InputCount,before})
            {
                watch.Seek(game.Tick,cursor);
                Require(SeatPacket(watch.Observe(owner)).SequenceEqual(cursor==before ? moving : stopped) &&
                    watch.Observe(ally).ReportedContact(scout) is {HasOwnerFacts:false},
                    "Rewind lost the march, lost the stop or disclosed private scout facts");
            }
            Console.WriteLine($"scout march columns={columns} held={held.Length} recording={ScenarioFiles.Hash(bytes)}");
            Scenario.ObserveOutcome(predicate,new { StartTick = startTick, EndTick = game.Tick,
                Seats = held.Length, Owner = owner, Scout = scout, replay.InputCount });
        }

        // Deliberately isolate private inputs that can invalidate a
        // presentation-only write or a quiet row without a new tick.
        private static void ScoutDependencies()
        {
            const int owner=1,rival=0;
            var game=MatchFixtures.Create(RidgeCapacity.PairedSeats);
            Scenario.Audience(game);
            CommitRoster(game);
            int id=game.StageObservedTransfer(owner);
            int jammer=game.StageObservedTransfer(rival);
            game.StageScoutReach(id,false);
            var target=game.StagePublicationScoutLane(id,jammer);
            Order(game,owner,Maneuver.March,id,target.X,target.Y);
            var publish=game.LivePublisher();
            Contact Check(Duel.WorldGeneration world)
            {
                SameFullRows(world.View(RidgeWatch.All),game.WatchReport(RidgeWatch.All));
                for(int i=0;i<game.SeatCount;i++)
                    Require(PrivateRows(world.View(i)) &&
                        SeatPacket(world.View(i)).SequenceEqual(SeatPacket(game.WatchReport(i))),
                        "Scout dependency changed private knowledge or disclosure");
                return world.View(owner).ReportedContact(id)!;
            }
            var first=Check(publish(owner));
            Order(game,rival,Maneuver.Signal,jammer,1);
            game.StagePublicationFacing(id);
            var posed=publish(RidgeWatch.All);
            var moving=Check(posed);
            Require(posed.Workload.ScoutColumns==1 && moving.State==Work.Move && moving.SharesPrivate(first) &&
                !moving.Concealed && moving.JammerId==0,"Moving scout inherited stationary knowledge");
            game.StageScoutReach(id,true);
            game.StagePublicationFacing(id);
            var refitted=publish(owner);
            var fitted=Check(refitted);
            Require(refitted.Workload.ScoutColumns==0 && fitted.Reach>moving.Reach,
                "A pose write concealed a changed fitting");
            Order(game,owner,Maneuver.Stop,id);
            var halted=Check(publish(owner));
            Order(game,rival,Maneuver.Signal,jammer,0);
            var quiet=Check(publish(owner));
            Require(halted.JammerId==jammer && quiet.JammerId==0 && halted.State==Work.Idle &&
                posed.View(owner).ReportedContact(id)==moving && moving.JammerId==0 && moving.Reach==first.Reach,
                "A retained or quiet scout missed a change to private interference");
            Scenario.ObserveOutcome("scout-jam-and-refit-publication",new { Owner = owner, Rival = rival,
                Scout = id, Jammer = jammer, game.Tick });
            Console.WriteLine($"scout staged moving={moving.Reach} fitted={fitted.Reach} stopped={halted.JammerId} cleared={quiet.JammerId}");
        }

        // Drive ordinary march commands through the Watch publication path.
        // Every seat still receives its own byte-exact report when opened late.
        // Compare the owner's retained values separately from physical movement.
        private static void RecordedPoseChanges()
        {
            const int seats=RidgeCapacity.Participants;
            var game=MatchFixtures.Create(seats,teamSize:2,sight:true);
            using var record=Scenario.Record(game,watch:true);
            CommitRoster(game);
            const string predicate="recorded-pose-changes";
            int startTick=game.Tick;
            using var gameplay=Scenario.TimedGameplay(game,predicate);
            var publish=game.LivePublisher();
            var opening=game.WatchReport(RidgeWatch.All);
            foreach(var group in opening.Units.Where(c=>c.Kind==Hull.Worker).GroupBy(c=>c.Seat))
            {
                var actors=group.ToArray();
                for(int i=0;i<actors.Length;i++)
                {
                    var goal=actors[(i+1)%actors.Length];
                    Scenario.Order(game,group.Key,new Directive(Maneuver.March,actors[i].Id,
                        goal.X,goal.Y,flags:OrderFlags.Direct));
                }
            }
            var start=publish(RidgeWatch.All);
            var first=start.View(RidgeWatch.All);
            long reads=0,reused=0,normalized=0,pageBytes=0,selected=0,sources=0;
            long words=0,columns=0,reusedBodies=0;
            game.CheckPublicationColumns(first);
            var openingKeys=game.ExpectedAttachments();
            Require(start.Workload.AttachmentWrites==openingKeys.Length && SameAttachments(start,openingKeys),
                "Cold publication omitted an attachment");
            long contactWrites=0,borrowed=0,selectionBytes=0,scratchBytes=0,direct=0;
            var previous=first;
            var held=new (Duel.WorldGeneration World,byte[] Packet)[seats];
            for(int seat=0;seat<seats;seat++)
            {
                game.Step();
                var world=publish(RidgeWatch.All);
                var current=world.View(RidgeWatch.All);
                var expected=game.WatchReport(RidgeWatch.All);
                SameFullRows(current,expected);
                Require(current.Tick==game.Tick && expected.Events.SequenceEqual(current.Events) &&
                    RidgeWatchWorkload.ObservationHash(expected)==RidgeWatchWorkload.ObservationHash(current),
                    "Full delivery changed tick, ordered events or observation");
                int changed=0;
                for(int i=0;i<current.Contacts.Length;i++)
                {
                    bool replaced=current.Contacts[i]!=previous.Contacts[i];
                    Require(current.Selection.ChangedSince(previous.Selection,i)==replaced,
                        "A Full movement omitted or invented a change");
                    if(replaced) changed++;
                }
                Require(current.Selection.ChangesFrom(previous.Selection).Affected==changed &&
                    current.WatchCounts==expected.WatchCounts,"Full movement tally or changed rank drift");
                previous=current;
                direct+=current.Selection.DirectMoves;
                borrowed+=current.Selection.BorrowedPages;
                selectionBytes+=current.Selection.CopiedBytes;
                scratchBytes+=world.Workload.ScratchBytes;
                held[seat]=(world,SeatPacket(game.WatchReport(seat)));
                var work=world.Workload;
                Require(work.Lenses==1 && work.Reports==1 && work.Deferred==0,"unused private lens opened");
                reads+=work.OwnerRows; reused+=work.OwnerReuses; normalized+=work.Normalizations;
                words+=work.WordRows; columns+=work.ColumnRows;
                contactWrites+=work.ActorWrites;
                reusedBodies+=work.ReusedBodies;
                Require(world.SharesAttachments(start) && work.AttachmentWrites==0 &&
                    work.AttachmentPages==0 && SameAttachments(world,openingKeys),
                    "Ordinary movement rewrote a stable attachment page");
                pageBytes+=work.PageBytes; selected+=work.SelectionVisits; sources+=work.Sources;
            }
            var last=held[^1].World.View(RidgeWatch.All);
            int moved=first.Units.Count(old=>last.ReportedContact(old.Id)
                is Contact row && (row.X!=old.X || row.Y!=old.Y) && row.SharesPrivate(old));
            Parallel.For(0,seats,i=>
            {
                var view=held[i].World.View(i);
                Require(PrivateRows(view) && SeatPacket(view).SequenceEqual(held[i].Packet),
                    "held pose, target or owner projection drift");
            });
            using var verification=Scenario.TimingVerification();
            var raw=record.Capture().Encode();
            var replay=RecordedMatch.Decode(raw,game.Scale,game.Config);
            replay.Verify();
            Require(!replay.Staged && replay.FinalFingerprint==ScenarioFiles.Hash(game.SaveState()),
                "movement publication changed replay");
            Console.WriteLine($"pose cuts={seats} moved={moved} normalized={normalized} reads={reads} reused={reused} "+
                $"sources={sources} selected={selected} pageBytes={pageBytes} ownerMask={game.OwnerMaskBytes} "+
                $"recording={ScenarioFiles.Hash(raw)} "+
                $"packets={ScenarioFiles.Hash(held.SelectMany(p=>p.Packet).ToArray())}");
            Require(first.Units.Any(old=>last.ReportedContact(old.Id) is Contact row &&
                (row.X!=old.X || row.Y!=old.Y) && row.SharesBody(old) && !row.SharesPresentation(old)),
                "A recorded move rebuilt all stable public bodies or used an obsolete pose");
            Console.WriteLine($"attachment movement writes={contactWrites} shared={seats}");
            Console.WriteLine($"Full delivery visits={selected} borrowed={borrowed} copied={selectionBytes} scratch={scratchBytes}");
            Console.WriteLine($"moving bodies={reusedBodies} sources={sources} direct={direct}");
            Require(direct>0 && selected+direct==sources,
                "Motion delivery visited every sealed row or hid a changed rank");
            Require(reusedBodies>0 && reusedBodies<=sources,"No stable body reached a moving owner");
            Require(borrowed>0 && selectionBytes==0 && scratchBytes==0,
                "Recorded movement staged or copied the complete Full selection");
            Require(contactWrites>=sources && contactWrites>0,"Missing changed actor pages");
            Require(words>0 && columns>0 && columns<=reused,
                "An ordinary movement read every live actor or mapped every dirty bit");
            Require(moved>0 && reused>=moved && reads+reused==normalized,
                "pose-only updates rebuilt every private owner input");
            Scenario.ObserveOutcome(predicate,new { StartTick = startTick, EndTick = game.Tick,
                Seats = held.Length, Moved = moved, replay.InputCount });
        }

        // Follow a real order through a held, unopened world and a seek
        // across two command cursors at the same tick. The direct path has
        // no publication predecessor or private template.
        private static void RecordedOwnerDetails()
        {
            const int owner=1,observer=0;
            var game=MatchFixtures.Create(RidgeCapacity.Participants,teamSize:2,sight:true);
            using var record=Scenario.Record(game,watch:true);
            CommitRoster(game);
            var direct=game.WatchReport(owner);
            var workers=direct.Units.Where(c=>c.Seat==owner && c.Kind==Hull.Worker).ToArray();
            int first=workers[0].Id,second=workers[1].Id;
            var before=SeatPacket(direct);
            int tick=game.Tick, start=record.InputCount;
            var publish=game.LivePublisher();
            int reads=Contact.InitialCrewReads;
            var cold=publish(observer);
            var warm=publish(observer);
            Order(game,owner,Maneuver.Duty,first,(int)Duty.Alloy);
            int end=record.InputCount;
            var after=SeatPacket(game.WatchReport(owner));
            var changed=publish(owner);
            var current=changed.View(owner);
            var held=warm.View(owner);
            var old=held.ReportedContact(first)!;
            var peer=held.ReportedContact(second)!;
            var work=cold.Workload;
            Require(Contact.InitialCrewReads==reads && work.DeferredCrews>0 && work.SharedOwners>0 &&
                work.OwnerRows==work.OwnerAllocations+work.SharedOwners && warm.Workload.OwnerAllocations==0 &&
                old.SharesPrivate(peer) && !old.SharesPrivate(warm.View(observer).Units.First(c=>
                    c.Seat==observer && c.Kind==Hull.Worker)),
                "Eager crew inspection, missing private sharing or invalid template scope");
            Require(!current.ReportedContact(first)!.SharesPrivate(peer),
                "A private order retained the previous crew template");
            Require(old.Crew.Lineage==first && peer.Crew.Lineage==second && Contact.InitialCrewReads==reads+2 &&
                old.Duty!=Duty.Alloy && current.ReportedContact(first)!.Duty==Duty.Alloy &&
                !before.SequenceEqual(after) && before.SequenceEqual(SeatPacket(cold.View(owner))) &&
                before.SequenceEqual(SeatPacket(held)) && after.SequenceEqual(SeatPacket(current)),
                "Owner identity or order crossed a held publication");
            var fork=old.Fork();
            fork.Id=second;
            fork.Veteran=CrewInfo.TopRank;
            Require(fork.Crew.Equals(old.Crew) && peer.Crew.Lineage==second,
                "A detached edit recomputed a frozen crew or modified a peer");
            RequireReadOnly(()=>old.Crew=default);
            Console.WriteLine($"owner rows={work.OwnerRows} allocated={work.OwnerAllocations} shared={work.SharedOwners} deferred={work.DeferredCrews}");
            var raw=record.Capture().Encode();
            var history=RecordedMatch.Decode(raw,game.Scale,game.Config);
            history.Verify();
            Require(!history.Staged && history.FinalFingerprint==ScenarioFiles.Hash(game.SaveState()),
                "Recorded owner order did not replay");
            var watch=new RidgeWatch(history);
            foreach(int cursor in new[]{end,start,end})
            {
                watch.Seek(tick,cursor);
                var expected=cursor==start ? before : after;
                Require(expected.SequenceEqual(SeatPacket(watch.Observe(owner))) &&
                    expected.SequenceEqual(SeatPacket(watch.Observe(owner))) &&
                    watch.Observe(observer).ReportedContact(first) is {HasOwnerFacts:false,Crew:{Lineage:0}},
                    "Restored owner details were stale or visible to another seat");
            }
            Console.WriteLine($"owner recording={ScenarioFiles.Hash(raw)} before={ScenarioFiles.Hash(before)} after={ScenarioFiles.Hash(after)}");
            Scenario.ObserveOutcome("recorded-owner-duty-detail",new { Owner = owner, Worker = first,
                BeforeCursor = start, AfterCursor = end, Tick = tick });
        }

        // Paid work and queued routes can change between two publications
        // without a tick. Keep the first inspection cold through cancellation,
        // revocation, and a branch at exactly the original input cursor.
        private static void RecordedInspections()
        {
            const int owner=0,ally=1,epoch=1;
            var game=MatchFixtures.Create(RidgeCapacity.Participants,teamSize:2,sight:true);
            using var record=Scenario.Record(game,watch:true);
            CommitRoster(game);
            var start=game.View(owner);
            var worker=start.Units.First(c=>c.Seat==owner && c.Kind==Hull.Worker);
            int baseId=start.Units.First(c=>c.Seat==owner && c.Kind==Hull.Base).Id;
            int id=worker.Id;
            var march=new Directive(Maneuver.March,id,worker.X+2100,worker.Y,183,OrderFlags.Direct|OrderFlags.Exact);
            var leg=new Directive(Maneuver.March,id,worker.X,worker.Y,3599,OrderFlags.Cautious|OrderFlags.Append);
            Require(game.Apply(owner,march) && game.Apply(owner,leg),"Missing inspection route");
            Require(game.Apply(owner,new Directive(Maneuver.Train,baseId,(int)Hull.Worker),out var paid) && paid.Ticket>0,
                "Missing paid inspection job");
            int at=record.InputCount;
            var played=SeatPacket(game.WatchReport(owner));
            var publish=game.NetworkPublisher();
            var pinnedOrders=Contact.InspectionRows<Directive>.Pinned;
            var pinnedJobs=Contact.InspectionRows<Job>.Pinned;
            var orders=Contact.InspectionRows<Directive>.Materialized;
            var jobs=Contact.InspectionRows<Job>.Materialized;
            void Work(int commands,int tickets)
            {
                Require(Contact.InspectionRows<Directive>.Materialized-orders==commands &&
                    Contact.InspectionRows<Job>.Materialized-jobs==tickets,
                    $"Unexpected inspection projection, expected {commands} orders and {tickets} jobs");
            }
            var once=publish(1<<owner);
            var pending=once.View(owner);
            var repeat=publish(1<<owner);
            var wait=repeat.View(owner);
            // The unchanged order queue needs no visit. The paid ticket
            // remains mutable, even when the producer clock has not advanced.
            Require(repeat.Workload.OwnerReuses==0 && repeat.Workload.OwnerRows==1 &&
                pending.ReportedContact(id)==wait.ReportedContact(id),
                "Unchanged route rebuilt private owner inputs or skipped the producer");
            Require(Contact.InspectionRows<Directive>.Pinned==pinnedOrders+1 &&
                Contact.InspectionRows<Job>.Pinned==pinnedJobs+1,
                "An unchanged cut copied its inspection inputs twice");
            var direct=game.View(owner).WithEvents(Array.Empty<BattleEvent>());
            var before=SeatPacket(direct);
            var restored=Duel.RestoreState(game.SaveState(),game.Scale).View(owner).WithEvents(Array.Empty<BattleEvent>());
            var saved=restored.ReportedContact(id)!;
            Require(saved.Flags==march.Flags && saved.Orders.Single().Flags==leg.Flags &&
                SeatPacket(restored).SequenceEqual(before),"Persisted active or pending order changed");
            using var relay=new DuelTransport.ReportBody();
            var none=Array.Empty<(long,RidgeOrderResult)>();
            var events=Array.Empty<BattleEvent>();
            byte[] Packet(DuelView view,long number)
            {
                using var raw=new System.IO.MemoryStream();
                using var writer=new System.IO.BinaryWriter(raw);
                DuelTransport.WriteReport(writer,epoch,number,view,events,0,none);
                return raw.ToArray();
            }
            void Deliver(Duel.WorldGeneration world,DuelView expected)
            {
                using var bytes=new System.IO.MemoryStream();
                var report=world.View(owner);
                var image=relay.Build(epoch,world.Number,report,events,0,none,world.Number);
                image.WriteTo(bytes);
                Require(Packet(expected,world.Number).SequenceEqual(bytes.ToArray()),
                    "Relay inspection bytes drifted from the direct seat");
            }
            var watch=game.LivePublisher();
            var held=watch(ally);
            var otherView=held.View(ally);
            Require(otherView.ReportedContact(id) is {HasOwnerFacts:false} seen && seen.Orders.Length==0 &&
                otherView.ReportedContact(baseId) is {HasOwnerFacts:false} producer && producer.Jobs.Length==0,
                "An ally opened or inherited owner inspection inputs");
            Require(game.Apply(owner,leg),"Second queued route was rejected");
            Order(game,owner,Maneuver.Train,baseId,(int)Hull.Worker);
            var both=publish(1<<owner);
            var doubled=both.View(owner);
            var doubleView=game.View(owner).WithEvents(events);
            var doublePacket=SeatPacket(doubleView);
            Order(game,owner,Maneuver.CancelJob,baseId,paid.Ticket);
            Order(game,owner,Maneuver.Stop,id);
            var trimmed=publish(1<<owner);
            var last=game.View(owner).WithEvents(events);
            var revoked=publish(1<<ally);
            var foreign=revoked.View(ally);
            Require(foreign.ReportedContact(id) is {HasOwnerFacts:false} outsider && outsider.Orders.Length==0 &&
                foreign.ReportedContact(baseId) is {HasOwnerFacts:false} other && other.Jobs.Length==0 &&
                last.ReportedContact(baseId)!.Jobs.Single().Id!=paid.Ticket && last.ReportedContact(id)!.Orders.Length==0,
                "Retired plans or paid work survived cancellation and revocation");
            var site=pending.ReportedContact(baseId)!;
            var unit=pending.ReportedContact(id)!;
            Require(site.Queued==1 && site.Next==Hull.Worker && site.PaidAlloy==direct.ReportedContact(baseId)!.PaidAlloy &&
                pending.WatchCounts==wait.WatchCounts,"A held quote changed with the live queue");
            Work(0,0);
            var extended=doubled.ReportedContact(id)!;
            Require(unit.SharesOwnerValues(extended) && !unit.SharesAssignment(extended) && !unit.SharesPrivate(extended) &&
                unit.OrderInputs.Length==1 && extended.OrderInputs.Length==2,
                "Appending a recorded leg rebuilt unchanged owner values or reused a stale route");
            Require(site.JobInputs.Pending && unit.OrderInputs.Pending &&
                doubled.ReportedContact(baseId)!.JobInputs.Pending && doubled.ReportedContact(id)!.OrderInputs.Pending,
                "An unopened queue or a quoted total forced an inspection");
            Deliver(once,direct);
            Work(1,1);
            Deliver(repeat,direct);
            Work(1,1);
            int idle=relay.Visited;
            Require(idle==0 && relay.SharedBytes>0,"A quiet relay encoded held inspection rows");
            Deliver(both,doubleView);
            Work(3,3);
            Deliver(trimmed,last);
            Work(3,4);
            Require(!site.JobInputs.Pending && !unit.OrderInputs.Pending && site.Jobs==wait.ReportedContact(baseId)!.Jobs &&
                unit.Orders==wait.ReportedContact(id)!.Orders && site.Jobs.ToArray().Single().Id==paid.Ticket,
                "Inspection activation was lost or repeated on the same retained queue");
            RequireReadOnly(()=>site.Jobs[0]=default);
            RequireReadOnly(()=>unit.Orders[0]=default);
            var detached=site.Fork();
            detached.Jobs=Array.Empty<Job>();
            Require(detached.QueueTotal==site.QueueTotal && detached.PaidAlloy==site.PaidAlloy &&
                detached.Next==site.Next,"Editing a detached queue rewrote its paid quote");
            bool denied=false;
            try { revoked.View(owner); } catch(InvalidOperationException) { denied=true; }
            Require(denied && site.Jobs.Single().Id==paid.Ticket && unit.Orders.Single().Heading==leg.Heading &&
                before.SequenceEqual(SeatPacket(wait)) && doublePacket.SequenceEqual(SeatPacket(doubled)),
                "A replaced queue changed an old packet or reopened a revoked seat");
            Work(3,4);
            Console.WriteLine($"inspection relay orders={Contact.InspectionRows<Directive>.Materialized-orders} "+
                $"jobs={Contact.InspectionRows<Job>.Materialized-jobs} idle={idle}");
            // Watch skipped the longer queue. Its new one-ticket cut must
            // reject the earlier single ticket despite matching lengths.
            var revision=watch(owner).View(owner);
            Require(revision.ReportedContact(baseId)!.Jobs.Single().Id==last.ReportedContact(baseId)!.Jobs.Single().Id &&
                revision.ReportedContact(id)!.Orders.Length==0,
                "An equal-length replacement kept the prior paid ticket");
            var slow=held.View(owner);
            Require(slow.ReportedContact(baseId)!.JobInputs.Pending && slow.ReportedContact(id)!.OrderInputs.Pending,
                "A relay or foreign viewer opened another publisher's inspection");
            Parallel.For(0,game.SeatCount,i=>
            {
                var view=held.View(i%2==0 ? owner : RidgeWatch.All);
                Require(view.ReportedContact(id)!.Orders==slow.ReportedContact(id)!.Orders &&
                    view.ReportedContact(baseId)!.Jobs==slow.ReportedContact(baseId)!.Jobs &&
                    view.ReportedContact(baseId)!.Jobs.Single().Id==paid.Ticket,
                    "Concurrent readers published different versions of a private queue");
            });
            Require(played.SequenceEqual(SeatPacket(slow)),"Slow Watch reader saw a cancellation too early");
            var raw=record.Capture().Encode();
            var history=RecordedMatch.Decode(raw,game.Scale,game.Config);
            history.Verify();
            var replay=new RidgeWatch(history);
            replay.Seek(game.Tick,at);
            var earlier=replay.Observe(owner);
            var fork=history.Fork(game.Tick,at);
            // At the same recorded cursor, change only the branch's grid.
            // Its preview needs a writable projection until power returns.
            var stream=fork.LivePublisher();
            var normal=stream(RidgeWatch.All).View(RidgeWatch.All);
            var replayed=replay.Observe(RidgeWatch.All);
            Order(fork,owner,Maneuver.Grid,baseId,RidgeGrid.Suspended);
            var suspended=stream(RidgeWatch.All).View(RidgeWatch.All);
            SameFullRows(suspended,fork.WatchReport(RidgeWatch.All));
            Order(fork,owner,Maneuver.Grid,baseId,RidgeGrid.Normal);
            var active=stream(RidgeWatch.All).View(RidgeWatch.All);
            SameFullRows(active,fork.WatchReport(RidgeWatch.All));
            Order(fork,owner,Maneuver.CancelJob,baseId,paid.Ticket);
            Require(normal.Selection.BorrowedPages>0 && normal.ReportedContact(baseId)!.GridHeld==0 &&
                suspended.Selection.BorrowedPages==0 && suspended.ReportedContact(baseId)!.GridHeld!=0 &&
                active.Selection.BorrowedPages>0 && active.ReportedContact(baseId)!.GridHeld==0 &&
                active.ReportedContact(baseId)!.Jobs.Single().Id==paid.Ticket &&
                RidgeWatchWorkload.ObservationHash(replayed)==RidgeWatchWorkload.ObservationHash(normal),
                "A grid preview crossed the branch, held report or recorded cursor");
            replay.Seek(game.Tick,record.InputCount);
            Require(!history.Staged && fork.View(owner).ReportedContact(baseId)!.Queued==0 &&
                played.SequenceEqual(SeatPacket(earlier)) && played.SequenceEqual(SeatPacket(slow)) &&
                SeatPacket(replay.Observe(owner)).SequenceEqual(SeatPacket(game.WatchReport(owner))),
                "Branch, seek or grant loss changed a held inspection");
            RetainedQueues(history.Fork(game.Tick,at),owner,baseId);
            RecordedRosterGrowth(history.Fork(game.Tick,at),owner,ally,baseId);
            Console.WriteLine($"inspection recording={ScenarioFiles.Hash(raw)} one={ScenarioFiles.Hash(before)} two={ScenarioFiles.Hash(doublePacket)}");
            Scenario.ObserveOutcome("queued-orders-and-paid-ticket",new { Owner = owner, Worker = id,
                paid.Ticket, BeforeCursor = at, AfterCursor = record.InputCount });
        }

        // Continue the same verified paid production order through its
        // actual completion. Hold the ally's cut unopened past the birth.
        private static void RecordedRosterGrowth(Duel game,int owner,int ally,int producer)
        {
            using var record=Scenario.Record(game,watch:true);
            var opening=game.View(owner).ReportedContact(producer)!;
            var job=opening.Jobs.Single();
            int remaining=opening.QueueTicks+job.DeployTicks;
            for(int i=1;i<remaining;i++) game.Step();
            var publish=game.LivePublisher();
            var prior=publish(ally);
            var expected=game.WatchReport(owner);
            var held=SeatPacket(expected);
            var seen=SeatPacket(game.WatchReport(ally));
            int count=game.ActorMembership.Field;
            game.Step();
            var next=publish(RidgeWatch.All);
            var full=next.View(RidgeWatch.All);
            var work=next.Workload;
            SameFullRows(full,game.WatchReport(RidgeWatch.All));
            Require(prior.Materialized==0 && work.WorldDense && work.OwnerReuses>0 &&
                work.OwnerRows+work.OwnerReuses==work.Normalizations && work.Normalizations==count+1 &&
                work.ShiftedOwners==0 && full.Contacts.Length==count+1 &&
                full.ReportedContact(producer)!.Jobs.Length==0 && expected.ReportedContact(producer)!.Queued==1 &&
                full.Contacts[^1].Kind==job.Kind && full.Contacts[^1].Seat==owner &&
                full.Contacts[^1].Crew.Lineage==full.Contacts[^1].Id &&
                SeatPacket(next.View(owner)).SequenceEqual(SeatPacket(game.WatchReport(owner))) &&
                SeatPacket(next.View(ally)).SequenceEqual(SeatPacket(game.WatchReport(ally))),
                "A paid birth recaptured every owner or reused its producer or new actor");
            Require(held.SequenceEqual(SeatPacket(prior.View(owner))) &&
                seen.SequenceEqual(SeatPacket(prior.View(ally))) &&
                prior.View(ally).ReportedContact(producer) is {HasOwnerFacts:false,Queued:0},
                "A held grant followed the birth or disclosed a ticket");
            var raw=record.Capture().Encode();
            var history=RecordedMatch.Decode(raw,game.Scale,game.Config);
            history.Verify();
            Require(!history.Staged && history.FinalFingerprint==ScenarioFiles.Hash(game.SaveState()) &&
                SeatPacket(history.Fork(game.Tick).WatchReport(owner)).SequenceEqual(SeatPacket(next.View(owner))),
                "Production replay changed a birth report");
            Console.WriteLine($"roster birth total={work.Normalizations} captured={work.OwnerRows} "+
                $"reused={work.OwnerReuses} recording={ScenarioFiles.Hash(raw)}");
        }

        // A changing clock or stance replaces the contact, not the paid
        // ticket or the route. Open both retained queues only after the cut.
        private static void RetainedQueues(Duel game,int seat,int producer)
        {
            var guard=game.View(seat).Units.First(c=>c.Seat==seat && c.Kind==Hull.Patrol);
            int id=guard.Id;
            Scenario.Order(game,seat,new Directive(Maneuver.March,id,guard.X+2100,guard.Y,flags:OrderFlags.Direct));
            Scenario.Order(game,seat,new Directive(Maneuver.March,id,guard.X,guard.Y,flags:OrderFlags.Append));
            var publish=game.NetworkPublisher();
            byte[] Direct() => SeatPacket(game.View(seat).WithEvents(Array.Empty<BattleEvent>()));
            var before=Direct();
            var first=publish(1<<seat).View(seat);
            var prior=first.ReportedContact(producer)!;
            var moving=first.ReportedContact(id)!;
            Order(game,seat,Maneuver.Stance,id,(int)FirePolicy.Hold);
            game.Step();
            var after=Direct();
            var second=publish(1<<seat).View(seat);
            var next=second.ReportedContact(producer)!;
            var changed=second.ReportedContact(id)!;
            Require(prior!=next && prior.QueueTicks>next.QueueTicks && next.QueueTicks>0 &&
                moving.Fire!=changed.Fire && !moving.SharesOwnerValues(changed) && !moving.SharesPrivate(changed) &&
                prior.JobInputs.Pending && next.JobInputs.Pending &&
                moving.OrderInputs.Pending && changed.OrderInputs.Pending,
                "Missing cold queue, production clock or private stance transition");
            int jobs=Contact.InspectionRows<Job>.Materialized,orders=Contact.InspectionRows<Directive>.Materialized;
            bool paid=prior.Jobs==next.Jobs;
            bool route=changed.Orders==moving.Orders;
            jobs=Contact.InspectionRows<Job>.Materialized-jobs;
            orders=Contact.InspectionRows<Directive>.Materialized-orders;
            Require(paid && route && jobs==1 && orders==1,
                $"Repeated inspection of retained inputs, jobs={jobs} same={paid} orders={orders} same={route}");
            Require(before.SequenceEqual(SeatPacket(first)) && after.SequenceEqual(SeatPacket(second)),
                "A shared inspection replaced its contact's clock or stance");
        }

        // Focused staging forces a retirement with a reused external ID.
        // Only the old cut grants the original owner the veteran history.
        private static void RetiredOwnerDetails()
        {
            const int owner=1,observer=0;
            var game=MatchFixtures.Create(RidgeCapacity.Participants,teamSize:2,sight:true);
            CommitRoster(game);
            int id=game.StageObservedTransfer(owner);
            var publish=game.NetworkPublisher();
            byte[] Direct() => SeatPacket(game.View(owner).WithEvents(Array.Empty<BattleEvent>()));
            var first=publish(1<<owner);
            var opening=Direct();
            game.StagePublishedService(id);
            var veteran=publish(1<<owner);
            var service=Direct();
            game.StagePublishedService(id);
            var promoted=publish(1<<owner);
            var earned=Direct();
            // Unchanged service must be free. At top rank, another credit
            // mutates only the existing crew record, never the veteran field.
            var quiet=publish(1<<owner);
            Require(quiet.Workload.WorldVisits==0 && quiet.Workload.OwnerRows==0,
                "An unchanged crew forced an owner scan");
            game.StagePublishedService(id);
            var credited=publish(1<<owner);
            var creditedPacket=Direct();
            var revoked=publish(1<<observer);
            bool denied=false;
            try { revoked.View(owner); }
            catch(InvalidOperationException) { denied=true; }
            game.StageObservedTransfer(observer,id);
            var replaced=publish((1<<observer)|(1<<owner));
            var current=replaced.View(observer).ReportedContact(id)!;
            Require(denied && first.Materialized==0 && veteran.Materialized==0 && promoted.Materialized==0 &&
                revoked.View(observer).ReportedContact(id) is {HasOwnerFacts:false,Crew:{Lineage:0}} &&
                replaced.View(owner).ReportedContact(id) is {HasOwnerFacts:false,Crew:{Lineage:0}} &&
                current.Crew.Lineage==id && current.Crew.Credits==0 && current.Crew.Rank==0,
                "A revoked or replaced owner retained private service");
            var previous=promoted.View(owner).ReportedContact(id)!;
            var latest=credited.View(owner).ReportedContact(id)!;
            Require(quiet.View(owner).ReportedContact(id)==previous && latest.Crew.Rank==CrewInfo.TopRank &&
                latest.Crew.Credits>previous.Crew.Credits && creditedPacket.SequenceEqual(SeatPacket(credited.View(owner))),
                "An in-place service credit went missing or changed a held report");
            var held=new[]{(World:first,Packet:opening,Rank:0),(World:veteran,Packet:service,Rank:1),
                (World:promoted,Packet:earned,Rank:CrewInfo.TopRank)};
            Parallel.ForEach(held,entry=>
            {
                var view=entry.World.View(owner);
                var row=view.ReportedContact(id)!;
                var crew=row.Crew;
                Require(crew.Lineage==id && crew.Rank==entry.Rank && crew.Honours==entry.Rank &&
                    !row.SharesPresentation(current) && entry.Packet.SequenceEqual(SeatPacket(view)),
                    "A delayed reader resolved crew from a later record or replacement");
            });
        }

        // Deliberately shift a page without changing its external IDs.
        // Reusing the new rank's old private bit, clearing the writer's
        // cursor on failure, or promoting a formerly public row is unsafe.
        private static void RemappedNetworkOrders()
        {
            const int owner=1,ally=0;
            var game=MatchFixtures.Create(RidgeCapacity.Participants,teamSize:2,sight:true);
            CommitRoster(game);
            int front=game.StageObservedTransfer(owner);
            int tail=game.StageShiftedRows(owner,front);
            var rows=game.View(owner).Units;
            int held=rows[^2].Id,edited=rows[^3].Id,veteran=rows[^4].Id;
            game.StageProjection(held,false,1);
            game.StageProjection(edited,false,1);
            game.StagePublishedService(veteran);
            byte[] Direct(int seat) => SeatPacket(game.View(seat).WithEvents(Array.Empty<BattleEvent>()));
            var publish=game.NetworkPublisher();
            var original=publish(1<<owner);
            var old=Direct(owner);
            game.StageObservedTransfer(owner,front);
            game.StageProjection(edited,false,0);
            game.StagePublicationFacing(held,edited);
            game.StagePublishedService(veteran);
            bool failed=false;
            try { game.CheckedCut(()=>publish(1<<owner),(_,_)=>throw new InvalidOperationException("reject remap")); }
            catch(InvalidOperationException e) when(e.Message=="reject remap") { failed=true; }
            var retry=publish(1<<owner);
            var active=retry.View(owner);
            var work=retry.Workload;
            Require(failed && retry.Number==original.Number+1 && work.WorldDense && work.ShiftedOwners>0 &&
                original.Materialized==0 && active.ReportedContact(held)!.OrderInputs.Pending &&
                active.ReportedContact(edited)!.Orders.Single().Heading==0 &&
                active.ReportedContact(veteran)!.Crew.Rank==CrewInfo.TopRank &&
                Direct(owner).SequenceEqual(SeatPacket(active)),
                "Shifted order, service history or reserved cursor drifted after retry");
            var prior=original.View(owner);
            var saved=prior.ReportedContact(held)!;
            var moved=active.ReportedContact(held)!;
            Require(saved!=moved && saved.FaceX!=moved.FaceX && saved.Orders==moved.Orders &&
                saved.SharesPrivate(moved) && prior.ReportedContact(edited)!.Orders.Single().Heading==1 &&
                old.SequenceEqual(SeatPacket(prior)),"A shifted queue was opened twice or mutated a held view");
            game.StageObservedTransfer(ally,tail);
            var revoked=publish(1<<ally);
            var scopedAlly=revoked.View(ally);
            bool denied=false;
            try { revoked.View(owner); } catch(InvalidOperationException) { denied=true; }
            Require(denied && scopedAlly.ReportedContact(held) is {HasOwnerFacts:false,Orders:{Length:0}} &&
                Direct(ally).SequenceEqual(SeatPacket(scopedAlly)),"A switched viewer inherited a private route");
            game.StageObservedTransfer(owner,front);
            var rejoined=publish(1<<owner);
            var returned=rejoined.View(owner);
            Require(rejoined.Workload.OwnerReuses==0 && returned.ReportedContact(held)!.Orders.Single().Heading==1 &&
                Direct(owner).SequenceEqual(SeatPacket(returned)),"Reconnected owner inherited a public projection");
            game.StageProjection(edited,false,1);
            game.StageObservedTransfer(owner,front);
            var other=game.NetworkPublisher()(1<<owner);
            var stale=publish(1<<owner);
            Require(stale.Workload.OwnerReuses==0 && stale.View(owner).ReportedContact(edited)!.Orders.Single().Heading==1 &&
                SeatPacket(stale.View(owner)).SequenceEqual(SeatPacket(other.View(owner))) &&
                Direct(owner).SequenceEqual(SeatPacket(stale.View(owner))) &&
                active.ReportedContact(edited)!.Orders.Single().Heading==0,
                "A second publisher consumed an edit during compaction");
            Console.WriteLine($"roster retry shifted={work.ShiftedOwners} reused={work.OwnerReuses} captured={work.OwnerRows} "+
                $"rejoined={rejoined.Workload.OwnerReuses} competing={stale.Workload.OwnerReuses}");
        }

        private static bool SameAttachments(Duel.WorldGeneration world,ulong[] expected)
        {
            for(int i=0;i<expected.Length;i++)
                if(world.AttachmentAt(i)!=expected[i]) return false;
            return true;
        }

        private static void NetworkCuts(int seats)
        {
            var game=MatchFixtures.Create(seats,teamSize:seats/2,sight:true);
            CommitRoster(game);
            int id=game.StageObservedTransfer(1);
            var capture=game.NetworkPublisher();
            const int first=1,second=1<<1;
            static void Invalid(Action read,bool invalidMask=false)
            {
                try { read(); }
                catch(ArgumentOutOfRangeException) when(invalidMask) { return; }
                catch(InvalidOperationException) when(!invalidMask) { return; }
                throw new InvalidOperationException("Accepted an unauthorized network demand");
            }
            DuelView Check(Duel.WorldGeneration cut,int seat)
            {
                var report=cut.View(seat);
                var direct=game.View(seat);
                Require(!game.CanWatch && report==cut.View(seat) && report.Seat==seat &&
                    !report.IsAllSeatsObserver && PrivateRows(report) && report.Events.Length==0 &&
                    report.EventSerial==direct.EventSerial && report.EffectsThrough==direct.EffectsThrough &&
                    SeatPacket(report).SequenceEqual(SeatPacket(direct.WithEvents(Array.Empty<BattleEvent>()))),
                    "An admitted report differs from its authorized seat");
                return report;
            }
            Invalid(()=>capture(0),true);
            Invalid(()=>capture(1<<seats),true);
            var cold=capture(second);
            Invalid(()=>cold.View(RidgeWatch.All));
            Invalid(()=>cold.View(0));
            Require(cold.Number==1 && cold.Materialized==0 && cold.Workload.Lenses==1 &&
                cold.Workload.Surveys==1 && cold.Workload.Ledgers==1 &&
                cold.Workload.GridSites==game.OwnerSites(1),
                "Single-seat transport prepared a spectator or another owner");
            var own=Check(cold,1);
            var admitted=game.ExpectedAttachments(game.View(1));
            Require(SameAttachments(cold,admitted) && cold.Workload.AttachmentWrites==own.Units.Length,
                "A new connection pinned an unauthorized attachment");
            var held=SeatPacket(own);
            Require(cold.Workload.OwnerRows==own.Units.Count(c=>c.Seat==1) &&
                cold.Workload.Normalizations==own.Units.Length,"Unrequested owner data was normalized");
            var quiet=capture(second);
            var repeat=Check(quiet,1);
            var changes=repeat.Selection.ChangesFrom(own.Selection);
            Require(!changes.Dense && changes.Affected==0 && quiet.Workload.SelectionVisits==0 &&
                quiet.Workload.PageBytes==0,"Quiet transport lost its authorized basis");
            game.StageProjection(id,false,1);
            bool interrupted=false;
            try
            {
                game.CheckedCut(()=>capture(second),(_,__)=>throw new InvalidOperationException("request lost"));
            }
            catch(InvalidOperationException e) when(e.Message=="request lost") { interrupted=true; }
            var retry=capture(second);
            var local=Check(retry,1);
            Require(interrupted && retry.Number==quiet.Number+1 && !retry.Workload.WorldDense &&
                local.Selection.ChangesFrom(repeat.Selection).Affected==1 &&
                local.ReportedContact(id)!.Orders.Single().Heading==1,
                "Failed demand consumed a change or displaced the delivery basis");
            Require(quiet.SharesAttachments(cold) && retry.SharesAttachments(cold) &&
                retry.Workload.AttachmentWrites==0,"A private order rebuilt the roster");
            var onlyFirst=capture(first);
            Invalid(()=>onlyFirst.View(1));
            var foreign=Check(onlyFirst,0);
            var switched=game.ExpectedAttachments(game.View(0));
            int dropped=admitted.Where((key,i)=>key!=0 && switched[i]==0).Count();
            Require(SameAttachments(onlyFirst,switched) && SameAttachments(cold,admitted) &&
                (dropped==0 || !onlyFirst.SharesAttachments(cold) && onlyFirst.Workload.AttachmentWrites>0),
                "A lost grant retained a hidden attachment or erased a held one");
            Require(foreign.ReportedContact(id)?.HasOwnerFacts!=true,"Private owner data crossed lenses");
            game.StageProjection(id,false,0);
            var both=capture(first|second);
            var latest=Check(both,1);
            Require(SameAttachments(both,game.ExpectedAttachments(game.View(0),game.View(1))) &&
                SameAttachments(onlyFirst,switched) && SameAttachments(cold,admitted),
                "Rejoining changed an earlier attachment or missed a new grant");
            Console.WriteLine($"attachment grants seats={seats} lost={dropped} "+
                $"switched={onlyFirst.Workload.AttachmentWrites} joined={both.Workload.AttachmentWrites}");
            Require(both.Workload.Lenses==2 && both.Workload.Ledgers==2 &&
                latest.Selection.ChangesFrom(local.Selection).Dense &&
                latest.ReportedContact(id)!.Orders.Single().Heading==0 &&
                Check(both,0).ReportedContact(id)?.HasOwnerFacts!=true &&
                SeatPacket(own).SequenceEqual(held),"Rejoining used a skipped basis or overwrote held rows");
            Require(game.Apply(1,new Directive(Maneuver.Concede)) && !game.InPlay(1),
                "Missing elimination control");
            var final=capture(second);
            Check(final,1);
            Invalid(()=>final.View(0));
            Require(final.Workload.Reports==1,"An eliminated viewer lost its final receipt");
        }

        private static void PublicationLink()
        {
            const int owner=1;
            var game=MatchFixtures.Create(RidgeCapacity.PairedSeats);
            CommitRoster(game);
            var depots=game.CapacityFixture(owner,Hull.Depot,2);
            game.StageLink(depots[^1],false);
            var publish=game.NetworkPublisher();
            Duel.WorldGeneration Cut()
            {
                var cut=publish(1<<owner);
                var report=cut.View(owner);
                var direct=game.View(owner);
                Require(SeatPacket(report).SequenceEqual(SeatPacket(direct.WithEvents(Array.Empty<BattleEvent>()))),
                    "Network study differed from direct report");
                return cut;
            }
            var pending=Cut();
            var start=pending.Workload.Projection;
            Require(start.LinkRows==depots.Length && start.LabRows==depots.Length && start.Stages==1 &&
                start.LinkChecks==1 && !pending.View(owner).NetworkActive,
                "Depots repeated the active laboratory or link scan");
            game.StageLink(depots[^1],true);
            var online=Cut();
            var active=online.Workload.Projection;
            Require(online.View(owner).NetworkActive && active.LinkRows==depots.Length &&
                active.LabRows==0 && active.Stages==1 && active.LinkChecks==1 &&
                online.Workload.LedgerDepots==0 && online.Workload.Refresh.LinkRows==depots.Length,
                "Stage, sight and ledger did not share a single owner link check per pass");
            var quiet=Cut();
            Require(quiet.View(owner).NetworkActive && quiet.Workload.Refresh.ActorVisits==0 &&
                quiet.Workload.Projection.LinkRows==0 && quiet.Workload.Projection.LabRows==0,
                "A diagnostic read or quiet cut walked an unchanged network");
            game.StageLinkLoss(depots[^1]);
            var broken=Cut();
            Require(!broken.View(owner).NetworkActive && broken.View(owner).NetworkBuilt &&
                broken.Workload.Projection.LinkRows==depots.Length && online.View(owner).NetworkActive,
                "Network link survived foundation change or expired a held report");
            Console.WriteLine($"publication link labs={start.LabRows} linkedDepots={active.LinkRows} "+
                $"refreshDepots={online.Workload.Refresh.LinkRows} quietDepots={quiet.Workload.Projection.LinkRows} "+
                $"brokenDepots={broken.Workload.Projection.LinkRows}");
        }

        private static void ShiftedPublication(int seats)
        {
            const int owner=1,observer=0;
            // The paired control is hostile. The larger roster shares
            // vision with this owner but never its private queue.
            var game=MatchFixtures.Create(seats,teamSize:seats/2,sight:true);
            Scenario.Audience(game);
            CommitRoster(game);
            int first=game.StageObservedTransfer(owner);
            int tail=game.StageShiftedRows(owner,first);
            game.StageProjection(tail,false,1);
            game.StageColdDetail(tail,7);
            var storage=new Duel.GridAllocator();
            using var lease=game.OwnActorColumns(storage);
            var read=game.LivePublisher();
            var before=read(observer);
            var exposed=before.View(observer);
            var full=before.View(RidgeWatch.All);
            var prior=full.ReportedContact(tail)!;
            var stranger=exposed.ReportedContact(tail)!;
            var bytes=SeatPacket(game.WatchReport(owner));
            var originalKeys=game.ExpectedAttachments();
            Require(before.Workload.Sources==full.Units.Length &&
                before.Workload.ForeignRows==exposed.WatchCounts.Seen &&
                !stranger.HasOwnerFacts && stranger.Orders.Length==0 && stranger.Detail.Charge==0 &&
                prior.Orders.Single().Heading==1 && prior.Detail.Charge==7 &&
                prior.SharesPresentation(stranger) && prior!=stranger,
                "Cold publication duplicated a template or exposed an owner payload");
            game.StageObservedTransfer(owner,first);
            var after=read(observer);
            var filtered=after.View(observer);
            var whole=after.View(RidgeWatch.All);
            var work=after.Workload;
            var shiftedKeys=game.ExpectedAttachments();
            Require(!SameAttachments(after,originalKeys) && SameAttachments(after,shiftedKeys) &&
                !after.SharesAttachments(before) && work.AttachmentWrites>0 &&
                work.AttachmentWrites<=work.ActorWrites,
                "A recycled ID kept an old attachment or rewrote untouched pages");
            Require(work.WorldDense && work.Rematched==Duel.PublicationWidth &&
                work.ShiftedOwners==Duel.PublicationWidth-1 &&
                work.Normalizations==work.OwnerReuses+work.OwnerRows &&
                work.RankProbes==Duel.PublicationWidth+1 && work.Sources==1 && work.ForeignRows==1 &&
                whole.ReportedContact(tail)==prior && filtered.ReportedContact(tail)==stranger &&
                filtered.ReportedContact(first)!=exposed.ReportedContact(first) &&
                !filtered.ReportedContact(first)!.SameSighting(exposed.ReportedContact(first)) &&
                !whole.ReportedContact(first)!.SharesPresentation(full.ReportedContact(first)!) &&
                SeatPacket(filtered).SequenceEqual(SeatPacket(game.WatchReport(observer))),
                "Rank shift rebuilt surviving sources or reused a recycled actor");
            // A nonempty private detail survives a pure pose change and
            // an in-place queue edit. Neither may pin it on a foreign row.
            game.StageProjection(tail,true,prior.Heading==0 ? 1 : 0);
            var sparse=read(observer);
            var moved=sparse.View(RidgeWatch.All).ReportedContact(tail)!;
            Require(sparse.Workload.MappedRows==1 && sparse.Workload.InvertedRows==0 &&
                sparse.Workload.ColumnRows==1,"A displaced worker missed sparse pose publication");
            game.StageProjection(tail,false,0);
            var queued=read(observer);
            var revised=queued.View(owner).ReportedContact(tail)!;
            Require(prior!=moved && moved!=revised && moved.SharesDetail(prior) && revised.SharesDetail(moved) &&
                prior.Orders.Single().Heading==1 && revised.Orders.Single().Heading==0 &&
                revised.Detail.Charge==7 && queued.View(observer).ReportedContact(tail)!.Detail.Charge==0 &&
                SeatPacket(queued.View(owner)).SequenceEqual(SeatPacket(game.WatchReport(owner))),
                "A private detail changed, escaped or was repinned during a pose or order edit");
            game.CheckPublicationColumns(queued.View(RidgeWatch.All));
            // The later pose write must not clear the private dirty bit.
            var peer=whole.Units.First(c=>c.Seat==owner && c.Id!=tail && c.Kind==Hull.Worker);
            game.StageColdDetail(peer.Id,peer.Detail.Charge+1);
            game.StagePackedChanges(tail);
            var dense=read(observer);
            var packed=dense.View(RidgeWatch.All);
            var delayed=SeatPacket(game.WatchReport(owner));
            Require(dense.SharesAttachments(after) && queued.SharesAttachments(after) &&
                queued.Workload.KnownRows==1 && dense.Workload.AttachmentWrites==0,
                "A displaced private edit remapped a known row or replaced stable identities");
            Require(dense.Workload.InvertedRows>1 && dense.Workload.MappedRows==1 &&
                dense.Workload.ColumnRows>0 && packed.ReportedContact(tail)==revised &&
                packed.ReportedContact(peer.Id)!.Detail.Charge==peer.Detail.Charge+1 &&
                SeatPacket(dense.View(observer)).SequenceEqual(SeatPacket(game.WatchReport(observer))),
                "A packed publication visited the clean worker or lost a changed row");
            SameFullRows(packed,game.WatchReport(RidgeWatch.All));
            game.StageObservedTransfer(observer,tail);
            var changed=read(observer);
            var incoming=changed.View(observer).ReportedContact(tail)!;
            var transferredKeys=game.ExpectedAttachments();
            var outgoing=changed.View(owner).ReportedContact(tail)!;
            Require(incoming.HasOwnerFacts && incoming.Orders.Length==0 &&
                !incoming.SharesPresentation(prior) && !outgoing.HasOwnerFacts && outgoing.Orders.Length==0 &&
                SeatPacket(before.View(owner)).SequenceEqual(bytes) && before.View(owner).ReportedContact(tail)==prior &&
                SeatPacket(changed.View(owner)).SequenceEqual(SeatPacket(game.WatchReport(owner))) &&
                SeatPacket(changed.View(observer)).SequenceEqual(SeatPacket(game.WatchReport(observer))),
                "An inactive reader saw the successor or the successor inherited a private queue");
            // First demand after both a grant transfer and retirement of
            // the exact offset allocator backing the publication writer.
            lease.Dispose();
            Require(SameAttachments(before,originalKeys) && SameAttachments(dense,shiftedKeys) &&
                SameAttachments(changed,transferredKeys) && !SameAttachments(changed,shiftedKeys),
                "Retirement or a later transfer changed the retained attachment directory");
            Require(storage.Issued>0 && storage.Live==0 && SeatPacket(dense.View(owner)).SequenceEqual(delayed) &&
                dense.View(owner).ReportedContact(tail)!.Orders.Single().Heading==0,
                "Delayed publication kept a live column or followed a replacement");
            Console.WriteLine($"roster shift seats={seats} total={work.Normalizations} captured={work.OwnerRows} "+
                $"reused={work.OwnerReuses} shifted={work.ShiftedOwners}");
            Console.WriteLine($"projection seats={seats} rankProbes={work.RankProbes} rematched={work.Rematched} "+
                $"sources={work.Sources} stamped={work.ForeignRows} previousReads={work.PriorLookups}");
        }

        private static void PublicationCosts(int seats)
        {
            var game=MatchFixtures.Create(seats,teamSize:seats/2,sight:true);
            Scenario.Audience(game);
            CommitRoster(game);
            int id=game.StageObservedTransfer(1);
            var single=game.LivePublisher();
            Duel.WorldGeneration capture() => single(1);
            DuelView Read(Duel.WorldGeneration generation,string label)
            {
                Require(generation.Workload.Reports==0,"Premature complete projection");
                var report=generation.View(1);
                Require(report==generation.View(1) && generation.Workload.Reports==1 &&
                    SeatPacket(report).SequenceEqual(SeatPacket(game.WatchReport(1))),
                    "Repeated demand or sparse projection diverged");
                var w=generation.Workload;
                Console.WriteLine($"publication seats={seats} {label} reports={w.Reports} visits={w.ActorVisits} "+
                    $"world={w.WorldVisits} normalized={w.Normalizations} aggregate={w.AggregateVisits} "+
                    $"sources={w.Sources} stamped={w.ForeignRows} rematched={w.Rematched} rankProbes={w.RankProbes} "+
                    $"previousReads={w.PriorLookups} worldDense={w.WorldDense} reviewPages={w.ReviewPages} ownerRows={w.OwnerRows} "+
                    $"origins={w.OriginRefreshes} inserts={w.BucketInsertions} gridSites={w.GridSites} "+
                    $"ledgerDepots={w.LedgerDepots} specialSites={w.SpecialSites} gridRequests={w.GridRequests} "+
                    $"linkRows={w.Projection.LinkRows} labRows={w.Projection.LabRows} groupRows={w.Projection.GroupRows} "+
                    $"emitterRows={w.Projection.Emitters} rangeTests={w.Projection.RangeTests} knownReads={w.Projection.KnownReads} "+
                    $"signalRows={w.Projection.SignalRows} signalPoints={w.Projection.SignalPoints} openingChecks={w.Projection.OpeningChecks} "+
                    $"refreshLinks={w.Refresh.LinkRows} refreshGroups={w.Refresh.GroupRows} refreshEmitters={w.Refresh.Emitters} "+
                    $"refreshSignalRows={w.Refresh.SignalRows} refreshSignalPoints={w.Refresh.SignalPoints} refreshRanges={w.Refresh.RangeTests} "+
                    $"refreshCandidates={w.Refresh.Candidates} refreshProbes={w.Refresh.Probes} "+
                    $"hintCandidates={w.Refresh.HintRows} hintTests={w.Refresh.HintTests} "+
                    $"clinicPlans={w.ClinicPlans} roomChecks={w.Rooms} guestChecks={w.GuestChecks} "+
                    $"hosts={w.HostRows} residents={w.ResidentRows} builders={w.BuilderRows} "+
                    $"cuePages={w.CuePages} cueBytes={w.CueBytes} switchInputBytes={w.SwitchBytes} "+
                    $"deferred={w.Deferred} switchRows={w.SwitchRows} switchTests={w.SwitchTests} "+
                    $"mapRows={w.MapRows} observerCandidates={w.ObserverCandidates} observerProbes={w.ObserverProbes} "+
                    $"lenses={w.Lenses} ledgers={w.Ledgers} surveys={w.Surveys} gridLoadSlots={w.LoadSlots} "+
                    $"sightScratchBytes={w.SightScratchBytes} deltaScratchBytes={w.DeltaScratchBytes} "+
                    $"knowledge={w.KnowledgeVisits} disclosure={w.DisclosureVisits} "+
                    $"selection={w.SelectionVisits} visibilityTests={w.VisibilityTests} assemblyChecks={w.AssemblyChecks} "+
                    $"actorPages={w.ActorPages} markPages={w.KnowledgePages} selectionPages={w.SelectionPages} "+
                    $"pageBytes={w.PageBytes} scratchBytes={w.ScratchBytes} dense={w.Dense}");
                Require(w.GridSites==game.PublicationSites && w.GridSites>0 &&
                    w.Lenses==1 && w.Surveys==1 && w.Ledgers==seats &&
                    w.Deferred==0 && w.SwitchRows==0 && w.SwitchTests==0 &&
                    w.DisclosureVisits==0 && w.SwitchBytes>0 &&
                    (label!="quiet" || w.CuePages==0 && w.CueBytes==0) &&
                    w.ObserverCandidates>=w.ObserverProbes && w.ObserverProbes>0 &&
                    w.SightScratchBytes>0 && w.DeltaScratchBytes>0 && w.MapRows>0,
                    "Missing site, map, scratch or origin probe work");
                return report;
            }

            var cold=capture();
            var baseline=Read(cold,"cold");
            Require(cold.Workload.OriginRefreshes==game.ActorMembership.Field &&
                cold.Workload.BucketInsertions==game.ActorMembership.Field &&
                cold.Workload.WorldDense && cold.Workload.WorldVisits==game.ActorMembership.Field &&
                cold.Workload.Normalizations==cold.Workload.WorldVisits &&
                cold.Workload.Sources==cold.Workload.Normalizations &&
                cold.Workload.ForeignRows==baseline.WatchCounts.Seen &&
                cold.Workload.Dense==1 && cold.Workload.SelectionVisits==baseline.Units.Length &&
                cold.Workload.Pages>0 && cold.Workload.PageBytes>0,"Missing cold projection work");
            var checkpoint=game.SaveState();
            game.CheckPublicationRanges();
            var quiet=capture();
            var steady=Read(quiet,"quiet");
            Require(!quiet.Workload.WorldDense && quiet.Workload.WorldVisits==0 &&
                quiet.Workload.Normalizations==0 && quiet.Workload.AggregateVisits==0 &&
                quiet.Workload.Sources==0 && quiet.Workload.ForeignRows==0 &&
                quiet.Workload.Dense==0 && quiet.Workload.SelectionVisits==0 &&
                quiet.Workload.DisclosureVisits==0 && quiet.Workload.VisibilityTests==0 &&
                quiet.Workload.Pages==0 && quiet.Workload.PageBytes==0 && quiet.Workload.ScratchBytes==0 &&
                steady.ReportedContact(id)==baseline.ReportedContact(id),
                "Unchanged cut rebuilt membership, pages or contacts");
            // Same stream, same generation inputs. A direct diagnostic used
            // to replace the writer's origin buckets with a one-seat grid.
            long diagnostic=game.DiagnosticOrigins;
            var afterRead=capture();
            afterRead.View(1);
            var afterQuiet=capture();
            afterQuiet.View(1);
            var a=afterRead.Workload;
            var b=afterQuiet.Workload;
            Require(diagnostic>0 && diagnostic==game.DiagnosticOrigins &&
                a.OriginRefreshes==0 && a.BucketInsertions==0 && a.ActorVisits>0 &&
                a.ActorVisits==b.ActorVisits && a.OriginRefreshes==b.OriginRefreshes &&
                a.BucketInsertions==b.BucketInsertions && a.GridSites==b.GridSites &&
                a.ObserverCandidates==b.ObserverCandidates && a.ObserverProbes==b.ObserverProbes &&
                a.VisibilityTests==b.VisibilityTests && a.SightScratchBytes==b.SightScratchBytes &&
                a.Surveys==b.Surveys && a.PageBytes==b.PageBytes,
                "Diagnostic visibility work interfered with the next identical publication");
            // Deliberate same-cut change and reversion. A private write
            // between two pose edits must defeat reuse even after rollback.
            var subject=steady.Units.First(c=>c.Seat==1 && c.Kind==Hull.Worker);
            game.StageRevertedPosition(subject.Id);
            var reverted=capture();
            Require(reverted.View(1).ReportedContact(subject.Id)==subject && reverted.Workload.OwnerReuses==1 &&
                reverted.Workload.Sources==0,"reverted pose replaced its owner input");
            game.StageColdDetail(subject.Id,subject.Detail.Charge+1);
            game.StageRevertedPosition(subject.Id);
            var edited=capture();
            Require(edited.View(1).ReportedContact(subject.Id)!.Detail.Charge==subject.Detail.Charge+1 &&
                edited.Workload.OwnerReuses==0 && SeatPacket(edited.View(1)).SequenceEqual(SeatPacket(game.WatchReport(1))),
                "reverted pose hid a private change");
            var before=steady.ReportedContact(id)!;
            game.StageProjection(id,true,before.Heading==0 ? 1 : 0);
            var local=capture();
            var moved=Read(local,"local");
            Require(local.Workload.OriginRefreshes<cold.Workload.OriginRefreshes &&
                local.Workload.BucketInsertions==0 && !local.Workload.WorldDense &&
                local.Workload.Normalizations>0 && local.Workload.Sources==1 && local.Workload.ForeignRows==0 &&
                local.Workload.WorldVisits<cold.Workload.WorldVisits &&
                local.Workload.Dense==0 && local.Workload.SelectionVisits==1 &&
                local.Workload.ActorPages==1 && local.Workload.SelectionPages==1 &&
                moved.ReportedContact(id)!.Heading!=before.Heading &&
                local.Workload.ScratchBytes<cold.Workload.ScratchBytes,
                "Single-row change did not stay viewer-local");
            game.StageDensePresentation();
            var dense=capture();
            var changed=Read(dense,"dense");
            Require(dense.Workload.BucketInsertions==0 &&
                dense.Workload.Normalizations==game.ActorMembership.Field &&
                dense.Workload.Sources==dense.Workload.Normalizations &&
                dense.Workload.ForeignRows==changed.WatchCounts.Seen &&
                dense.Workload.Dense==1 && dense.Workload.SelectionVisits==changed.Units.Length &&
                dense.Workload.ActorPages>0 && dense.Workload.SelectionPages>0 &&
                changed.ReportedContact(id)!.Health!=moved.ReportedContact(id)!.Health,
                "Dense activation reused stale rows");

            // Deliberately change only the firing reference, outside the
            // shared public body. The next seat must still filter that ID.
            var full=dense.View(RidgeWatch.All);
            var shooter=full.Units.First(c=>c.Seat==1 && c.Kind==Hull.Patrol);
            int target=shooter.FiringAt>0 ? -1 : full.Units.First(c=>c.Seat!=1).Id;
            game.StageFiringTarget(shooter.Id,target);
            var firing=capture();
            var aim=firing.View(RidgeWatch.All).ReportedContact(shooter.Id)!;
            Require(aim!=shooter && aim.FiringAt==target && shooter.FiringAt!=target &&
                aim.SharesPresentation(shooter) && aim.SharesPrivate(shooter) && firing.Workload.OwnerReuses==1 &&
                SeatPacket(firing.View(1)).SequenceEqual(SeatPacket(game.WatchReport(1))),
                "firing change retained a stale target or bypassed owner redaction");

            // A different world can have the same row numbers and counters.
            // Even an incorrectly handed-off predecessor cannot cross it.
            var restored=Duel.RestoreState(checkpoint,game.Scale);
            Scenario.Audience(restored);
            var recovered=new Duel.WorldGeneration(restored,dense,false);
            Require(recovered.Number==1 && recovered.Workload.WorldDense &&
                recovered.Workload.Normalizations==restored.ActorMembership.Field &&
                SeatPacket(recovered.View(1)).SequenceEqual(SeatPacket(restored.WatchReport(1))),
                "A restored authority inherited a foreign generation");
            var writer=game.WatchPublisher(false);
            var anchor=writer();
            var worker=anchor.View(1).Units.First(c=>c.Seat==1 && c.Kind==Hull.Worker);
            var held=SeatPacket(anchor.View(1));
            int charge=worker.Detail.Charge+1;
            game.StageColdDetail(worker.Id,charge);
            bool rejected=false;
            try
            {
                game.CheckedCut(writer,(seat,_)=>
                {
                    if(seat==1) throw new InvalidOperationException("cut interrupted");
                });
            }
            catch(InvalidOperationException e) when(e.Message=="cut interrupted") { rejected=true; }
            var retry=writer();
            Require(rejected && retry.Number==anchor.Number+1 && !retry.Workload.WorldDense &&
                retry.View(1).ReportedContact(worker.Id)!.Detail.Charge==charge &&
                SeatPacket(anchor.View(1)).SequenceEqual(held),
                "An aborted cut lost a cold edit or modified a held reader");
            game.StageColdDetail(worker.Id,charge+1);
            var intervening=capture();
            var delayed=writer();
            Require(delayed.Workload.WorldDense && delayed.Workload.Normalizations==game.ActorMembership.Field &&
                delayed.View(1).ReportedContact(worker.Id)!.Detail.Charge==charge+1 &&
                SeatPacket(delayed.View(1)).SequenceEqual(SeatPacket(intervening.View(1))),
                "A lagging publisher silently dropped a consumed edit");
            game.ReplaceHeldOrders(worker.Id,writer);
            Order(game,1,Maneuver.Duty,worker.Id,(int)Duty.Alloy);
            var commanded=writer();
            Require(commanded.View(1).ReportedContact(worker.Id)!.Duty==Duty.Alloy &&
                SeatPacket(commanded.View(1)).SequenceEqual(SeatPacket(game.WatchReport(1))),
                "An accepted command left a stale private report");

            int rival=seats==RidgeCapacity.PairedSeats ? 0 : seats/2;
            int jammer=game.StageObservedTransfer(rival);
            var clear=writer();
            Require(clear.Workload.WorldDense && clear.View(1).ReportedContact(id)!.JammerId==0,
                "Unexpected preexisting interference");
            Order(game,rival,Maneuver.Signal,jammer,1);
            var signal=writer();
            var source=signal.Workload.Projection;
            Require(clear.Workload.Projection.RangeTests==0 && source.Emitters==1 && source.RangeTests==1 &&
                source.KnownReads==1 && source.OpeningChecks==0,
                "An authorized jammer missed the range or committed selection check");
            Require(!signal.Workload.WorldDense && signal.View(1).ReportedContact(id)!.JammerId==jammer &&
                clear.View(1).ReportedContact(id)!.JammerId==0,
                "A remote emitter did not update the stationary scout");
            for(int seat=0;seat<seats;seat++)
            {
                var view=signal.View(seat);
                Require(PrivateRows(view) && SeatPacket(view).SequenceEqual(SeatPacket(game.WatchReport(seat))),
                    "Private facts or authorization diverged after a remote signal");
            }
            SameFullRows(signal.View(RidgeWatch.All),game.WatchReport(RidgeWatch.All));
            if(seats!=RidgeCapacity.PairedSeats) return;
            var field=game.StageSignalField(id,jammer);
            var diagnosticFull=game.WatchReport(RidgeWatch.All);
            var indexed=writer();
            SameFullRows(indexed.View(RidgeWatch.All),diagnosticFull);
            var meters=indexed.Workload;
            var query=meters.Projection;
            Require(indexed.View(1).ReportedContact(id)!.JammerId==field.First &&
                SeatPacket(indexed.View(1)).SequenceEqual(SeatPacket(game.WatchReport(1))) &&
                query.SignalRows+meters.Refresh.SignalRows==field.Team &&
                query.SignalPoints+meters.Refresh.SignalPoints==field.Count &&
                query.RangeTests>=2 && query.KnownReads==1 &&
                signal.View(1).ReportedContact(id)!.JammerId==jammer,
                "Emitter list rebuild, point index or ordered candidate traversal escaped accounting");
            var stable=writer();
            Require(stable.Workload.Projection.SignalRows==0 && stable.Workload.Projection.SignalPoints==0 &&
                stable.Workload.Projection.RangeTests==0 && stable.Workload.Refresh.ActorVisits==0,
                "Unchanged emitters were rescanned");
            Console.WriteLine($"publication jammers list={query.SignalRows+meters.Refresh.SignalRows} "+
                $"points={query.SignalPoints+meters.Refresh.SignalPoints} candidates={query.Emitters} "+
                $"ranges={query.RangeTests} known={query.KnownReads} quiet={stable.Workload.Projection.RangeTests}");
        }

        // Change each byte independently. Structural value equality is the
        // oracle for padding, independent of this runtime's layout or ABI.
        private static void QueueIdentity<T>(Func<T[],Contact> create) where T:unmanaged
        {
            var baseline=new T[1];
            var prior=create(baseline);
            prior.Close();
            int length=System.Runtime.InteropServices.MemoryMarshal.AsBytes(baseline.AsSpan()).Length;
            for(int i=0;i<length;i++)
            {
                var candidate=new T[1];
                System.Runtime.InteropServices.MemoryMarshal.AsBytes(candidate.AsSpan())[i]=1;
                bool equivalent=baseline[0].Equals(candidate[0]);
                Require(ReferenceEquals(create(candidate).Seal(prior),prior)==equivalent,
                    $"Queue identity misclassified {typeof(T).Name} byte {i}");
            }
        }

        // Deliberate value controls. Every logical detail byte must survive
        // pinning, including data absent from ordinary movement recordings.
        private static void DetailIdentity()
        {
            var blank=new Contact();
            blank.Close();
            var detail=new FieldDetail[1];
            var bytes=System.Runtime.InteropServices.MemoryMarshal.AsBytes(detail.AsSpan());
            for(int i=0;i<bytes.Length;i++)
            {
                bytes[i]=1;
                var held=blank.Fork();
                held.Detail=detail[0];
                held.Close();
                var edit=held.Fork();
                edit.Detail=detail[0];
                Require(edit.SharesDetail(held) && held.Detail.Equals(detail[0]) &&
                    held.SharesDetail(blank)==detail[0].Equals(default(FieldDetail)),
                    $"Incomplete field pin at byte {i}");
                edit.Detail=default;
                Require(edit.SharesDetail(blank) && held.Detail.Equals(detail[0]),
                    $"Field edit reached a retained reader at byte {i}");
                bytes[i]=0;
            }
        }

        // Staged public values isolate the identity fence used by sparse
        // selections. A moved pose may share its actor's stable body, never
        // the prior presentation, even after a reversal or a competing cut.
        private static void MotionIdentity()
        {
            var start=new Contact.Presentation
            {
                Shape=new Contact.Appearance { Id=1,Seat=0,Kind=Hull.Worker,Health=5,Maximum=8 },
                Pose=new Contact.Motion { X=6,Y=7,FaceX=9,FaceY=10 }
            };
            var poses=new Contact.PoseVersion.Stream();
            Contact Owner(Contact.Presentation data,Contact? basis=null,Contact.PoseVersion? stamp=null)
            {
                var row=Contact.Observe(RidgeScale.Default,data,-1,-1,default,basis,true,stamp??poses.Next());
                row=row.ForOwner(default,Contact.OwnerValues.Empty,null,default,default,basis,null);
                row.Close();
                return row;
            }
            var initial=Owner(start);
            var witness=initial.Foreign(initial.Visible,null,1,2,3);
            Require(!witness.HasAssignment && witness.TargetX==initial.X && witness.TargetY==initial.Y,
                "Public pose retained private assignment data");
            witness.Close();
            void Probe(Contact.Presentation next)
            {
                var held=initial.WithPresentation(next,-1,poses.Next());
                var another=Owner(next,initial);
                var cut=poses.Next();
                Contact Update(Contact from,Contact.Presentation data) =>
                    from.WithPose(data.Pose,data.Shape.Heading,data.Shape.Health,data.Shape.Maximum,-1,cut);
                var direct=Update(initial,next);
                var reversed=Update(direct,start);
                Require(direct.SharesBody(initial) && !direct.SharesPresentation(initial) &&
                    Update(direct,next)==direct && !reversed.SharesBody(initial) &&
                    !reversed.SharesPresentation(initial),"A same-cut reversal reused a stale pose");
                SameFullRow(direct,held);
                SameFullRow(reversed,initial);
                var restored=held.WithPresentation(start,-1,poses.Next());
                var foreign=held.Foreign(held.Visible,witness,1,2,3);
                foreign.Close();
                Require(held.SharesAssignment(initial) && another.SharesAssignment(initial) &&
                    held.SharesBody(initial) && another.SharesBody(held) &&
                    !held.SharesPresentation(initial) && !another.SharesPresentation(held) &&
                    !restored.SharesPresentation(initial) && restored.SharesBody(initial) &&
                    held.WithPresentation(next,-1,poses.Next())==held &&
                    foreign!=witness && foreign.SharesPresentation(held) && !foreign.HasOwnerFacts &&
                    foreign.X==next.Pose.X && foreign.Y==next.Pose.Y &&
                    foreign.FaceX==next.Pose.FaceX && foreign.FaceY==next.Pose.FaceY,
                    "An old, independent or reversed pose shared presentation identity");
                SameFullRow(held,another);
                SameFullRow(initial,restored);
            }
            var value=start; value.Pose.X++; Probe(value);
            value=start; value.Pose.Y++; Probe(value);
            value=start; value.Pose.FaceX++; Probe(value);
            value=start; value.Pose.FaceY++; Probe(value);
            value=start; value.Shape.Health--;
            var wounded=Owner(value,initial);
            var changed=initial.WithPose(value.Pose,value.Shape.Heading,value.Shape.Health,
                value.Shape.Maximum,-1,poses.Next());
            SameFullRow(wounded,changed);
            try
            {
                witness.WithPose(start.Pose,start.Shape.Heading,start.Shape.Health,start.Shape.Maximum,
                    -1,poses.Next());
                throw new Exception("A foreign row became an owner pose");
            }
            catch(InvalidOperationException e) when(e.Message=="Invalid owner presentation basis.") { }
            Require(!initial.SharesBody(wounded) && wounded.Health==4 && initial.Health==5 &&
                !initial.SharesBody(Owner(start)),"A changed or reattached row kept its predecessor's body");
            var edit=initial.Fork();
            edit.FaceX++;
            Require(!edit.SharesBody(initial) && initial.FaceX==9 && edit.FaceX==10 && witness.FaceX==9,
                "A writable pose changed a retained observation");
            var scale=RidgeScale.Default;
            var resized=scale.With(new RidgeScaleEdit("CU-Base",width:scale.Get("CU-Base").Width+2));
            var scaled=initial.Fork();
            scaled.Scale=resized;
            var detached=new Contact(resized);
            Require(initial.Scale==scale && witness.Scale==scale && scaled.Scale==resized &&
                detached.Scale==resized && scaled.Id==initial.Id && !scaled.SharesBody(initial),
                "A scale edit crossed the public presentation fence");
            RequireReadOnly(()=>initial.Scale=resized);
            RequireReadOnly(()=>initial.X++);
            RequireReadOnly(()=>witness.FaceY++);

            // Two independent cuts of a common body may end at identical
            // coordinates. An exhausted issuer must never recycle the old
            // identity, including after an unchanged cut on the new origin.
            var rolling=new Contact.PoseVersion.Stream(Contact.PoseVersion.Last-2);
            var born=Owner(start,stamp:rolling.Next());
            var moved=start;
            moved.Pose.X++;
            var edge=born.WithPresentation(moved,-1,rolling.Next());
            var wrapped=rolling.Next();
            var quiet=edge.WithPresentation(moved,-1,wrapped);
            var resumed=quiet.WithPresentation(start,-1,wrapped);
            Require(edge.SharesBody(born) && edge==quiet && !resumed.SharesBody(edge) &&
                !resumed.SharesPresentation(born) && resumed.SharesAssignment(born) &&
                resumed.WithPresentation(moved,-1,rolling.Next()).SharesBody(resumed),
                "A wrapped pose reused a stale body or lost its assignment");
            SameFullRow(resumed,born);
            var alternatives=new Contact[Duel.PublicationWidth];
            Parallel.For(0,alternatives.Length,i=>
                alternatives[i]=initial.WithPresentation(moved,i,poses.Next()));
            for(int i=0;i<alternatives.Length;i++)
            {
                Require(alternatives[i].SharesBody(initial) && alternatives[i].FiringAt==i,
                    "A competing pose reused a different shot");
                for(int j=0;j<i;j++) Require(!alternatives[i].SharesPresentation(alternatives[j]),
                    "Independent publications reused a pose identity");
            }
            bool denied=false;
            try { _=new Contact.PoseVersion.Stream(Contact.PoseVersion.Last+1); }
            catch(ArgumentOutOfRangeException) { denied=true; }
            Require(denied,"A pose ordinal overlapped a writer flag");

            // Count bytes, never elapsed time. Reuse the cut and prewarm
            // the allocator so only the newly published values contribute.
            static long Bytes(Func<Contact> create)
            {
                var rows=new Contact[Duel.PublicationWidth];
                GC.KeepAlive(create());
                using var meter=RidgePreparation.Allocations.Begin();
                for(int i=0;i<rows.Length;i++) rows[i]=create();
                var sample=meter.Split();
                GC.KeepAlive(rows);
                Require(sample.Producer>0 && sample.Nested==0 && sample.Producer%rows.Length==0,
                    "Missing or inconsistent managed contact allocation sample");
                return sample.Producer/rows.Length;
            }
            var emission=poses.Next();
            long shell=Bytes(()=>new Contact());
            long both=Bytes(()=>new Contact { X=1 });
            long owner=Bytes(()=>new Contact { AttackId=1 });
            long moving=Bytes(()=>initial.WithPose(moved.Pose,moved.Shape.Heading,moved.Shape.Health,
                moved.Shape.Maximum,-1,emission));
            Require(moving==shell && both>shell && owner>shell,"Movement rebuilt a body or owner payload");
            Console.WriteLine($"pose memory shell={shell} both={both} owner={owner} moving={moving} competing={alternatives.Length}");
        }

        // Staged value controls for the optional contact fields. These marks
        // belong to one sighting, and only the owner may retain a paid job.
        // Exercise each stale-input case even if a replay has no assemblies.
        private static void AnnotationIdentity()
        {
            var blank=new Contact { Id=1,Kind=Hull.Worker,Jobs=Array.Empty<Job>() };
            blank.Close();
            Require(!blank.HasAnnotation,"Blank contact allocated optional data");
            RequireReadOnly(()=>blank.Pad=-1);
            RequireReadOnly(()=>blank.Sighting=0);
            RequireReadOnly(()=>blank.PlannedHeading=0);
            RequireReadOnly(()=>blank.Detail=default);
            RequireReadOnly(()=>blank.Jobs=Array.Empty<Job>());
            var mark=new Contact.Exposure
            {
                Pad=-1,Bay=1,Fabricated=2,PlannedX=3,PlannedY=4,PlannedHeading=5,
                Detail=new FieldDetail { SurveyY=6 }
            };
            var held=blank.Foreign(mark,null,7,8,9);
            held.Close();
            var moved=blank.Fork();
            moved.X++;
            moved.Close();
            var fresh=moved.Foreign(mark,held,7,8,9);
            fresh.Close();
            Require(fresh!=held && fresh.HasAnnotation && fresh.SharesAnnotation(held) &&
                held.X!=fresh.X,"Continuous sighting copied or changed a held pose");

            void Reject(Contact.Exposure input,long serial=7,int since=8,int after=9)
            {
                var row=moved.Foreign(input,held,serial,since,after);
                row.Close();
                Require(!row.SharesAnnotation(held) && row.Sighting==serial &&
                    row.SeenFrom==since && row.SeenAfter==after && row.Pad==input.Pad && row.Bay==input.Bay &&
                    row.Fabricated==input.Fabricated && row.PlannedX==input.PlannedX &&
                    row.PlannedY==input.PlannedY && row.PlannedHeading==input.PlannedHeading &&
                    row.Detail.Equals(input.Detail),"Stale annotation crossed an edit");
            }
            Reject(mark,serial:10); Reject(mark,since:10); Reject(mark,after:10);
            var changed=mark; changed.Bay=0; Reject(changed);
            changed=mark; changed.Pad=0; Reject(changed);
            changed=mark; changed.Fabricated=0; Reject(changed);
            changed=mark; changed.PlannedX=0; Reject(changed);
            changed=mark; changed.PlannedY=0; Reject(changed);
            changed=mark; changed.PlannedHeading=0; Reject(changed);
            changed=mark; changed.Detail=default; Reject(changed);
            var cleared=new Contact.Exposure { Pad=-1 };
            var pad=moved.Foreign(default,held,0,0,0);
            pad.Close();
            var edited=pad.Fork();
            edited.Pad++;
            Require(pad.Pad==0 && edited.Pad==1 && !moved.Foreign(cleared,pad,0,0,0).HasAnnotation,
                "Pad zero was lost, copied across a writer or retained after clearing");

            var seen=moved.Foreign(cleared,pad,7,8,9);
            seen.Close();
            var placement=seen.Fork();
            placement.Detail=mark.Detail;
            placement.Jobs=new[] { new Job { Id=3 } };
            var basis=placement.Fork();
            placement.Pad=0;
            placement.Close();
            Require(!seen.HasSite && !basis.HasSite && placement.HasSite && placement.Pad==0 &&
                placement.Detail.Equals(mark.Detail) && placement.SameSighting(seen) &&
                placement.Jobs.Single().Id==3 && basis.Pad==-1 && basis.Jobs.Single().Id==3,
                "Adding a construction pad lost a sighting, job or field operation");

            var jobs=new Contact.InspectionRows<Job>(new Job { Id=1 });
            var paid=blank.ForOwner(mark,Contact.OwnerValues.Empty,null,default,jobs,null,null);
            paid.Close();
            var other=new Contact.InspectionRows<Job>(new Job { Id=2 });
            var next=moved.ForOwner(mark,Contact.OwnerValues.Empty,null,default,other,paid,null);
            next.Close();
            var observer=next.Foreign(mark,paid,7,8,9);
            observer.Close();
            Require(paid.JobInputs.Pending && next.JobInputs.Pending && !paid.SharesAnnotation(next) &&
                observer.Jobs.Length==0 && !observer.HasOwnerFacts,"Job retained outside its grant");
            Parallel.For(0,8,i=>
            {
                var edit=paid.Fork();
                edit.Jobs=Array.Empty<Job>();
                edit.PlannedX=i;
                Require(edit.Jobs.Length==0 && edit.PlannedX==i && paid.Jobs.Single().Id==1 &&
                    paid.PlannedX==mark.PlannedX && next.Jobs.Single().Id==2,"Fork changed retained data");
            });
            var writer=held.Fork();
            writer.SeenAfter++;
            var snapshot=writer.Fork();
            writer.Sighting++;
            snapshot.Bay=0;
            Require(writer.Bay==1 && snapshot.Sighting==7 && snapshot.SeenAfter==10 &&
                held.SeenAfter==9 && held.Bay==1,"Writable annotations escaped a fork");
        }

        // Staged report rows isolate home readiness, rank replacement and
        // the removed suffix. Deployment and head counts are independent
        // of pose, but must move with the seat and role.
        private static void SelectionHomes()
        {
            static Contact Home(int id,int seat,int health=1,int build=0) =>
                new Contact { Id=id,Seat=seat,Kind=Hull.Base,Health=health,BuildTicks=build };
            var rows=new[]{Home(1,0),Home(2,0),Home(3,1),new Contact { Id=4,Kind=Hull.Worker },
                new Contact { Id=5,Seat=1,Kind=Hull.Patrol }};
            var first=new DuelView.ContactRows(null,rows,rows.Length,0);
            var changes=new[]{Home(1,0,build:1),Home(3,1,health:0)};
            var cut=new DuelView.ContactRows(first,changes,rows.Length,0,new[]{0,2},changes.Length);
            var tally=cut.Counts(0,true);
            Require(tally.Owner.Home(cut)==cut[1] && tally.Second.Home(cut)==null &&
                tally.Owner.Total==(0,1,2) && tally.Second.Total==(1,0,0),
                "Readiness change retained a dead or unfinished headquarters");
            var replacement=new[]{Home(1,0),Home(6,0),Home(3,1),new Contact { Id=4,Seat=1,Kind=Hull.Worker }};
            var restored=new DuelView.ContactRows(cut,replacement,replacement.Length,0);
            tally=restored.Counts(0,true);
            Require(tally.Owner.Home(restored)==restored[0] && tally.Second.Home(restored)==restored[2] &&
                tally.Owner.Total==(0,0,2) && tally.Second.Total==(0,1,0) &&
                first.Counts(0,true).Second.Home(first)==first[2] && cut.Counts(0,true).Owner.Home(cut)==cut[1],
                "Replacement or removed suffix corrupted a current or retained Watch tally");
            long updates=WatchTally.DiagnosticUpdates;
            var last=new DuelView.ContactRows(restored,new[]{Home(7,0),restored[1],restored[2],restored[3]},restored.Count,0);
            Require(last.Counts(0,true).Owner.Home(last)==last[0] && last[0].Id==7 &&
                last.ChangesFrom(restored).Affected==1 && WatchTally.DiagnosticUpdates==updates,
                "Equivalent replacement lost the new home or rewrote its contribution");
        }

        private static void SelectionRanges()
        {
            const int page=sizeof(ulong)*8, count=2*page+3;
            Contact Entry(int i,int heading=0) => new Contact { Id=i+1, Kind=Hull.Worker, Heading=heading };
            var rows=Enumerable.Range(0,count).Select(i=>Entry(i)).ToArray();
            var first=new DuelView.ContactRows(null,rows,count,0);
            int[] positions={0,page-1,page,page*2+1};
            var edits=positions.Select(i=>Entry(i,1)).ToArray();
            long updates=WatchTally.DiagnosticUpdates;
            var next=new DuelView.ContactRows(first,edits,count,0,positions,positions.Length);
            Require(WatchTally.DiagnosticUpdates==updates && next.Counts(0,true).Owner.Total.Workers==count,
                "A pose change rewrote unchanged Watch contributions");
            Require(next.CopiedBytes==(long)count*IntPtr.Size && next.RebuiltPages==3 &&
                Enumerable.Range(0,count).All(i=>next[i].Heading==(positions.Contains(i) ? 1 : 0) &&
                    first[i].Heading==0 && next[i].Id==first[i].Id),
                "Sparse publication overwrote copied rows or lost an untouched gap");
            var sparse=next.ChangesFrom(first);
            Require(!sparse.Dense && sparse.Affected==positions.Length &&
                sparse.MoveNext() && sparse.Current==(0,1) &&
                sparse.MoveNext() && sparse.Current==(page-1,page+1) &&
                sparse.MoveNext() && sparse.Current==(page*2+1,page*2+2) && !sparse.MoveNext(),
                "Dirty runs lost a boundary word");
            var quiet=new DuelView.ContactRows(next,Array.Empty<Contact>(),count,0,Array.Empty<int>(),0);
            Require(quiet.CopiedBytes==0 && quiet.RebuiltPages==0,"An unchanged selection copied a page");
            var empty=quiet.ChangesFrom(next);
            var stale=quiet.ChangesFrom(first);
            Require(empty.Affected==0 && !empty.MoveNext() && stale.Dense && stale.Affected==count &&
                stale.MoveNext() && stale.Current==(0,count) && !stale.MoveNext(),"Stale base reused changes");
            var kept=Enumerable.Range(0,page+1).Select(i=>quiet.At(i)).ToArray();
            kept[page]=Entry(page,2);
            var shortRows=new DuelView.ContactRows(quiet,kept,kept.Length,0);
            Require(shortRows.CopiedBytes==IntPtr.Size && shortRows.RebuiltPages==1 &&
                shortRows[page].Heading==2 && quiet[page].Heading==1,"Shrinking tail retained an old row");
            var suffix=shortRows.ChangesFrom(quiet);
            Require(suffix.Affected==count-page && suffix.MoveNext() && suffix.Current==(page,count) &&
                !suffix.MoveNext(),"Removed suffix survived partial update");
            foreach(var bad in new[]{new[]{page,page},new[]{page,0},new[]{count},new[]{-1}})
            {
                try { _=new DuelView.ContactRows(first,edits,count,0,bad,bad.Length); }
                catch(InvalidOperationException) { continue; }
                throw new InvalidOperationException("Accepted invalid sparse changes");
            }
        }

        private static void RequireReadOnly(Action overwrite)
        {
            try { overwrite(); }
            catch(InvalidOperationException) { return; }
            throw new InvalidOperationException("A published report accepted a write");
        }

        // Isolate private value lifetime from the public pose, including
        // the small window between completing a new row and sealing it.
        private static void AssignmentIdentity()
        {
            var shape=new Contact.Presentation
            {
                Shape=new Contact.Appearance { Id=1,Kind=Hull.Worker },
                Pose=new Contact.Motion { X=7,Y=8 }
            };
            var values=Contact.OwnerValues.Empty;
            var mark=new Contact.Exposure { Pad=-1,TargetX=12,TargetY=13,PlannedHeading=9 };
            var order=new Contact.InspectionRows<Directive>(
                new Directive(Maneuver.March,1,7,8,3,OrderFlags.Append));
            var poses=new Contact.PoseVersion.Stream();
            Contact Capture(in Contact.Exposure input,Contact? prior=null)
            {
                var actor=Contact.Observe(RidgeScale.Default,shape,-1,-1,default,prior,true,poses.Next());
                return actor.ForOwner(input,values,null,order,default,prior,null);
            }
            var held=Capture(mark);
            held.Close();
            shape.Pose.X++;
            var writer=Capture(mark,held);
            Require(writer.SharesAssignment(held) && writer.OrderInputs.Pending,"Moving owner recopied a cold assignment");
            writer.TargetY++;
            writer.AttackId=15;
            writer.PlannedHeading++;
            writer.Orders=Array.Empty<Directive>();
            writer.Close();
            Require(!writer.SharesAssignment(held) && writer.TargetY==14 && writer.AttackId==15 &&
                writer.Orders.Length==0 && writer.PlannedHeading==10 && held.OrderInputs.Pending &&
                held.TargetY==13 && held.AttackId==-1 && held.PlannedHeading==9 && held.Orders.Single().Heading==3,
                "Editing a borrowed assignment changed its sealed owner");
            void Changed(Contact.Exposure next)
            {
                var fresh=Capture(next,held);
                fresh.Close();
                Require(!fresh.SharesAssignment(held) && fresh.SharesOwnerValues(held) &&
                    fresh.TargetX==next.TargetX && fresh.TargetY==next.TargetY &&
                    fresh.PlannedHeading==next.PlannedHeading && fresh.Orders==held.Orders,
                    "Changed private target or plan kept stale assignment data");
            }
            var changed=mark; changed.TargetX++; Changed(changed);
            changed=mark; changed.TargetY++; Changed(changed);
            changed=mark; changed.PlannedHeading++; Changed(changed);
            var visible=held.Foreign(held.Visible,null,1,2,3);
            visible.Close();
            var copy=visible.Fork();
            copy.X++;
            copy.Y--;
            Require(visible.SameSighting(copy) && !visible.HasAssignment && !copy.HasOwnerFacts &&
                copy.TargetX==visible.X && copy.TargetY==visible.Y && copy.Orders.Length==0 &&
                copy.X!=visible.X && copy.Y!=visible.Y,"Moving a public fork changed its targets or grant");
            var plain=new Contact { X=1,Y=2 };
            Require(plain.TargetX==0 && plain.TargetY==0 && !plain.HasAssignment,
                "A mutable contact acquired implicit projection targets");
        }

        // Focused staged value check. A template can supply identical
        // initial owner data, never another attachment's queued legs.
        private static void TemplateOrders()
        {
            var values=Contact.OwnerValues.Empty;
            values.InitialCrew=true;
            Contact Queued(int id,int seat,Contact? template)
            {
                var actor=new Contact { Id=id,Seat=seat,Kind=Hull.Worker };
                var order=new Directive(Maneuver.March,id,1,2,id,OrderFlags.Append);
                var input=new Contact.InspectionRows<Directive>(order);
                var row=actor.ForOwner(actor.Visible,values,null,input,default,null,template);
                row.Close();
                return row;
            }
            var first=Queued(1,0,null);
            var next=Queued(2,0,first);
            var other=Queued(3,1,first);
            var outsider=next.Foreign(next.Visible,first,1,2,3);
            outsider.Close();
            Require(next.SharesOwnerValues(first) && !next.SharesAssignment(first) && !next.SharesPrivate(first) &&
                !other.SharesOwnerValues(first) && first.OrderInputs.Pending && next.OrderInputs.Pending &&
                outsider.Orders.Length==0 && !outsider.HasOwnerFacts,
                "A private route reached another attachment or audience through an owner template");
            var edit=next.Fork();
            edit.Orders=Array.Empty<Directive>();
            edit.Close();
            Require(edit.Orders.Length==0 && next.Orders.Single().Heading==2 &&
                first.Orders.Single().Heading==1 && other.Orders.Single().Heading==3,
                "Replacing an order inspected or edited the wrong attachment");
            RequireReadOnly(()=>next.Orders=Array.Empty<Directive>());
            RequireReadOnly(()=>next.Orders[0]=default);
        }

        private static void OrderWindows()
        {
            const int owner=0,other=1;
            var game=MatchFixtures.Create(RidgeCapacity.PairedSeats);
            Scenario.Audience(game);
            CommitRoster(game);
            int id=game.View(owner).Units.First(c=>c.Seat==owner && c.Kind==Hull.Worker).Id;
            var publish=game.LivePublisher();
            game.StageOrderWindow(id,(orders,take)=>
            {
                int pins=Contact.InspectionRows<Directive>.Pinned,shared=Contact.InspectionRows<Directive>.SharedSuffix;
                var readers=new Contact[orders.Length];
                var start=publish(RidgeWatch.All);
                var direct=SeatPacket(game.WatchReport(owner));
                var prior=start.View(RidgeWatch.All).ReportedContact(id)!;
                var quiet=publish(RidgeWatch.All);
                Require(quiet.Workload.Normalizations==0 && quiet.View(RidgeWatch.All).ReportedContact(id)==prior,
                    "An unchanged queued actor still required normalization");
                for(int i=0;i<orders.Length;i++)
                {
                    var cut=i==0 ? start : publish(RidgeWatch.All);
                    var row=readers[i]=cut.View(RidgeWatch.All).ReportedContact(id)!;
                    // A pure dequeue must keep the same owner values even
                    // when the old inspection has already been opened.
                    if(i>0) Require(cut.Workload.OwnerAllocations==0 && row.SharesOwnerValues(prior) &&
                        !row.SharesPrivate(prior),"A route update recopied unchanged owner values or lost the suffix");
                    var input=row.OrderInputs;
                    int count=orders.Length-i;
                    Require(input.Pending && input.Length==count && input.RetainedLength-count<=count &&
                        input[0].Same(orders[i]) && input[count-1].Same(orders[^1]),"Oversized or stale order suffix");
                    // Exercise both an already opened basis and a still
                    // unopened basis, without changing a caller's cursor.
                    if(i==0 || i==orders.Length/2)
                        Require(row.Orders.SequenceEqual(orders.Skip(i)) &&
                            SeatPacket(cut.View(owner)).SequenceEqual(SeatPacket(game.WatchReport(owner))),
                            "A materialized queue changed its remaining sequence");
                    Require(take().Same(orders[i]),"Queue head differs from the published order");
                }
                pins=Contact.InspectionRows<Directive>.Pinned-pins;
                shared=Contact.InspectionRows<Directive>.SharedSuffix-shared;
                var drained=publish(RidgeWatch.All);
                var empty=drained.View(owner).ReportedContact(id)!;
                Require(drained.Workload.OwnerAllocations==0 && empty.SharesOwnerValues(prior) &&
                    !empty.SharesPrivate(prior),"Draining a route replaced the owner values or kept the old route");
                Require(pins<=orders.Length*2 && pins+shared==orders.Length*(orders.Length+1)/2 &&
                    empty.OrderInputs.Length==0 && empty.OrderInputs.RetainedLength==0 &&
                    SeatPacket(start.View(owner)).SequenceEqual(direct),
                    "Exhausted queue retained an order or recopied a live suffix");
                Parallel.For(0,readers.Length,i=>
                {
                    var current=readers[i];
                    Require(current.Orders.SequenceEqual(orders.Skip(i)) &&
                        current.OrderInputs.RetainedLength-current.Orders.Length<=current.Orders.Length,
                        "Delayed order window changed after a dequeue");
                });
                var second=readers[1].Orders;
                RequireReadOnly(()=>second[0]=default);
                try { _=second[-1]; throw new Exception("Consumed prefix accessible through an order window"); }
                catch(IndexOutOfRangeException) { }
                Console.WriteLine($"order windows={readers.Length} copied={pins} shared={shared}");
            });

            // An abandoned transport cut cannot lose the sole invalidation.
            // Re-requesting the owner must rebuild from current authority.
            var network=game.NetworkPublisher();
            game.StageOrderWindow(id,(orders,take)=>
            {
                var first=network(1<<owner);
                take();
                try
                {
                    game.CheckedCut(()=>network(1<<owner),(_,__)=>throw new InvalidOperationException("lost order window"));
                    throw new Exception("Injected queue publication failure was ignored");
                }
                catch(InvalidOperationException e) when(e.Message=="lost order window") { }
                var retry=network(1<<owner);
                var denied=network(1<<other);
                try { denied.View(owner); throw new Exception("Revoked owner opened an order window"); }
                catch(InvalidOperationException) { }
                Require(denied.View(other).ReportedContact(id)?.HasOwnerFacts!=true,"Order window crossed a grant");
                take();
                var returnToOwner=network(1<<owner);
                for(int i=2;i<orders.Length;i++) take();
                Require(retry.Number==first.Number+1 &&
                    first.View(owner).ReportedContact(id)!.Orders.SequenceEqual(orders) &&
                    retry.View(owner).ReportedContact(id)!.Orders.SequenceEqual(orders.Skip(1)) &&
                    returnToOwner.View(owner).ReportedContact(id)!.Orders.SequenceEqual(orders.Skip(2)) &&
                    network(1<<owner).View(owner).ReportedContact(id)!.Orders.Length==0,
                    "Retry, owner re-admission or exhausted order window lost a private leg");
            });
        }

        internal static void IncrementalPublication()
        {
            QueueIdentity<Directive>(values=>new Contact { Orders=values });
            QueueIdentity<Job>(values=>new Contact { Jobs=values });
            DetailIdentity();
            AnnotationIdentity();
            MotionIdentity();
            SelectionHomes();
            SelectionRanges();
            AssignmentIdentity();
            TemplateOrders();
            OrderWindows();
            const int seats=RidgeCapacity.Participants,owner=3,recipient=5;
            var game=MatchFixtures.Create(seats,teamSize:seats/2,sight:true);
            Scenario.Audience(game);
            CommitRoster(game);
            int id=game.StageObservedTransfer(owner);
            var capture=game.WatchPublisher();
            DuelView[] publish() => Duel.InspectAll(capture());

            void Check(DuelView[] cut)
            {
                for(int i=0;i<cut.Length;i++)
                {
                    var view=cut[i];
                    var direct=game.WatchReport(i-1);
                    var rows=view.Contacts;
                    Require(rows.Length==direct.Units.Length && view.Events.SequenceEqual(direct.Events) &&
                        view.EventSerial==direct.EventSerial && view.EffectsThrough==direct.EffectsThrough,
                        "Delta changed audience membership or event history");
                    for(int k=0;k<rows.Length;k++)
                    {
                        var row=rows[k];
                        Require(row.SharesPresentation(cut[0].ReportedContact(row.Id)!) &&
                            row.SameSighting(direct.Units[k]) && view.ReportedPosition(row.Id)==k &&
                            view.ReportedContact(row.Id)==row && (view.Reports(row) || !row.HasOwnerFacts),
                            "Stale identity, lookup, sighting or private facts");
                    }
                    Require(view.WatchCounts==direct.WatchCounts &&
                        (i==0 ? RidgeWatchWorkload.ObservationHash(view)==RidgeWatchWorkload.ObservationHash(direct) :
                            SeatPacket(view).SequenceEqual(SeatPacket(direct))),
                        "Incremental totals or serialized report diverged");
                    Require(!view.Selection.Materialized,"An indexed reader materialized an entire array");
                }
            }

            var first=publish();
            Check(first);
            int physical=first[0].Contacts.Length;
            int visible=first.Skip(1).Sum(v=>v.WatchCounts.Seen);
            Require(first[0].ProjectionWork==(physical,physical,0) && visible>0 &&
                first.Sum(v=>v.ProjectionWork.Stamps)==visible,"Cold projection work or sharing was not exercised");
            var original=first[1].ReportedContact(id)!;
            var privateBytes=SeatPacket(first[owner+1]);
            var held=first[owner+1].WithEvents(first[owner+1].Events);
            var worker=first[0].Units.First(c=>c.Kind==Hull.Worker);
            var own=first[worker.Seat+1];
            int index=own.ReportedPosition(worker.Id);
            var counts=own.WatchCounts;
            var lens=own.WithEvents(own.Events);
            RequireReadOnly(()=>lens.Contacts[index].Kind=Hull.Scout);
            RequireReadOnly(()=>own.Units[index]=original);
            RequireReadOnly(()=>worker.Detail=default);
            RequireReadOnly(()=>worker.Health--);
            RequireReadOnly(()=>worker.State=Work.Board);
            RequireReadOnly(()=>own.Units=Array.Empty<Contact>());
            RequireReadOnly(()=>lens.Seat=recipient);
            RequireReadOnly(()=>lens.HomePads[0]=-1);
            RequireReadOnly(()=>lens.Remaining[0]=-1);
            RequireReadOnly(()=>lens.SurveyTicks[0]=-1);
            RequireReadOnly(()=>lens.Participants[0]=default);
            RequireReadOnly(()=>lens.Events=Array.Empty<BattleEvent>());
            var history=new[]{new BattleEvent { Source=worker.Id }};
            var withBatch=lens.WithEvents(history);
            history[0]=default;
            RequireReadOnly(()=>withBatch.Events[0]=default);
            var detached=own.Units.ToArray();
            detached[index]=original;
            Require(withBatch.Events[0].Source==worker.Id && lens.Contacts[index]==worker &&
                worker.Kind==Hull.Worker && own.WatchCounts==counts,
                "A detached array or lens edit escaped to shared storage");
            var synchronous=new RidgeWatch(game).Observe(worker.Seat);
            RequireReadOnly(()=>synchronous.Units[index]=original);
            RequireReadOnly(()=>synchronous.Contacts[index].Kind=Hull.Scout);

            var quiet=publish();
            Require(quiet[worker.Seat+1].WatchCounts==counts && quiet[0].ReportedContact(worker.Id)==worker &&
                quiet[worker.Seat+1].Units[index]==worker,"Held view poisoned a quiet owner or full count");
            Check(quiet);
            Require(quiet.All(v=>v.ProjectionWork==(0,0,0)),"Unchanged cut rebuilt viewer or owner data");
            for(int i=0;i<quiet.Length;i++)
            {
                var prior=first[i];
                var next=quiet[i];
                for(int n=0;n<next.Contacts.Length;n++)
                    Require(!next.Selection.ChangedSince(prior.Selection,n) &&
                        next.Contacts[n]==prior.Contacts[n],"Quiet row was republished");
            }

            Scenario.ObserveDirectOutcome("PUBLICATION_DELTA","publication-reuse",
                new { Physical=physical, Visible=visible, Audiences=quiet.Length,
                    Quiet=quiet.All(v=>v.ProjectionWork==(0,0,0)) });
            // Same id, kind, seat and cell, with a fresh roster attachment.
            game.StageObservedTransfer(owner,id);
            var replaced=publish();
            Check(replaced);
            Require(!replaced[1].ReportedContact(id)!.SameSighting(quiet[1].ReportedContact(id)) &&
                replaced[0].ProjectionWork==(1,1,0) &&
                !replaced[0].ReportedContact(id)!.SharesPresentation(quiet[0].ReportedContact(id)!),
                "ID reuse did not invalidate both public and private sources");
            int slot=replaced[0].ReportedPosition(id);
            Require(replaced[0].Selection.ChangedSince(quiet[0].Selection,slot) &&
                replaced[0].ReportedContact(id)!=quiet[0].ReportedContact(id) &&
                replaced[0].ReportedContact(id)==replaced[owner+1].ReportedContact(id),
                "A recycled slot retained an earlier owner's row");

            game.StageObservedTransfer(recipient,id);
            var transferred=publish();
            Check(transferred);
            Require(transferred[1].ReportedContact(id)!.Seat==recipient &&
                transferred[1].ReportedContact(id)!.Sighting!=original.Sighting &&
                transferred[recipient+1].ReportedContact(id)!.HasOwnerFacts &&
                transferred[owner+1].ReportedContact(id)?.HasOwnerFacts!=true &&
                transferred[0].Selection.ChangedSince(first[0].Selection,0),
                "An old base token or recipient disclosed a transferred plan");

            Scenario.ObserveDirectOutcome("PUBLICATION_DELTA","publication-transfer",
                new { Before=original.Seat, After=transferred[1].ReportedContact(id)!.Seat,
                    PreviousSighting=original.Sighting, CurrentSighting=transferred[1].ReportedContact(id)!.Sighting,
                    NewPrivate=transferred[recipient+1].ReportedContact(id)!.HasOwnerFacts,
                    OldPrivate=transferred[owner+1].ReportedContact(id)?.HasOwnerFacts==true });
            // Exercise production queue capture. A second order has
            // Exercise production queue capture. A second order has the
            // same queue length, coordinates and actor, only heading changes.
            game.StageProjection(id,false,0);
            var order=publish();
            Check(order);
            game.StageProjection(id,false,1);
            var revision=publish();
            Check(revision);
            var assigned=revision[recipient+1].ReportedContact(id)!;
            Require(revision[0].ProjectionWork==(0,1,0) && revision.All(v=>v.ProjectionWork.Stamps==0) &&
                order[recipient+1].ReportedContact(id)!.Orders.Single().Heading==0 &&
                assigned.Orders.Single().Heading==1 && revision[1].ReportedContact(id)==order[1].ReportedContact(id),
                "Private queue update rebuilt public data or rewrote a held order");
            RequireReadOnly(()=>assigned.Orders[0]=default);
            RequireReadOnly(()=>assigned.Orders=Array.Empty<Directive>());
            var jobs=new[]{new Job { Id=id }};
            var producer=new Contact { Jobs=jobs };
            producer.Close();
            jobs[0]=default;
            RequireReadOnly(()=>producer.Jobs[0]=default);
            Require(producer.Jobs[0].Id==id,"A job queue retained writable source storage");
            game.StageProjection(id,true,assigned.Heading==0 ? 1 : 0);
            var rotated=publish();
            Check(rotated);
            var current=rotated[recipient+1].ReportedContact(id)!;
            Require(rotated[0].ProjectionWork==(1,0,0) && rotated[1].ProjectionWork.Stamps==1 &&
                current.Heading!=assigned.Heading && current.SharesPrivate(assigned) && current.Orders==assigned.Orders,
                "A visible pose edit dropped, or recomputed, the authorized order");
            var fork=current.Fork();
            fork.Health--;
            Require(fork.Health!=current.Health && !fork.SharesPresentation(current),
                "An independent edit reached a shared presentation");

            // Readers may retain a lens, index or detached last batch through
            // arbitrarily many writer reuses. Race access to the same sealed rows.
            Parallel.For(0,seats,_=>
            {
                Require(held.Units==first[owner+1].Units && held.ReportedContact(id)!.Seat==owner &&
                    privateBytes.SequenceEqual(SeatPacket(held)),"Held generation was overwritten");
            });
            bool rejected=false;
            try { held.EditContact(0,true); }
            catch(InvalidOperationException) { rejected=true; }
            Require(rejected && first[1].ReportedContact(id)==original,"Edited a sealed selection");

            // Changing private instructions or a disclosure fence alone must
            // invalidate reuse even when position and identity are unchanged.
            var scratch=new Contact { Id=id, Seat=owner, Orders=new[]{new Directive(Maneuver.Stop,id)} };
            var old=scratch.Seal(null);
            scratch.Orders=new[]{new Directive(Maneuver.March,id)};
            var altered=scratch.Seal(old);
            Require(altered!=old && old.Orders[0].Action==Maneuver.Stop,"Order-only change reused old payload");
            scratch.SeenAfter++;
            Require(scratch.Seal(altered)!=altered,"Ignored a changed sighting fence");
            Scenario.ObserveDirectOutcome("PUBLICATION_DELTA","private-order-and-retained-lens",
                new { OldHeading=order[recipient+1].ReportedContact(id)!.Orders.Single().Heading,
                    CurrentHeading=current.Orders.Single().Heading, Immutable=rejected,
                    Retained=privateBytes.SequenceEqual(SeatPacket(held)) });
            Console.WriteLine("PASS incremental Watch, cold and repeated cuts, exact private packets, recycling and retained readers");
        }
    }
}
