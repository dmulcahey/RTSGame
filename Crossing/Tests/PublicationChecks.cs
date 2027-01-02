#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Runtime.CompilerServices;

namespace Crossing
{
    internal static class PublicationChecks
    {
        internal static void Run() => DuelChecks.PublicationReaders();
    }

    public sealed partial class Duel
    {
        internal int ReportConstructions;
        partial void CountDirectReport() => ReportConstructions++;

        private static readonly ConditionalWeakTable<Duel,Action<int,(CampusReport Works,int Pad)[]>> observers = new();
        partial void PreparedViewer(int seat,(CampusReport Works,int Pad)[] homes)
        {
            if(observers.TryGetValue(this,out var prepared)) prepared(seat,homes);
        }

        // Differential controls explicitly request every perspective.
        internal static DuelView[] InspectAll(WorldGeneration generation)
        {
            var reports=new DuelView[generation.SeatCount+1];
            for(int i=0;i<reports.Length;i++) reports[i]=generation.View(i-1);
            return reports;
        }

        internal DuelView[] WatchReports(bool? parallel=null) => InspectAll(WatchPublisher(parallel)());

        internal DuelView[] CheckedCut(Func<WorldGeneration> publish,Action<int,(CampusReport Works,int Pad)[]> prepared)
        {
            observers.Add(this,prepared);
            try { return InspectAll(publish()); }
            finally { observers.Remove(this); }
        }

        // Keep the same ID, position and slot. An old owner's plans,
        // disclosures or sighting must not survive the transition.
        internal int StageObservedTransfer(int owner,int priorId=0)
        {
            using var edit=new Scenario.Edit(this);
            if(priorId==0)
            {
                var point=units.ForSeat(0).Actors[0];
                while(units.Count<CandidateGrid.MinRoster)
                    RidgeAdd(units.Count%SeatCount,Hull.Worker,(point.MapX,point.MapY));
                return RidgeAdd(owner,Hull.Scout,(point.MapX,point.MapY)).Id;
            }
            var prior=Find(priorId)!;
            if(!units.Remove(prior)) throw new InvalidOperationException("Missing transfer row");
            var actor=new Unit(priorId,owner,prior.Kind,prior.MapX,prior.MapY,sides[owner]);
            RidgeApplyStats(actor);
            units.Add(actor);
            return priorId;
        }
    }

    public static partial class DuelChecks
    {
        private static void SameFullRows(DuelView current,DuelView expected)
        {
            Require(current.Units.Length==expected.Units.Length,"Different contact counts");
            for(int i=0;i<current.Units.Length;i++) SameFullRow(current.Units[i],expected.Units[i]);
        }

        private static void SameFullRow(Contact a,Contact b)
        {
            Require(a.HasOwnerFacts==b.HasOwnerFacts,$"Full {a.Id} owner facts changed");
            var fields=typeof(Contact).GetFields();
            var properties=typeof(Contact).GetProperties();
            var same=System.Collections.StructuralComparisons.StructuralEqualityComparer;
            foreach(var field in fields)
                if(!same.Equals(field.GetValue(a),field.GetValue(b)))
                    throw new InvalidOperationException($"Full {a.Id} differs in {field.Name}");
            foreach(var property in properties)
                if(property.Name==nameof(Contact.Jobs) ? !a.Jobs.SequenceEqual(b.Jobs) :
                    property.Name==nameof(Contact.Orders) ? !a.Orders.SequenceEqual(b.Orders) :
                    !same.Equals(property.GetValue(a),property.GetValue(b)))
                    throw new InvalidOperationException($"Full {a.Id} differs in {property.Name}");
        }

        private static bool PrivateRows(DuelView report) =>
            !report.IsAllSeatsObserver && report.Units.All(c=>c.HasOwnerFacts==(c.Seat==report.Seat));

        // One independently decoded public survey for this match. Each
        // packet still decodes in full, with no previous viewer or mutable
        // state, even for another perspective or a held same-tick reader.
        private sealed class PublicationPackets
        {
            private RidgeMap? survey;

            internal byte[] Read(DuelView view) => Read(view,out _);

            internal byte[] Read(DuelView view,out DuelView decoded)
            {
                var bytes=SeatPacket(view,out decoded,preparedSurvey:survey);
                var ground=decoded.Layout.Survey;
                Require(survey==null ? !ReferenceEquals(ground,view.Layout.Survey) :
                    ReferenceEquals(ground,survey),"Publication lost the independent public survey");
                Require(!ReferenceEquals(decoded.Layout,view.Layout) && !decoded.Layout.HasPrivateDeposits &&
                    decoded.Layout.SameDeposits(view.Layout),"Private deposit geometry drifted in publication");
                survey=ground;
                return bytes;
            }
        }

        private static void CheckDepositPublication(Duel game,DuelView[] opening,PublicationPackets packets)
        {
            // Demand every other lens from a frozen primary. In particular
            // a high shoal must never alias a lower deposit or grant a
            // previously unknown position to a retained reader.
            var frozen=game.LivePublisher()(0);
            for(int index=0;index<opening.Length;index++)
            {
                var direct=game.WatchReport(index-1);
                var later=frozen.View(index-1);
                var map=direct.Layout;
                Require(map.SiteTotal>SeamMask.WordBits && direct.ObservedSeams==later.ObservedSeams &&
                    direct.ObservedSeams==opening[index].ObservedSeams && direct.Remaining.SequenceEqual(later.Remaining) &&
                    direct.SurveyTicks.SequenceEqual(later.SurveyTicks),$"Seam knowledge changed for audience {index}");
                int last=map.SiteTotal-1;
                if(index==0)
                {
                    Require(direct.Observed(last) && direct.Remaining[last]>=0 && map.TrySite(last,out _),
                        "Upper shoal withheld from full audience");
                    continue;
                }
                packets.Read(later,out var received);
                Require(received.ObservedSeams==direct.ObservedSeams && received.Remaining.SequenceEqual(direct.Remaining),
                    "Private seam knowledge changed in transit");
                // Opening grants describe each seat's own starter alone.
                // Neither team sight nor the location of a shoal grants it.
                Require(last!=RidgeLayout.HomeNode(direct.HomePad) &&
                    !direct.Observed(last) && direct.SurveyTick(last)<0 &&
                    !direct.Layout.TrySite(last,out _),"Opening disclosed the upper shoal before publication");
                Require(!received.Observed(last) && received.Remaining[last]<0 &&
                    !received.Layout.TrySite(last,out _) && !later.Layout.TrySite(last,out _),
                    "Opening disclosed an unseen upper shoal");
                // Codec-only control. Add one real position and a measured
                // zero to a detached receiver, preserving every earlier row.
                var host=game.Deployment!.Map;
                var prior=received.Layout;
                var staged=received.ObservedSeams.With(last);
                received.ObservedSeams=staged;
                received.Remaining[last]=0;
                received.SurveyTicks[last]=received.Tick;
                received.Layout=host.WithDisclosedDeposits(received.DisclosedSeams())
                    .WithSites(prior.Structures,prior.Supports);
                packets.Read(received,out var copy);
                Require(copy.ObservedSeams==staged && copy.Observed(last) && copy.SurveyTick(last)==copy.Tick &&
                    copy.Remaining[last]==0 && copy.Layout.TrySite(last,out var row) && row==host.Site(last) &&
                    !prior.TrySite(last,out _) && !later.Layout.TrySite(last,out _),
                    "Private packet lost or aliased the last shoal");
            }
        }

        internal static void PublicationReaders()
        {
            const int count=RidgeCapacity.Participants;
            var game=MatchFixtures.Create(count,teamSize:count/2,sight:true);
            Scenario.Audience(game);
            var packets=new PublicationPackets();
            int writer=Environment.CurrentManagedThreadId;
            int workers=0;
            // The same stream must survive a failed seat, a transfer and a retry.
            var stream=game.WatchPublisher(true);
            DuelView[] Compare(string label,bool fault=false)
            {
                var saved=game.SaveState();
                var seen=new int[count];
                (CampusReport Works,int Pad)[]? failed=null;
                var prepared=game.CheckedCut(stream,(seat,report)=>
                {
                    int attempt=Interlocked.Increment(ref seen[seat]);
                    if(Environment.CurrentManagedThreadId!=writer) Interlocked.Increment(ref workers);
                    if(fault && seat==0 && attempt==1)
                    {
                        failed=report;
                        report[0].Pad=int.MinValue;
                        throw new InvalidOperationException("fault after writing a private survey");
                    }
                });
                if(fault)
                    Require(seen[0]==2 && failed!=null && failed[0].Pad==int.MinValue &&
                        prepared[1].HomePads[0]!=int.MinValue,"Failed viewer was reused or published");
                var serial=game.WatchReports(false);
                Require(seen.All(x=>x==1 || fault && x==2) && prepared.Length==count+1 &&
                    prepared[0].IsAllSeatsObserver && !prepared.Skip(1).Any(r=>r.IsAllSeatsObserver),
                    $"Wrong audience set at {label}");
                for(int i=0;i<prepared.Length;++i)
                {
                    var report=prepared[i];
                    var single=game.WatchReport(i-1);
                    Require(serial[i].Events.SequenceEqual(report.Events) && single.Events.SequenceEqual(report.Events) &&
                        report.Units.Length==single.Units.Length && report.Units.Length==serial[i].Units.Length &&
                        report.Units.Zip(single.Units,(a,b)=>a.SameSighting(b)).All(ok=>ok) &&
                        report.Units.Zip(serial[i].Units,(a,b)=>a.SameSighting(b)).All(ok=>ok),
                        $"Inconsistent sightings in {label}, audience {i}");
                    if(i==0)
                    {
                        SameFullRows(report,single);
                        SameFullRows(report,serial[i]);
                        Require(report.Units.All(c=>c.HasOwnerFacts && c.Sighting==0),
                            "Full lost owner facts");
                        continue;
                    }
                    game.CheckViewerRows(report);
                    Require(report.Seat==i-1 && PrivateRows(report) &&
                        packets.Read(report).SequenceEqual(packets.Read(serial[i])) &&
                        packets.Read(report).SequenceEqual(packets.Read(single)),
                        $"Private payload or selection drift in {label}, audience {i}");
                }
                Require(saved.SequenceEqual(game.SaveState()),$"Observation changed authority at {label}");
                return prepared;
            }

            var opening=Compare("opening");
            CheckDepositPublication(game,opening,packets);
            bool privateOpening=opening.Skip(1).All(v=>v.Units.All(c=>c.Seat==v.Seat));
            Require(privateOpening,"Predeployment proposal leaked through a shared sight grant");
            Scenario.ObserveDirectOutcome("PUBLICATION","private-opening-and-parallel-readers",
                new { Audiences=opening.Length, Full=opening[0].IsAllSeatsObserver,
                    PrivateOpening=privateOpening });
            CommitRoster(game);
            const int oldOwner=3,newOwner=5;
            int id=game.StageObservedTransfer(oldOwner);
            var held=Compare("committed");
            var oldRow=held[1].ReportedContact(id)!;
            var oldOwnerPacket=packets.Read(held[oldOwner+1]);
            var reader=held[1].WithEvents(Array.Empty<BattleEvent>());
            var before=packets.Read(reader);
            Require(oldRow.Seat==oldOwner && oldRow.Sighting>0 && oldRow.Crew.Lineage==0 &&
                held[oldOwner+1].ReportedContact(id)!.Crew.Lineage==id &&
                held[0].ReportedContact(id)==held[oldOwner+1].ReportedContact(id),
                "Owner sharing or disclosure failed");

            // A serializer would filter this accidental alias and hide a
            // leak to local consumers. Check the live object separately.
            var leak=new DuelView { Seat=reader.Seat,Units=reader.Units.ToArray() }.WithRoster(game.Participants,game.ActiveMask);
            leak.Units[reader.ReportedPosition(oldRow.Id)]=held[0].ReportedContact(id)!;
            Require(!PrivateRows(leak) && PrivateRows(reader),"Missed a private row alias");

            game.StageObservedTransfer(newOwner,id);
            var savedAfterTransfer=game.SaveState();
            foreach(bool fatal in new[]{false,true})
            {
                var failed=new System.Collections.Concurrent.ConcurrentBag<(CampusReport Works,int Pad)[]>();
                RejectPreparation(fault=>game.CheckedCut(stream,(seat,report)=>
                {
                    report[0].Pad=int.MinValue;
                    failed.Add(report);
                    fault(seat);
                }),fatal);
                Require(savedAfterTransfer.SequenceEqual(game.SaveState()) &&
                    !failed.IsEmpty && failed.All(v=>v[0].Pad==int.MinValue) &&
                    before.SequenceEqual(packets.Read(reader)) && oldOwnerPacket.SequenceEqual(packets.Read(held[oldOwner+1])),
                    "Rejected preparation changed authority, published a sighting or rewrote a held view");
            }
            var next=Compare("same-tick transfer",fault:true);
            var changed=next[1].ReportedContact(id)!;
            Require(next[1].Tick==reader.Tick && changed.Seat==newOwner && changed.Sighting!=oldRow.Sighting &&
                next[newOwner+1].ReportedContact(id)!.Crew.Lineage==id &&
                next[oldOwner+1].ReportedContact(id)?.HasOwnerFacts!=true &&
                reader.ReportedContact(id)==oldRow && before.SequenceEqual(packets.Read(reader)) &&
                oldOwnerPacket.SequenceEqual(packets.Read(held[oldOwner+1])),
                "Ownership, sighting or retention crossed the cut");
            Require(workers!=0 || Environment.ProcessorCount==1,"Parallel control never left writer");
            Scenario.ObserveDirectOutcome("PUBLICATION","failed-reader-retry-and-held-transfer",
                new { HeldSeat=oldRow.Seat, CurrentSeat=changed.Seat, HeldTick=reader.Tick, CurrentTick=next[1].Tick,
                    HeldSighting=oldRow.Sighting, CurrentSighting=changed.Sighting,
                    HeldPacket=before.SequenceEqual(packets.Read(reader)),
                    HeldOwnerPacket=oldOwnerPacket.SequenceEqual(packets.Read(held[oldOwner+1])),
                    CurrentPrivate=next[newOwner+1].ReportedContact(id)!.Crew.Lineage==id,
                    FormerPrivate=next[oldOwner+1].ReportedContact(id)?.HasOwnerFacts==true });
            Console.WriteLine($"PASS {count} viewers, {workers} off-thread projections, serial, direct, withheld, persistent and fatal faults, single retry, transfer and held packets");
        }

        // The ordinary Watch route must accept this history. Commit the real homes
        // and march both workers under continuous fog, without fixture edits.
        private static void PublicationChecks()
        {
            const int seed=0;
            foreach(bool compact in new[]{false,true})
            {
                var survey=RidgeMap.Generate(seed,compact);
                var repeat=RidgeMap.Generate(seed,compact);
                Require(survey.SameSurvey(repeat) && !survey.SameSurvey(RidgeMap.Generate(seed,!compact)),
                    $"Clearing survey identity changed {survey.Code}");
                // The occupied survey must publish its actual public and field
                // approaches. The full codec boundary is a separate control.
                Require(survey.Coast!.Seams.Length==RidgeMap.MaxShoreSeams &&
                    survey.PublicCount>0 && survey.FieldCount>0 && repeat.PublicCount==survey.PublicCount &&
                    survey.Spans.ToArray().SequenceEqual(repeat.Spans.ToArray()),
                    $"Missing or changed clearing approaches {survey.Code}, public {survey.PublicCount}, field {survey.FieldCount}");
                for(int bank=0;bank<RidgeMap.Banks;bank++) ClearingPublication(survey,bank,seed);
            }
        }

        // Exercise the same audience checks through the cursor, a held
        // publication and the last generation after a failed worker tick.
        private static void CheckWatchAudiences(RidgeWatch watch,int count,bool full)
        {
            Require(watch.SeatCount==count && watch.CanObserve(RidgeWatch.All)==full,
                "Watch exposed another roster or manufactured Full");
            for(int seat=0;seat<count;++seat)
            {
                var report=watch.Observe(seat);
                Require(watch.CanObserve(seat) && !report.IsAllSeatsObserver && report.Seat==seat &&
                    report.Tick==watch.Tick,"Watch selected another seat or generation");
            }
            foreach(int invalid in new[] { int.MinValue, RidgeWatch.All-1, count, int.MaxValue })
            {
                Require(!watch.CanObserve(invalid),"Watch accepted a stale audience");
                try { watch.Display(invalid); }
                catch(ArgumentOutOfRangeException) { continue; }
                throw new InvalidOperationException($"Watch displayed stale audience {invalid}");
            }
        }

        // Use the face of a real body in a compound stand. A bounding
        // rectangle can put the witness in open ground or an internal seam.
        private static void ClearingPublication(RidgeMap survey,int bank,int seed)
        {
            int seat=1-bank;
            var cfg=CapacityRules(("fellTicks",6),("weatherTicks",0),("speedPercent",200),
                ("Worker.speedMm",1500),("startingWorkers",1),("startingGuards",0),("sightPercent",70));
            // Check routes and play on the same private mineral placement.
            var authority=survey.WithPrivateDeposits();
            var (requested,draw,id,body,edge,near,far)=SelectStart();
            var d=new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,authority,deployments:requested);
            int hand=Own(d,bank,Hull.Worker).Id, observer=Own(d,seat,Hull.Worker).Id;
            var label=$"{survey.Code} draw {draw} (requested {requested}) seat {bank} grove {id} worker {hand} at {edge}, observer {observer} at {near}/{far}";
            using var record=Scenario.Record(d,120,30,watch:true,seed:seed);
            CapacityStart(d);
            Require(d.AllActiveSeatsReady && d.StartDraw==draw,$"Clearing changed the selected pair {label}");

            (int Requested,int Draw,int Id,(int X,int Y) Body,(int X,int Y) Work,(int X,int Y) Near,(int X,int Y) Far) SelectStart()
            {
                var ground=survey.ForDeployment();
                var pads=survey.Homelands.ToArray();
                var homes=pads.ToDictionary(pad=>pad,pad=>survey.Pad(pad));
                var sight=RidgeAdvance.Observe(cfg,0,Side.FarShore,Hull.Worker,0,linked:false).Range;
                var bearings=new[]{(1,0),(2,1),(1,1),(1,2),(0,1),(-1,2),(-1,1),(-2,1),
                    (-1,0),(-2,-1),(-1,-1),(-1,-2),(0,-1),(1,-2),(1,-1),(2,-1)};
                var witnesses=new Dictionary<(int Draw,int Id),(long Score,(int X,int Y) Body,
                    (int X,int Y) Work,(int X,int Y) Near,(int X,int Y) Far)>();

                bool Access(int pad,(int X,int Y) point)=>ground.MainlandAccess(pad,point.X,point.Y);
                static long Distance((int X,int Y) a,(int X,int Y) b)
                {
                    long dx=(long)a.X-b.X,dy=(long)a.Y-b.Y;
                    return dx*dx+dy*dy;
                }
                IEnumerable<(int X,int Y)> Ring((int X,int Y) center,int distance)
                {
                    foreach(var (x,y) in bearings)
                    {
                        double factor=distance/Math.Sqrt(x*x+y*y);
                        yield return (center.X+(int)Math.Round(x*factor),center.Y+(int)Math.Round(y*factor));
                    }
                }
                bool Sees(RidgeMap map,(int X,int Y) from,(int X,int Y) point) =>
                    sight.Contains(map,from.X,from.Y,point.X,point.Y,Distance(from,point)) &&
                    map.FireLine(from.X,from.Y,point.X,point.Y);
                bool CanWork(RidgeMap map,int feature,(int X,int Y) work)
                {
                    var lip=RidgeFeature.Point(map,feature,work.X,work.Y);
                    return Distance(work,lip)<=(long)RidgeSite.Access*RidgeSite.Access &&
                        RidgeConvoy.Fits(map,Hull.Worker,work.X,work.Y) &&
                        map.Clear(work.X,work.Y,lip.X,lip.Y) && map.FireLine(work.X,work.Y,lip.X,lip.Y);
                }
                bool CanObserve(RidgeMap map,int feature,(int X,int Y) work,(int X,int Y) point) =>
                    RidgeConvoy.Fits(map,Hull.Worker,point.X,point.Y) && Sees(map,point,work) &&
                    Sees(map,point,RidgeFeature.Point(map,feature,point.X,point.Y));
                bool CanRetreat(RidgeMap map,int feature,(int X,int Y) work,(int X,int Y) close,(int X,int Y) away) =>
                    Distance(away,work)>(long)sight.Limit*sight.Limit &&
                    Distance(away,RidgeFeature.Point(map,feature,away.X,away.Y))>(long)sight.Limit*sight.Limit &&
                    RidgeConvoy.Clear(map,Hull.Worker,close.X,close.Y,away.X,away.Y) &&
                    RidgeConvoy.Clear(map,Hull.Worker,away.X,away.Y,close.X,close.Y);

                var first=new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,authority);
                CapacityStart(first);
                Require(first.AllActiveSeatsReady,$"Default draw failed to commit on {survey.Code}");
                int defaultDraw=first.StartDraw;
                int DeckEntries(DuelView view,int opposite,out int links)
                {
                    links=0;
                    int entries=0;
                    var portals=view.Layout.ConvoyWalls(Hull.Worker).Portals;
                    if(portals==null) return entries;
                    foreach(var direction in portals.Forward.ToArray().Concat(portals.Reverse.ToArray()))
                    {
                        var entry=direction.From.Turn;
                        var exit=direction.To.Turn;
                        if(!Access(view.HomePad,entry) ||
                            direction.Check(view.Layout,Hull.Worker)!=RidgeMap.LandPassage.Clear) continue;
                        entries++;
                        if(Access(opposite,exit)) links++;
                    }
                    return entries;
                }
                var firstOwner=first.View(bank);
                var firstRival=first.View(seat);
                int ownEntries=DeckEntries(firstOwner,firstRival.HomePad,out int ownLinks);
                int rivalEntries=DeckEntries(firstRival,firstOwner.HomePad,out int rivalLinks);
                Console.WriteLine($"Clearing traversal control {survey.Code} seat {bank}: requested draw 0, assigned draw {defaultDraw}, " +
                    $"homes {firstOwner.HomePad}/{firstRival.HomePad}, decks {firstOwner.Layout.OpenMask.Count}, " +
                    $"local checked entries {ownEntries}/{rivalEntries}, one-hop district links {ownLinks}/{rivalLinks}.");

                for(int feature=RidgeFeature.Fixed;feature<RidgeFeature.WoodLimit;feature++)
                {
                    if(!RidgeFeature.Exists(ground,feature)) continue;
                    foreach(var lip in ground.GroveLips(feature))
                    {
                        int mx=(lip.L+lip.R)/2,my=(lip.T+lip.B)/2;
                        foreach(int side in new[]{-1,1})
                        {
                            int dx=lip.L==lip.R ? side : 0,dy=dx==0 ? side : 0;
                            (int X,int Y) inside=(mx-dx,my-dy);
                            if(!RidgeFeature.WoodlotContains(ground,feature,inside.X,inside.Y)) continue;
                            (int X,int Y) work=(inside.X+RidgeSite.Access*dx,inside.Y+RidgeSite.Access*dy);
                            if(!CanWork(ground,feature,work)) continue;
                            var workHomes=pads.Where(pad=>Access(pad,work)).ToArray();
                            if(workHomes.Length==0) continue;
                            var points=Ring(work,sight.Radius/3).Concat(Ring(work,2*sight.Radius/3))
                                .Concat(Ring(work,9*sight.Radius/10));
                            foreach(var point in points)
                            {
                                if(!CanObserve(ground,feature,work,point)) continue;
                                var watchHomes=pads.Where(pad=>Access(pad,point)).ToArray();
                                foreach(int workerPad in workHomes)
                                foreach(int observerPad in watchHomes)
                                {
                                    var a=homes[workerPad]; var b=homes[observerPad];
                                    if(workerPad==observerPad || !RidgeDeployment.Separated(ground,cfg,a.X,a.Y,b.X,b.Y)) continue;
                                    int start=bank==0 ? RidgeDeployment.PairedDraw(survey,workerPad,observerPad) :
                                        RidgeDeployment.PairedDraw(survey,observerPad,workerPad);
                                    long score=Distance(a,work)+Distance(b,point);
                                    var key=(start,feature);
                                    if(witnesses.TryGetValue(key,out var old) && old.Score<=score) continue;
                                    foreach(var away in Ring(work,sight.Limit+2*RidgeSite.Access).OrderBy(p=>Distance(point,p)))
                                    {
                                        if(!CanRetreat(ground,feature,work,point,away)) continue;
                                        witnesses[key]=(score,inside,work,point,away);
                                        break;
                                    }
                                }
                            }
                        }
                    }
                }
                Console.WriteLine($"Clearing surveyed witnesses {survey.Code} seat {bank}: " +
                    $"{witnesses.Count} grove/draw pairs across {witnesses.Keys.Select(k=>k.Draw).Distinct().Count()} draws.");
                var outcomes=new Dictionary<Battlefield.RouteResolution,int>();
                int geometryRejected=0,drawRejected=0;
                foreach(var choices in witnesses.GroupBy(p=>p.Key.Draw).OrderBy(g=>g.Key!=defaultDraw)
                    .ThenBy(g=>g.Min(p=>p.Value.Score)))
                {
                    int start=choices.Key;
                    Duel game;
                    try
                    {
                        game=start==defaultDraw ? first :
                            new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,authority,deployments:start);
                    }
                    catch(ArgumentException error) when(RidgeMap.IsUnavailable(error))
                    {
                        drawRejected++;
                        continue;
                    }
                    if(start!=defaultDraw) CapacityStart(game);
                    if(!game.AllActiveSeatsReady || game.StartDraw!=start)
                    {
                        drawRejected++;
                        continue;
                    }
                    var map=game.View(bank).Layout;
                    var rival=game.View(seat);
                    var cutter=Own(game,bank,Hull.Worker);
                    var watcher=Own(game,seat,Hull.Worker);
                    foreach(var entry in choices.OrderBy(p=>p.Value.Score))
                    {
                        int feature=entry.Key.Id;
                        var (_,inside,work,point,away)=entry.Value;
                        if(!CanWork(map,feature,work) || !CanObserve(rival.Layout,feature,work,point) ||
                            !CanRetreat(rival.Layout,feature,work,point,away) ||
                            map.WithClearings(1UL<<feature).Blocked(inside.X,inside.Y) ||
                            StationaryObservation(rival,watcher.Id,feature,work))
                        {
                            geometryRejected++;
                            continue;
                        }
                        if(Reachable(map,cutter,work) && Reachable(rival.Layout,watcher,point))
                            return (start==defaultDraw ? 0 : start,start,feature,inside,work,point,away);
                    }
                }
                throw new InvalidOperationException($"No clearing witness on {survey.Code} seat {bank}: " +
                    $"draw refusals {drawRejected}, occupied geometry refusals {geometryRejected}, " +
                    string.Join(", ",outcomes.OrderBy(p=>p.Key).Select(p=>$"{p.Key}={p.Value}")));

                bool Reachable(RidgeMap map,Contact actor,(int X,int Y) to)
                {
                    var status=RidgeConvoy.PlanLeg(null,map,actor.Kind,actor.X,actor.Y,to.X,to.Y).Resolution;
                    outcomes.TryGetValue(status,out int count);
                    outcomes[status]=count+1;
                    return status==Battlefield.RouteResolution.Found;
                }

                bool StationaryObservation(DuelView observerView,int movingObserver,int feature,(int X,int Y) work)
                {
                    var map=observerView.Layout;
                    foreach(var actor in observerView.Units)
                    {
                        if(actor.Id==movingObserver || RidgeAdvance.Observe(observerView,actor) is not {} sensor) continue;
                        var origin=(actor.X,actor.Y);
                        var lip=RidgeFeature.Point(map,feature,actor.X,actor.Y);
                        if(sensor.Range.Contains(map,actor.X,actor.Y,lip.X,lip.Y,Distance(origin,lip)) &&
                            map.FireLine(actor.X,actor.Y,lip.X,lip.Y) ||
                            sensor.Range.Contains(map,actor.X,actor.Y,work.X,work.Y,Distance(origin,work)) &&
                            map.FireLine(actor.X,actor.Y,work.X,work.Y)) return true;
                    }
                    return false;
                }
            }
            var stops=new List<(string Name,int Tick,int Applied,bool Cut,byte[] Owner,byte[] Rival,string Hash)>();
            void Ground(DuelView view,bool seen,bool open,string at)
            {
                Require(view.Layout.Code==survey.Code && view.Features[id].Seen==seen &&
                    view.Features[id].Health==(open?0:cfg.TreeHealth) &&
                    view.Layout.ClearedMask==(open?1UL<<id:0) && view.Layout.Blocked(body.X,body.Y)!=open,
                    $"Grove publication {label} at {at}, tick {view.Tick}");
            }
            // Both starts and the marches are live orders in the archive.
            Console.WriteLine($"Clearing rendezvous {label}");
            March(d,bank,hand,edge);
            March(d,seat,observer,near);
            Arrive(near);
            var ownerStream=new SeatReceiver();
            var rivalStream=new SeatReceiver();
            void Stop(string name,bool contact,bool cut)
            {
                var owner=ownerStream.ReadSnapshot(d.View(bank),out var own);
                var rival=rivalStream.ReadSnapshot(d.View(seat),out var other);
                Ground(own,true,cut,name);
                Ground(other,contact,contact && cut,name);
                Require(other.Config.Fog && other.Units.Any(u=>u.Id==hand)==contact &&
                    own.Units.Any(u=>u.Id==hand && At(u,edge)),$"Worker contact {label} at {name}");
                stops.Add((name,d.Tick,record.InputCount,cut,owner,rival,ScenarioFiles.Hash(d.SaveState())));
            }
            void Arrive((int X,int Y) point)
            {
                int travel=Math.Max(OrderedTravelTicks(d,seat,observer,point),OrderedTravelTicks(d,bank,hand,edge));
                Until(d,travel+200*Duel.Rate,()=>d.Tick%15==0 && At(Actor(d,seat,observer),point) &&
                    At(Actor(d,bank,hand),edge),$"Missing worker rendezvous {label} at {point}");
            }
            Stop("contact",true,false);
            March(d,seat,observer,far);
            Arrive(far);
            Stop("lost",false,false);

            // Fork the same hidden position. Only one worker gets ClearSite.
            var quiet=Duel.RestoreState(d.SaveState(),d.Scale);
            void Hidden(string name,bool cut)
            {
                Stop(name,false,cut);
                Advance(quiet,d.Tick-quiet.Tick);
                Require(!ShelterPacket(quiet,bank).Layout.Cleared(id) &&
                    SeatPacket(quiet.View(seat)).SequenceEqual(stops[^1].Rival),
                    $"Hidden cut leaked {label} at {name}");
            }
            var offer=RidgeFelling.Preview(d.View(bank),hand,id);
            Require(offer.Allowed && (offer.X,offer.Y)==edge,$"Worker cannot fell from the selected face {label}");
            Order(d,bank,Maneuver.ClearSite,hand,id);
            Hidden("ordered",false);
            Advance(d,cfg.FellTicks-1);
            var worker=ShelterPacket(d,bank).Units.Single(u=>u.Id==hand);
            Require(worker.State==Work.Fell && worker.AimSite==id && worker.WorkTicks==1,
                $"Missing last tick of work {label}");
            Hidden("cutting",false);
            d.Step();
            Hidden("stale",true);

            // Restore while the terrain reports disagree. Return by the same
            // legal march on both timelines and compare the authoritative end.
            var checkpoint=d.SaveState();
            var copy=Duel.RestoreState(checkpoint,d.Scale);
            Require(checkpoint.SequenceEqual(copy.SaveState()) &&
                SeatPacket(copy.View(seat)).SequenceEqual(stops[^1].Rival) &&
                SeatPacket(copy.View(bank)).SequenceEqual(stops[^1].Owner),$"Stale restore {label}");
            March(d,seat,observer,near);
            March(copy,seat,observer,near);
            Arrive(near);
            Advance(copy,d.Tick-copy.Tick);
            Stop("revealed",true,true);
            Require(copy.SaveState().SequenceEqual(d.SaveState()),$"Restored reveal diverged {label}");

            var bytes=record.Capture().Encode();
            var history=RecordedMatch.Decode(bytes,d.Scale,cfg);
            var initial=history.Fork(history.StartTick,0);
            Require(!history.Staged && history.Seed==seed && history.StartTick==0 &&
                initial.StartDraw==draw && initial.View(0).Layout.SameSurvey(survey) &&
                initial.CheckpointTerrain.SameDeposits(authority) &&
                history.FinalFingerprint==stops[^1].Hash,$"Played history {label}");
            for(int founder=0;founder<d.SeatCount;founder++)
            {
                var commit=history.Input(founder);
                Require(commit.Tick==0 && commit.Seat==founder && commit.Accepted &&
                    commit.Origin==InputOrigin.Player && commit.Order.Action==Maneuver.Commit,
                    $"Missing recorded founding for seat {founder}, {label}");
            }
            history.Verify();
            var watch=new RidgeWatch(history);
            CheckWatchAudiences(watch,d.SeatCount,true);
            // Seek backwards through the reveal and both sides of the order.
            // Cutting through All must not replace either bank's private view.
            foreach(var stop in stops.AsEnumerable().Reverse())
            {
                watch.Seek(stop.Tick,stop.Applied);
                var all=watch.Display(RidgeWatch.All);
                Ground(all,true,stop.Cut,stop.Name);
                Require(watch.Tick==stop.Tick && watch.Applied==stop.Applied && all.IsAllSeatsObserver &&
                    all.Units.Any(u=>u.Id==hand) &&
                    SeatPacket(watch.Display(seat)).SequenceEqual(stop.Rival) &&
                    SeatPacket(watch.Display(bank)).SequenceEqual(stop.Owner) &&
                    SeatPacket(watch.Observe(seat)).SequenceEqual(stop.Rival) &&
                    SeatPacket(watch.Display(seat)).SequenceEqual(stop.Rival) &&
                    ScenarioFiles.Hash(history.Fork(stop.Tick,stop.Applied).SaveState())==stop.Hash,
                    $"Watch cut {label} at {stop.Name} tick {stop.Tick}/{stop.Applied}");
            }
            Scenario.ObserveOutcome($"worker/publication/{(survey.Span==RidgeMap.CompactInset ? "compact" : "wide")}-bank-{bank}",
                new { Bank=bank, survey.SurveyStamp, MapSpan=survey.Span, RequestedDraw=requested, AssignedDraw=draw, Feature=id,
                     Worker=hand, Observer=observer, history.StartTick, history.EndTick, history.Staged,
                     Stops=stops.Select(s=>new { s.Name,s.Tick,s.Applied,s.Cut }).ToArray() }, casePrefix: "ESTUARY.");
            string cursors=string.Join(" ",stops.Select(s=>$"{s.Name}={s.Tick}/{s.Applied}"));
            Console.WriteLine($"PASS {label} unstaged {cursors} archive {ScenarioFiles.Hash(bytes)}");
        }
    }
}
