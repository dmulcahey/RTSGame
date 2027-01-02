#nullable enable
using System;
using System.Linq;
using System.Buffers.Binary;
using System.IO;
using System.Threading;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal static int SurveyThreshold => CandidateGrid.MinRoster;

        // The independent walk includes the workshop and relay after the
        // last visible actor. A short phase column must fail, never truncate.
        internal void CheckFixedOptics()
        {
            var view=View(0);
            view.HomeWorks=new CampusReport { Health=1,Phase=SitePhase.Cold };
            var relay=view.Layout.ServiceId(view.HomePad);
            var features=view.Features.ToArray();
            if(!features[relay].Seen || !features[relay].RelaySight || features[relay].HostileRelay)
                throw new Exception("The opening has no active private service eye");
            view.Features=features;
            view.Units=view.Units.Where(c=>c.Seat==view.Seat && c.Health>0 && c.BuildTicks==0).ToArray();
            var sources=new RidgeVision.Source[RidgeVision.Observers.Capacity(view.Units.Length)];
            int written=new RidgeVision.Observers(view).Fill(sources);
            if(written!=view.Units.Length+2 || sources[written-2].Id!=0 || sources[written-1].Id!=-relay ||
               sources.Length!=view.Units.Length+1+RidgeMap.MaxHomelands)
                throw new Exception("Missing workshop or final relay source");
            try
            {
                new RidgeVision.Observers(view).Fill(sources.AsSpan(0,written-1));
                throw new Exception("Undersized observer column accepted");
            }
            catch(IndexOutOfRangeException) { }
        }

        // Single-seat preparation can fail before the writer enters its
        // release block. A smaller retry must not inherit a partial index.
        internal void CheckObserverRetry()
        {
            var allocator=new PlanningAllocator { ShortEyes=true };
            using(OwnActorColumns(allocator))
            {
                var report=View(0);
                var scratch=controllerScratch.Single;
                try
                {
                    ThinkSelectedControllers(new[]{report.Seat});
                    throw new Exception("Short observer storage was used");
                }
                catch(InvalidOperationException e) when(!allocator.ShortEyes && e.Message=="Incomplete phase column.") { }
                report.Units=report.Units.Where(c=>c.Seat==report.Seat).Take(CandidateGrid.MinRoster-1).ToArray();
                scratch.Begin(this,new ControllerInput(report,false,0));
                try
                {
                    if(scratch.Sight.Prepare(report)) throw new Exception("Partial observer column survived retry");
                }
                finally { scratch.End(); }
            }
            if(allocator.Storage.Live!=0) throw new Exception("Failed observer allocation leaked");
        }

        internal void CheckSurveyReuse() => RidgeOpponent.CheckSurveyReuse(this,View(0));

        private sealed partial class RidgeOpponent
        {
            // Detached reports exercise the first two picks, before the
            // adaptive search would normally start using its index. Count
            // only actual searches and compare each against a fresh scan.
            internal static void CheckGroupPicks(Duel game,DuelView view)
            {
                int seat=view.Seat,ally=Enumerable.Range(0,view.SeatCount).First(i=>i!=seat && view.Friendly(i));
                int enemy=Enumerable.Range(0,view.SeatCount).First(view.Hostile);
                // Use a clear offensive line on the reported mainland.
                // The millimetre offsets below isolate ordering and ties.
                int reach=view.Config.Reach(Hull.Patrol);
                var map=view.Layout;
                var origin=map.MainlandSites(view.HomePad).First(p=>
                    !map.InHomeland(view.HomePad,p.X,p.Y) &&
                    RidgeConvoy.Clear(map,Hull.Patrol,p.X,p.Y,p.X+reach,p.Y) &&
                    map.FireLine(p.X,p.Y,p.X+reach,p.Y));
                int id=0;
                Contact At(int owner,int offset=0) => new Contact(view.Layout.Scale)
                {
                    Id=++id,Seat=owner,Kind=Hull.Patrol,Health=1,
                    X=origin.X+offset,Y=origin.Y,Reach=reach
                };
                int threshold=CandidateGrid.MinRoster;
                var group=Enumerable.Range(0,FireSearch.TargetPasses+1).Select(_=>At(seat)).ToArray();
                var friend=At(ally);
                var fallback=At(enemy,2);
                var closer=At(enemy,1);
                var distant=Enumerable.Range(0,threshold).Select(_=>At(enemy,view.Config.Reach(Hull.Patrol))).ToArray();
                var scratch=game.controllerScratch.Single;
                int granted=view.SightMask;
                if(!view.Controls(ally) || (granted&(1<<ally))==0)
                    throw new Exception("Missing allied command and sight grants");

                void Check(bool sight,int visible,int ready,Contact expected)
                {
                    // A control grant survives the loss of an allied spotter.
                    // Withdraw its target from the report, then reveal it
                    // again at the same tick, retaining the same scratch.
                    view.SightMask=sight ? granted : granted&~(1<<ally);
                    var rows=sight ? new[]{closer,fallback} : new[]{fallback};
                    view.Units=group.Append(friend).Concat(rows).Concat(distant.Take(visible-rows.Length)).ToArray();
                    scratch.Begin(game,new ControllerInput(view,false,visible+1));
                    try
                    {
                        using var plan=new Decision(view,null,scratch);
                        indexedAims=0;
                        plan.Prepare();
                        int indexed=visible>=threshold && ready>FireSearch.TargetPasses ? ready : 0;
                        if(plan.PreparedPicks!=ready || indexedAims!=indexed)
                            throw new Exception($"Expected {indexed} indexed group searches, got {indexedAims} from {plan.PreparedPicks}");
                        for(int i=0;i<ready;i++)
                        {
                            using var scan=new Decision(view,(_,_)=>false);
                            var unit=group[i];
                            if(scan.Target(unit,false)!=expected || plan.SettledTarget(unit,false)!=expected)
                                throw new Exception($"Wrong first target for {unit.Id} at {visible} contacts");
                        }
                    }
                    finally { scratch.End(); }
                }
                Check(true,threshold-1,group.Length,closer);
                Check(true,threshold,group.Length,closer);
                Check(false,threshold,group.Length,fallback);
                closer.X=fallback.X;
                Check(true,threshold,group.Length,fallback); // Equal distance, lower ID.
                closer.X--;
                Check(true,threshold,group.Length,closer);   // One millimetre closer.
                group[^1].Detail=new FieldDetail { Mode=FieldOp.Sweep };
                Check(true,threshold,group.Length-1,closer);
            }

            // Same tick and columns, changed authorization and geometry.
            // Compare against the original complete observer and mobile walks.
            internal static void CheckSurveyReuse(Duel game,DuelView view)
            {
                var map=view.Layout;
                var p=map.PickupAt(RidgeLayout.HomeNode(view.HomePad),0);
                var far=map.Homelands.ToArray().Select(map.Pad)
                    .OrderByDescending(q=>RidgeSpan(p.X,p.Y,q.X,q.Y)).First();
                // Isolate the contact scan. A living station now overlooks
                // local pickups even when the last mobile grant is lost.
                var rows=view.Features.ToArray();
                Array.Clear(rows,RidgeFeature.WoodLimit,rows.Length-RidgeFeature.WoodLimit);
                view.Features=rows;
                view.HomeWorks=default;
                var scratch=new Columns();
                var sight=scratch.Sight.Coverage;
                var bodies=scratch.Placement;
                int threshold=CandidateGrid.MinRoster;
                var crew=Enumerable.Range(1,threshold*2).Select(i=>new Contact(map.Scale)
                {
                    Id=i,Seat=view.Seat,Kind=Hull.Worker,Health=1,X=far.X,Y=far.Y
                }).ToArray();
                var eye=crew[0];
                (eye.X,eye.Y)=p;
                RidgeSite Site(Hull kind,int heading=0) => new RidgeSite(0,view.Seat,kind,
                    p.X,p.Y,heading,map.Scale);
                var tower=Site(Hull.Tower);
                var works=Site(Hull.Base,450);
                int clearance=map.Scale.Wall(eye.Kind);
                void Check(int count,bool visible,bool occupied,bool warm=false)
                {
                    view.Units=crew.Take(count).ToArray();
                    int foreign=view.Units.Count(c=>c.Seat!=view.Seat);
                    int consulted=sight.Refined,added=sight.Added,placements=bodies.Added;
                    scratch.Begin(game,new ControllerInput(view,false,foreign));
                    try
                    {
                        using var plan=new Decision(view,null,scratch);
                        bool Test(int x,int y)
                        {
                            bool current=plan.Current(x,y);
                            if(current!=RidgeVision.Current(view,x,y)) throw new Exception("Stale observer coverage");
                            return current;
                        }
                        if(Test(p.X,p.Y)!=visible) throw new Exception("Missing sight transition");
                        Test(far.X,far.Y);
                        for(int id=0;id<map.SiteTotal;id++)
                        {
                            if(map.TrySite(id,out var seam)) Test(seam.X,seam.Y);
                            else
                            {
                                var indication=map.ProspectArea(id);
                                Test(indication.X,indication.Y);
                            }
                        }
                        var ai=new RidgeOpponent();
                        var supply=new SupplyMap(plan,ai.exhausted,(_,_)=>false,ai.reconsider,scratch,new PlanWriter(game));
                        bool Full(RidgeSite site) => view.Units.Any(c=>RidgeStats.Mobile(c.Kind) &&
                            RidgeConvoy.Blocks(site,c.Kind,c.X,c.Y));
                        var clear=new RidgeSite(0,view.Seat,Hull.Tower,
                            p.X,map.Bottom,scale:map.Scale);
                        if(Full(clear)) throw new Exception("Missing open placement control");
                        for(int i=0;i<=SupplyMap.PlacementPasses;i++)
                            if(supply.Occupied(clear)) throw new Exception("Unexpected placement overlap");
                        if(Full(tower)!=occupied || supply.Occupied(tower)!=occupied ||
                            supply.Occupied(works)!=Full(works)) throw new Exception("Wrong mobile placement clearance");
                        bool indexed=count>=threshold;
                        if((sight.Refined>consulted)!=indexed ||
                            !warm && (bodies.Added>placements)!=indexed ||
                            warm && sight.Added!=added) throw new Exception("Missing direct, indexed or warm survey");
                    }
                    finally { scratch.End(); }
                }
                Check(threshold-1,true,true);
                Check(threshold,true,true);
                Check(threshold,true,true,warm:true);
                // Deliberately detached report. A contact remains a
                // physical blocker through both grant transitions.
                eye.Seat=1;
                Check(crew.Length,false,true);
                view.SightMask|=1<<eye.Seat;
                Check(crew.Length,true,true);
                view.SightMask=1<<view.Seat;
                Check(crew.Length,false,true);
                eye.X=p.X+tower.HalfX+clearance;
                Check(crew.Length,false,true);
                eye.X++;
                Check(crew.Length,false,false);
                eye.Seat=view.Seat;
                (eye.X,eye.Y)=p;
                Check(threshold,true,true);
            }
        }

        // Deliberately start from the independent full player projection.
        // Its actor selection performs individual visibility tests, unlike
        // the committed disclosure words used by the controller.
        private static bool SameController(ControllerInput input,DuelView full)
        {
            var v=input.Rules;
            var a=v.Layout;
            var b=full.Layout;
            if(v.IsAllSeatsObserver || v.Seat!=full.Seat || v.Tick!=full.Tick || v.Config!=full.Config ||
                v.HomePad!=full.HomePad || v.HomeFor(full.Seat)!=full.HomePad ||
                input.Patrol && v.HomePads.Where((pad,seat)=>seat!=full.Seat).Any(pad=>pad!=-1) ||
                v.Map!=full.Map || v.Own!=full.Own || v.Fit!=full.Fit || v.NetworkActive!=full.NetworkActive ||
                v.Paired!=full.Paired || v.ActiveMask!=full.ActiveMask || v.FriendlyMask!=full.FriendlyMask ||
                v.HostileMask!=full.HostileMask || v.ControlMask!=full.ControlMask || v.SightMask!=full.SightMask ||
                !v.Participants.SequenceEqual(full.Participants) || v.Contacts.Length!=full.Contacts.Length ||
                input.Foreign!=full.Units.Count(c=>c.Seat!=full.Seat) ||
                input.Patrol!=(full.Config.ReactionTicks!=0 && !full.Config.PlanDue(full.Tick)) ||
                a.Scale!=b.Scale || !a.SameSurvey(b) || !a.SameDeposits(b) ||
                a.OpenMask!=b.OpenMask || a.BuiltMask!=b.BuiltMask || a.ClearedMask!=b.ClearedMask ||
                a.CableMask!=b.CableMask || a.SpanCount!=b.SpanCount) return false;
            for(int i=0;i<a.SpanCount;i++)
                if(a.SpanNearY(i)!=b.SpanNearY(i) || a.SpanFarY(i)!=b.SpanFarY(i)) return false;
            using var diagnostic=input.DiagnosticRows().GetEnumerator();
            for(int i=0;i<v.Contacts.Length;i++)
            {
                var rules=v.Contacts[i];
                if(rules.Sighting!=0 || rules.SeenFrom!=0 || rules.SeenAfter!=0 ||
                    rules.Seat!=v.Seat && rules.HasOwnerFacts || !diagnostic.MoveNext()) return false;
                var row=diagnostic.Current;
                var expected=full.Contacts[i];
                if(row.Id!=expected.Id || row.Seat!=expected.Seat || row.Kind!=expected.Kind ||
                    row.JammerId!=expected.JammerId || !row.SameSighting(expected)) return false;
                if(row.Seat==v.Seat)
                {
                    if(input.Patrol && row.Kind is not (Hull.Scout or Hull.Patrol))
                    {
                        if(row.HasOwnerFacts) return false;
                        continue;
                    }
                    // Independently derive which owners need the first pending
                    // directive. Never copy the tail or presentation stats.
                    expected=expected.Fork();
                    bool head=expected.Kind==Hull.Skimmer || expected.Kind==Hull.Worker &&
                        (expected.Flags&(OrderFlags.Direct|OrderFlags.Append))==0 &&
                        (expected.State==Work.Move || expected.State==Work.Blocked && expected.RouteHeld);
                    expected.Orders=head && expected.Orders.Length>0 ?
                        new[]{expected.Orders[0]} : Array.Empty<Directive>();
                    if(expected.Kind!=Hull.Tower) expected.ActorStats=null;
                    if(input.Patrol) expected.GridHeld=0;
                }
                if(!ReferenceEquals(row.Seal(expected),expected)) return false;
            }
            if(diagnostic.MoveNext() || v.Events.Length!=0 || v.HonourRoll.Length!=0) return false;
            if(input.Patrol) return v.Remaining.Length==0 && v.Residents.Length==0 && v.Passages.Length==0;
            return v.FutureStats.Equals(full.FutureStats) && v.Plan==full.Plan && v.KeepAlloy==full.KeepAlloy && v.KeepRare==full.KeepRare &&
                v.Stock==full.Stock && v.Rare==full.Rare && v.AlloyFraction==full.AlloyFraction &&
                v.RareFraction==full.RareFraction && v.Delivered==full.Delivered &&
                v.DeliveredRare==full.DeliveredRare && v.Doctrine==full.Doctrine && v.Siege==full.Siege &&
                v.NetworkReady==full.NetworkReady && v.NetworkBuilt==full.NetworkBuilt &&
                v.StudyPaidAlloy==full.StudyPaidAlloy && v.StudyPaidRare==full.StudyPaidRare &&
                v.Research==full.Research && v.ResearchSite==full.ResearchSite &&
                v.ResearchTicks==full.ResearchTicks && v.ResearchTotal==full.ResearchTotal &&
                v.PowerSupply==full.PowerSupply && v.PowerDemand==full.PowerDemand && v.PowerUsed==full.PowerUsed &&
                v.ComputeSupply==full.ComputeSupply && v.ComputeDemand==full.ComputeDemand && v.ComputeUsed==full.ComputeUsed &&
                v.GridPriority==full.GridPriority && v.Salvaged==full.Salvaged &&
                v.HomePad==full.HomePad && v.HomeWorks.Equals(full.HomeWorks) &&
                v.Campuses.SequenceEqual(full.Campuses) && v.HomePads.SequenceEqual(full.HomePads) &&
                v.ObservedSeams==full.ObservedSeams && v.Remaining.SequenceEqual(full.Remaining) &&
                v.SurveyTicks.SequenceEqual(full.SurveyTicks) &&
                v.Features.SequenceEqual(full.Features) && v.Passages.SequenceEqual(full.Passages) &&
                v.Residents.SequenceEqual(full.Residents) && v.Wrecks.SequenceEqual(full.Wrecks);
        }

        // Inject failure only after the requested seat has produced outputs.
        // No worker can look up an authoritative actor or issue a command.
        private sealed partial class ControllerBatch
        {
            internal Action<int,Work>? Inspect;
            internal int Discards;
            internal RidgePreparation.Sample Schedule;
            internal Action<Work,Work>? AtJoin;
            partial void Joined()
            {
                Schedule=RidgePreparation.Last;
                AtJoin?.Invoke(work[seats.Rows[0]]!,work[seats.Rows[1]]!);
            }
            internal bool Retired => !active && seats.Count==0 && Scouts.Retired && work.All(item=>item==null ||
                item.Input.Rules==null && item.Plan==null && item.Reactions==0 && !item.Ready &&
                item.Selection.Retired && item.Scratch.Roles.Retired);

            partial void Prepared(int seat,Work item) => Inspect?.Invoke(seat,item);
            partial void Discarded()
            {
                foreach(int seat in seats.Rows)
                {
                    var item=work[seat]!;
                    if(item.Plan!=null || item.Reactions!=0 || item.Ready || !item.Scratch.Roles.Retired)
                        throw new Exception("Failed controller preparation retained a result");
                }
                Discards++;
            }
        }

        internal sealed class PlanningAllocator : IActorAllocator
        {
            internal readonly GridAllocator Storage=new();
            internal bool ShortPick,ShortEyes;
            internal int Picks,Supplies;
            public IActorList<T> AllocateList<T>(int capacity) where T:unmanaged =>
                Storage.AllocateList<T>(capacity);

            public IActorColumn<T> Allocate<T>(int length,bool bits=false) where T:unmanaged
            {
                if(typeof(T)==typeof(RidgeVision.Source) && ShortEyes) { ShortEyes=false; length--; }
                if(typeof(T)==typeof(RidgeOpponent.SupplyRank)) Supplies++;
                if(typeof(T)==typeof(RidgeOpponent.Pick))
                {
                    Picks++;
                    if(ShortPick) { ShortPick=false; length--; }
                }
                return Storage.Allocate<T>(length,bits);
            }
        }

        internal void CheckPreparedControllers(PlanningAllocator allocator,bool reverse,int workers,bool invert,bool fail)
        {
            var full=Enumerable.Range(0,SeatCount).Select(View).ToArray();
            int before=ReportConstructions;
            var initial=SaveState();
            int inputs=Recording!.InputCount;
            var batch=controllerScratch;
            var held=new ControllerInput[SeatCount];
            var visits=new int[SeatCount];
            var picks=new int[SeatCount];
            int failures=0,priorFailures=0;
            const string fault="Injected controller failure";
            void Clean()
            {
                if(!batch.Retired || ReportConstructions!=before || Recording!.InputCount!=inputs ||
                    !SaveState().SequenceEqual(initial))
                    throw new Exception("Controller preparation leaked inputs, memory or tentative orders");
            }
            CandidateKernel=new RidgeCandidateKernel(null,false,false);
            using var schedule=RidgePreparation.Control(workers,invert);
            batch.Inspect=(seat,item)=>
            {
                var oracle=full[seat];
                if(!RidgePreparation.InRange || !item.Ready || !SameController(item.Input,oracle))
                    throw new Exception($"Wrong worker input for controller {seat}");
                held[seat]=item.Input.Retain();
                int count=item.Plan?.PreparedPicks ?? item.Reactions;
                if(item.Plan!=null)
                {
                    try
                    {
                        item.Plan.Issue(seat,default);
                        throw new Exception("A worker had access to the command path");
                    }
                    catch(InvalidOperationException e) when(e.Message=="Controller has not joined.") { }
                }
                foreach(var pick in item.Scratch.Picks.Span.Slice(0,count))
                {
                    if(oracle.ReportedContact(pick.Unit)?.Seat!=seat || pick.Foe!=0 &&
                        (oracle.ReportedContact(pick.Foe) is not Contact target || !oracle.Hostile(target.Seat)))
                        throw new Exception("Worker assigned a private, hidden or friendly target");
                }
                picks[seat]=count;
                if(++visits[seat]<=failures && seat==SeatCount-1)
                {
                    item.Scratch.Picks.Span.Fill(new RidgeOpponent.Pick(-1,-1,true));
                    item.Scratch.Areas.Span.Fill(uint.MaxValue);
                    throw new InvalidOperationException(fault);
                }
            };
            try
            {
                if(fail)
                {
                    allocator.ShortPick=true;
                    try { ThinkControllers(true,reverse); throw new Exception("Short tactical storage was used"); }
                    catch(InvalidOperationException e) when(e.Message=="Incomplete phase column.") { }
                    Clean();
                    failures=2;
                    try { ThinkControllers(true,reverse); throw new Exception("A failed retry reached settlement"); }
                    catch(InvalidOperationException e) when(e.Message==fault) { }
                    Clean();
                    if(visits[^1]!=failures || batch.Discards!=failures)
                        throw new Exception("Expected rollback of both failed controller attempts");
                    Array.Clear(visits,0,visits.Length);
                    priorFailures=failures;
                    failures=1;
                }
                ThinkControllers(true,reverse);
                int distinct=full.SelectMany(view=>view.Units).Select(actor=>actor.Id).Distinct().Count();
                if(batch.PreparedSources!=distinct)
                    throw new Exception($"Repeated or omitted planning work {batch.PreparedSources} vs {distinct}");
                // Compare the actual frozen rows again after ordered settlement
                // and scratch retirement. A fresh copy per observer would pass
                // value equality but fail both the work and identity controls.
                foreach(var input in held)
                    if(!SameController(input,full[input.Rules.Seat]))
                        throw new Exception("Controller settlement changed a retained input");
                var foreign=held.SelectMany(input=>input.Rules.Units.Where(row=>row.Seat!=input.Rules.Seat)).ToArray();
                int actors=foreign.Select(c=>c.Id).Distinct().Count();
                if(batch.ForeignCopies>actors || SeatCount>RidgeCapacity.PairedSeats &&
                    (actors>=foreign.Length || foreign.Distinct().Count()>=foreign.Length))
                    throw new Exception("Foreign contact work grew with observer count");
                Console.WriteLine($"Controller foreign memberships={foreign.Length} actors={actors} copies={batch.ForeignCopies}");
                var sample=batch.Schedule;
                if(sample.Nested!=0 || sample.Blocks!=SeatCount || sample.Requested!=RidgePreparation.Lanes(SeatCount) ||
                    sample.Lanes<1 || sample.Lanes>workers || sample.Failed || sample.Retried!=fail ||
                    !batch.Retired || ReportConstructions!=before || batch.Discards!=priorFailures+failures ||
                    visits.Any(n=>n<1 || n>1+failures) || visits[^1]!=1+failures || picks.Sum()==0)
                    throw new Exception("Controller batch was skipped, repeated or retained");
                Console.WriteLine($"Controller blocks={sample.Blocks} lanes={sample.Lanes} threads={sample.Threads} " +
                    $"reverse={reverse} inverted={invert} retry={sample.Retried} picks={picks.Sum()}");
            }
            finally { batch.Inspect=null; }
        }

        // BOT1. Inject only between preparation and settlement, after the workers
        // return. One allied opening covers mixed proposals and actual withdrawal.
        internal void CheckControllerJoin()
        {
            var batch=controllerScratch;
            var replacement=ControllerView(1);
            if(replacement.Patrol || !Controls(0,1) || !CanSeeThrough(0,1))
                throw new Exception("Expected planning with allied sight and command.");
            void Reject(Action<ControllerBatch.Work,ControllerBatch.Work> change)
            {
                byte[]? expected=null;
                int cursor=-1;
                batch.AtJoin=(first,second)=>
                {
                    change(first,second);
                    expected=SaveState();
                    cursor=Recording!.InputCount;
                };
                try
                {
                    ThinkSelectedControllers(new[]{0,1});
                    throw new Exception("Mixed controller task reached settlement.");
                }
                catch(InvalidOperationException e) when(e.Message=="Incomplete controller cut." ||
                    e.Message=="Expired controller selection.") { }
                finally { batch.AtJoin=null; }
                if(expected==null || !batch.Retired || Recording!.InputCount!=cursor ||
                    !SaveState().SequenceEqual(expected))
                    throw new Exception("Invalid controller work changed commands, memory or claims.");
            }
            Reject((a,b)=>b.Input=a.Input);
            Reject((a,b)=>b.Input=replacement);
            Reject((a,b)=>b.Input=new ControllerInput(b.Input.Rules,true,b.Input.Foreign));
            Reject((a,b)=>(a.Plan,b.Plan)=(b.Plan,a.Plan));
            Reject((a,b)=>
            {
                if(!Apply(1,new Directive(Maneuver.Concede)) || Controls(0,1) || CanSeeThrough(0,1))
                    throw new Exception("Failed to revoke a real grant after preparation.");
            });
        }

        internal void CheckGroupPicks() => RidgeOpponent.CheckGroupPicks(this,View(0));

        internal void CheckRecruitmentSettlement()
        {
            const int seat=0;
            using var log=Scenario.Record(this,watch:true);
            var view=View(seat);
            var home=view.Units.Single(c=>c.Seat==seat && c.Kind==Hull.Base);
            var proposal=new Directive(Maneuver.Train,home.Id,(int)Hull.Patrol);
            var denied=new Directive(Maneuver.Train,home.Id,(int)Hull.Base);
            var before=SaveState();
            var opening=RidgeRecruitment.From(view);
            var scratch=controllerScratch.Single;
            scratch.Begin(this,new ControllerInput(view,false,view.Units.Count(c=>c.Seat!=seat)));
            int ticketId;
            int price=view.Config.Price(Hull.Patrol);
            try
            {
                using var plan=new RidgeOpponent.Decision(view,null,scratch);
                plan.Prepare();
                var offer=plan.Quote(view.ResearchSite);
                if(!AllActiveSeatsReady || price<=0 || opening.Queued!=0 || opening.Live<=0 ||
                    offer.Check(home,Hull.Patrol)!=Standby.Ready || offer.Queued!=0 ||
                    offer.Occupied!=opening.Occupied || log.InputCount!=0 || !before.SequenceEqual(SaveState()))
                    throw new Exception("Preparing a legal purchase changed claims or the command cursor.");

                plan.Bind(BotOrder);
                if(plan.Issue(seat,denied) || log.InputCount!=1 || log.Input(0).Accepted ||
                    !plan.Priced || plan.Alloy!=view.Stock || plan.Roster.Queued!=0 ||
                    plan.Roster.Occupied!=opening.Occupied || !before.SequenceEqual(SaveState()))
                    throw new Exception("A refused purchase changed claims, money or the quote.");

                if(!plan.Issue(seat,proposal) || log.InputCount!=2 || !log.Input(1).Accepted)
                    throw new Exception("The legal purchase reached the writer without acceptance.");
                var current=View(seat);
                var report=RidgeRecruitment.From(current);
                var live=Recruitment(seat);
                var decision=plan.Quote(current.ResearchSite);
                var ticket=current.ReportedContact(home.Id)!.Jobs.Single();
                ticketId=ticket.Id;
                if(ticketId<=0 || ticket.Kind!=Hull.Patrol || ticket.Alloy!=price ||
                    view.Stock-current.Stock!=price || plan.Alloy!=current.Stock ||
                    current.Rare!=view.Rare-ticket.Rare || plan.Rare!=current.Rare)
                    throw new Exception("The actual ticket or charge did not match the accepted purchase.");
                foreach(var claims in new[]{report,live,decision})
                    if(claims.Queued!=1 || claims.Mobile!=opening.Mobile || claims.Housed!=opening.Housed ||
                        claims.Live!=opening.Live || claims.Occupied!=opening.Occupied+1 ||
                        claims.Strength(Hull.Patrol)!=opening.Strength(Hull.Patrol)+1)
                        throw new Exception("A paid ticket did not reserve exactly one matching roster place.");
            }
            finally { scratch.End(); }

            var ally=Recruitment(1);
            if(!Apply(seat,new Directive(Maneuver.Concede)) || InPlay(seat) || !InPlay(1) || Winner>=0)
                throw new Exception("The withdrawal control did not leave a continuing match.");
            foreach(var retired in new[]{Recruitment(seat),RidgeRecruitment.From(View(seat))})
                if(retired.Mobile!=0 || retired.Housed!=0 || retired.Queued!=0 || retired.Occupied!=0 ||
                    retired.SiteClaims!=0)
                    throw new Exception("An inactive seat retained a live, housed, paid or site claim.");
            var retained=Recruitment(1);
            if(retained.Occupied!=ally.Occupied || retained.SiteClaims!=ally.SiteClaims)
                throw new Exception("Withdrawal changed another seat's claims.");

            var history=log.Capture();
            history.Verify();
            var replay=history.Fork(history.EndTick,history.InputCount);
            if(history.InputCount!=3 || !replay.SaveState().SequenceEqual(SaveState()))
                throw new Exception("Recruitment and withdrawal replay changed the settlement.");
            Console.WriteLine($"PASS recruitment settlement seat={seat} ticket={ticketId} price={price} "+
                $"opening={opening.Occupied} inputs={history.InputCount}");
        }

        // A guard can be reassigned to the offensive wave after the economy
        // settles. Its old home-only choice must never suppress the attack.
        internal void CheckChangedRole()
        {
            var v=View(0);
            var map=v.Layout;
            (int X,int Y) Stand(bool home)=>map.MainlandSites(v.HomePad).First(p=>
                map.InHomeland(v.HomePad,p.X,p.Y)==home && RidgeConvoy.Fits(map,Hull.Patrol,p.X,p.Y));
            var local=Stand(true);
            var remote=Stand(false);
            int other=Enumerable.Range(0,SeatCount).First(v.Hostile);
            var guard=new Contact(map.Scale) { Id=1,Seat=0,Kind=Hull.Patrol,
                X=local.X,Y=local.Y,Health=1 };
            var intruder=new Contact(map.Scale) { Id=2,Seat=other,Kind=Hull.Patrol,
                X=remote.X,Y=remote.Y,Health=1 };
            v.Units=new[]{guard,intruder};
            var scratch=controllerScratch.Single;
            scratch.Begin(this,new ControllerInput(v,false,1));
            try
            {
                using var plan=new RidgeOpponent.Decision(v,null,scratch);
                plan.Prepare();
                if(plan.PreparedPicks!=1 || scratch.Picks[0].Foe!=0 || plan.SettledTarget(guard,false)!=intruder)
                    throw new Exception("A stale defensive pick suppressed an attack");
            }
            finally { scratch.End(); }
        }

        internal void ReferenceControllers(bool reverse)
        {
            var inputs=Enumerable.Range(0,SeatCount).Where(InPlay).Select(seat=>
            {
                var report=View(seat);
                return new ControllerInput(report,Config.ReactionTicks!=0 && !Config.PlanDue(Tick),
                    report.Units.Count(c=>c.Seat!=seat));
            }).ToArray();
            if(reverse) Array.Reverse(inputs);
            // Keep the full-report oracle independent of all spatial
            // pruning for sight and construction, even on dense inputs.
            var single=controllerScratch.Single;
            controllerScratch.Scouts.Serial=true;
            single.Sight.Coverage.ForceScan=single.Placement.ForceScan=true;
            try { foreach(var input in inputs) RidgeThink(input); }
            finally
            {
                single.Sight.Coverage.ForceScan=single.Placement.ForceScan=false;
                controllerScratch.Scouts.Serial=false;
            }
        }

        internal (int Batches,int Hints,int Revisions) CheckScoutScratch(bool serial)
        {
            var batch=controllerScratch.Scouts;
            if(!controllerScratch.Retired) throw new Exception("A scout cut retained commands or private contacts");
            batch.Serial=serial;
            // Poison the retired goal, including its cached-miss flag. A
            // legal change of sight or a different seat must not see it.
            var sites=batch.Sites.Span;
            for(int i=0;i<sites.Length;i++)
                sites[i]=new ScoutBatch.Lookout { Side=(sbyte)(i%2==0 ? -1 : 1),Blocked=true };
            return (batch.Batches,batch.Hints,batch.Revisions);
        }

        private sealed partial class ControllerSelection
        {
            internal bool Retired => current==null && used==0 && marked==0 && !retained &&
                Rows.All(c=>c==null) && History.All(p=>p.Cues==null && p.Members==0);
        }

        private sealed partial class RidgeOpponent
        {
            internal sealed partial class RoleArena
            {
                internal bool Retired => !active && rows.All(group=>group==null || group.All(c=>c==null));
                internal Contact[]?[] Snapshot => (Contact[]?[])rows.Clone();
            }
        }

        internal void CheckPlanningStorage()
        {
            var full=View(0);
            var selection=new ControllerSelection();
            var scratch=controllerScratch.Single;
            selection.Begin(full,full.Contacts.Length-1,0);
            var small=selection.Rows;
            selection.End();
            Contact[]?[] Prepare(ControllerInput input)
            {
                if(input.Patrol || !SameController(input,full))
                    throw new Exception("Changed controller membership at a planning boundary");
                scratch.Begin(this,input);
                try
                {
                    using var plan=new RidgeOpponent.Decision(input.Rules,null,scratch);
                    using var reference=new RidgeOpponent.Decision(input.Rules,null);
                    if(!reference.Team.SequenceEqual(plan.Team) || !reference.Seen.SequenceEqual(plan.Seen) ||
                        !reference.Workers.SequenceEqual(plan.Workers) || !reference.Guns.SequenceEqual(plan.Guns) ||
                        !reference.Army.SequenceEqual(plan.Army) || !reference.Scouts.SequenceEqual(plan.Scouts) ||
                        !reference.Producers.SequenceEqual(plan.Producers))
                        throw new Exception("A reused planning role changed actor order");
                    var sites=input.Rules.Units.Where(c=>c.Seat==input.Rules.Seat &&
                        (!RidgeStats.Mobile(c.Kind) || RidgeEconomy.Trainer(c.Kind)));
                    if(!sites.SequenceEqual(plan.Facilities))
                        throw new Exception("The prepared facility list changed the authorized report order");
                    return scratch.Roles.Snapshot;
                }
                finally { scratch.End(); }
            }
            var first=ControllerView(0,selection:selection);
            var rows=selection.Rows;
            var history=selection.History;
            var cold=Prepare(first);
            if(rows==small || rows.Length<full.Contacts.Length || !scratch.Roles.Retired)
                throw new Exception("Short controller storage survived growth or retained a role");
            try { selection.Begin(full,0,0); throw new Exception("Overlapping controller selection accepted"); }
            catch(InvalidOperationException) { }
            selection.End();
            if(!selection.Retired) throw new Exception("A released controller retained a private reference");
            var second=ControllerView(0,selection:selection);
            try { _=first.Rules; throw new Exception("Expired controller saw a later selection"); }
            catch(InvalidOperationException) { }
            try { first.Retain(); throw new Exception("Expired controller stole a later selection"); }
            catch(InvalidOperationException) { }
            var warm=Prepare(second);
            if(rows!=selection.Rows || history!=selection.History || !cold.SequenceEqual(warm))
                throw new Exception("A warm selection or role rebuilt an unchanged buffer");
            selection.End();
            if(!selection.Retired || !scratch.Roles.Retired) throw new Exception("Warm storage was not retired");
            Console.WriteLine($"Reused controller rows={full.Contacts.Length}, role slots={warm.Sum(group=>group!.Length)}");
        }

        internal void CheckControllerReacquisition(int seat,Contact origin)
        {
            var before=View(seat);
            var observed=before.ReportedContact(origin.Id)!;
            var selection=new ControllerSelection();
            var held=ControllerView(seat,selection:selection).Retain();
            selection.End();
            StageReach(origin.Id,(origin.X,origin.Y));
            var lost=ControllerView(seat,selection:selection).Retain();
            selection.End();
            var gap=View(seat);
            StageReach(origin.Id,(observed.X,observed.Y));
            var current=ControllerView(seat,selection:selection);
            var after=View(seat);
            if(lost.Rules.ReportedContact(origin.Id)!=null || after.ReportedContact(origin.Id) is not Contact seen ||
                seen.SameSighting(observed) || !SameController(held,before) || !SameController(lost,gap) ||
                !SameController(current,after) || SameController(held,after))
                throw new Exception("A held controller crossed a same-tick loss or reacquisition");
            selection.End();
            if(!selection.Retired || !SameController(held,before) || !SameController(lost,gap))
                throw new Exception("Selection retirement invalidated a retained disclosure");
        }

        internal void CheckControllerInputs()
        {
            for(int seat=0;seat<SeatCount;seat++)
            {
                int before=ReportConstructions;
                var input=ControllerView(seat);
                if(ReportConstructions!=before) throw new Exception("Controller constructed a viewer report");
                var full=View(seat);
                if(ReportConstructions<=before || !SameController(input,full))
                    throw new Exception($"Controller input differed from seat {seat} at tick {Tick}");
                CheckViewerRows(input.Rules);
                var held=input.Rules.Units;
                var repeat=ControllerView(seat);
                if(controllerScratch.Created!=0 || !SameController(repeat,full) || !SameController(input,full) || held.Length!=repeat.Rules.Units.Length ||
                    held.Zip(repeat.Rules.Units,(a,b)=>a.SharesPresentation(b)).Any(shared=>!shared))
                    throw new Exception("A repeated planning cut lost or rebuilt an unchanged actor");
                // Corrupt only the independent, mutable control. The frozen
                // controller projection can be held across subsequent plans.
                var owner=full.Units.First(c=>c.Seat==seat && (!input.Patrol || c.Kind==Hull.Patrol));
                owner.AttackId^=1;
                if(SameController(input,full)) throw new Exception("Private attack mismatch was accepted");
                owner.AttackId^=1;
                var foreign=full.Units.FirstOrDefault(c=>c.Seat!=seat);
                if(foreign!=null)
                {
                    foreign.Sighting^=1;
                    if(SameController(input,full)) throw new Exception("Wrong private sighting stamp was accepted");
                    foreign.Sighting^=1;
                    foreign.TargetX^=1;
                    if(SameController(input,full)) throw new Exception("Foreign target leak was accepted");
                    foreign.TargetX^=1;
                }
                controllerScratch.Single.Begin(this,input);
                try
                {
                    try { controllerScratch.Single.Begin(this,input); }
                    catch(InvalidOperationException) { continue; }
                    throw new Exception("Overlapping controller scratch was accepted");
                }
                finally { controllerScratch.Single.End(); }
            }
        }
    }

    public static partial class DuelChecks
    {
        private static bool SameReceipt(in MatchInput a,in MatchInput b,bool serial=false) =>
            a.Tick==b.Tick && a.Seat==b.Seat && a.Origin==b.Origin && a.Accepted==b.Accepted &&
            a.Order.Equals(b.Order) && (serial && a.Origin==InputOrigin.Controller && a.Data!=null &&
                new MarchPlan(a.Data).Attempts>0 && b.Data==null ||
                (a.Data??Array.Empty<byte>()).SequenceEqual(b.Data??Array.Empty<byte>()));

        // A deliberately staged mixed batch exercises page boundaries even
        // if this survey's live scout planner does not revise any proposals.
        internal static void PagedScoutInputs()
        {
            var orders=new[]
            {
                new Directive(Maneuver.March,1,RidgeLayout.OriginX,RidgeLayout.SouthY),
                new Directive(Maneuver.March,2,RidgeLayout.OriginX,RidgeLayout.SouthY)
            };
            var journal=new MatchInputJournal();
            journal.Add(new MatchInput(1,0,new Directive(Maneuver.Stop,orders[0].Unit),InputOrigin.Controller,
                true,MarchPlan.Encode(orders.Length,orders)));
            journal.Add(new MatchInput(1,0,orders[1],InputOrigin.Controller,true));
            CheckPagedMarch(journal.Prefix);
            Scenario.ObserveOutcome("paged-scout-inputs",new { Inputs = journal.Prefix.Count });
        }

        // Stage one real controller run across a page edge. Its annotation
        // arrives after the first submission. A paused prefix cannot reveal
        // that later plan, even when the second page subsequently changes.
        private static void CheckPagedMarch(MatchInputs run)
        {
            var first=run[0];
            var lead=new MatchInput(first.Tick,first.Seat,first.Order,first.Origin,first.Accepted);
            var journal=new MatchInputJournal();
            int start=MatchInputJournal.PageSize-1;
            for(int i=0;i<=start;i++) journal.Add(lead);
            var early=journal.Prefix;
            for(int i=1;i<run.Count;i++) journal.Add(run[i]);
            journal.Amend(start,first);
            var complete=journal.Prefix.Slice(start);
            var plan=new MarchPlan(first.Data);
            plan.Check(complete);
            Require(early.Count==start+1 && early[start].Data==null &&
                complete.Zip(run,(a,b)=>SameReceipt(a,b)).All(same=>same) && complete.Count==run.Count,
                "Split scout plan changed the published cursor or a command");

            static void Reject(MatchInputs cut)
            {
                try { new MarchPlan(cut[0].Data).Check(cut); }
                catch(InvalidDataException) { return; }
                throw new InvalidOperationException("Accepted a partial or interrupted scout plan across pages");
            }
            Reject(complete.Slice(0,run.Count-1));
            journal.Amend(start+1,new MatchInput(first.Tick,-1,default,InputOrigin.IdleStep,false));
            Reject(journal.Prefix.Slice(start));
            plan.Check(complete);
        }

        private static void CheckRevisedMarch(RecordedMatch history,int foreign,int worker)
        {
            int first=history.Inputs.FindIndex(row=>row.Origin==InputOrigin.Controller &&
                row.Data!=null && new MarchPlan(row.Data).Attempts>1);
            Require(first>=0,"Missing mixed scout plan");
            var row=history.Input(first);
            int tick=row.Tick;
            var plan=new MarchPlan(row.Data);
            plan.Check(history.Inputs.Slice(first));
            CheckPagedMarch(history.Inputs.Slice(first,plan.Attempts));
            int end=first+plan.Attempts;
            var clip=history.Window(tick,tick,first,first+1);
            Require(clip.InputCount==1 && clip.Input(0).Data==null,"Cut leaked future proposals");
            RecordedMatch.Read(clip.Encode()).Verify();

            foreach(bool interrupt in new[]{true,false})
            {
                var game=history.Open(tick,first).Game;
                using var nested=game.Record();
                int next=first;
                using var stop=new CancellationTokenSource();
                MatchTimeline? prefix=null;
                try
                {
                    history.Timeline.Dispatch(game,ref next,end,stop.Token,()=>
                    {
                        if(next!=first+1) return;
                        prefix=nested.Freeze();
                        if(interrupt) stop.Cancel();
                    });
                }
                catch(OperationCanceledException) when(interrupt && stop.IsCancellationRequested) { }
                Require(next==(interrupt ? first+1 : end) && prefix!=null,"Unexpected scout interrupt position");
                // Delay export until the producer could have amended the prefix.
                var early=prefix!.Export();
                Require(early.Input(0).Data==null,"Nested prefix contains an unfinished plan");
                RecordedMatch.Read(early.Encode()).Verify();
                var captured=RecordedMatch.Read(nested.Capture().Encode());
                captured.Verify();
                Require(captured.InputCount==next-first && (interrupt ? captured.Input(0).Data==null :
                    captured.Input(0).Data!.SequenceEqual(row.Data!)),"Nested plan lost its completion boundary");
                game.BeginPreparedMarch(row.Seat,ReadOnlySpan<Directive>.Empty);
                game.EndPreparedMarch();
            }

            var changed=RecordedMatch.Read(history.Encode());
            void Reject(int offset,int value,string cause)
            {
                var bytes=changed.Input(first).Data!;
                row.Data!.CopyTo(bytes,0);
                BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset),value);
                try
                {
                    var copy=RecordedMatch.Read(changed.Encode());
                    copy.Open(tick,first).Advance(tick,end);
                }
                catch(InvalidDataException) { return; }
                throw new InvalidOperationException("Accepted invalid scout plan: "+cause);
            }
            Reject(0,0,"tag");
            Reject(sizeof(int),history.InputCount+1,"extent");
            Reject(2*sizeof(int),plan[1].Unit,"duplicate");
            Reject(2*sizeof(int),int.MaxValue,"missing actor");
            Reject(2*sizeof(int),foreign,"foreign scout");
            Reject(2*sizeof(int),worker,"non-scout");
        }

        // Two scouts on supported ground share a direct order. Stage a
        // newly observed obstacle between submissions to displace the
        // adjacent cache and challenge the prepared answer on another cut.
        private static void ScoutDirectClearance(Duel game,Directive[] scouts,(int X,int Y) target)
        {
            var source=game.StageRouteSource(0);
            var open=game.TestTravelDeposits(0);
            var (x,y)=target;
            const Hull kind=Hull.Scout;
            var tower=new RidgeSite(0,0,Hull.Tower,x,y,scale:open.Scale);
            var blocked=source.WithSites(source.Structures.Append(tower).ToArray(),source.Supports);
            Require(RidgeConvoy.Fits(open,kind,x,y) && !RidgeConvoy.Fits(blocked,kind,x,y),
                "Staged tower did not change scout clearance");
            var orders=scouts.Select(r=>new Directive(Maneuver.March,r.Unit,x,y)).ToArray();
            var prior=game.PreparedMarchWork;
            game.BeginPreparedMarch(0,orders);
            try
            {
                var batch=game.Navigation.Marches;
                Require(game.PreparedMarchWork.GoalTests==prior.GoalTests &&
                    game.PreparedMarchWork.EndpointTests==prior.EndpointTests &&
                    game.Apply(0,orders[0]),"Direct scout required a detour or speculative destination test");
                var first=game.PreparedMarchWork;
                Require(first.EndpointTests==prior.EndpointTests+1 && first.PreparedFits==prior.PreparedFits &&
                    batch.DestinationFits(open,1,kind,x,y) && game.PreparedMarchWork.PreparedFits==first.PreparedFits,
                    "First scout bypassed clearance or shared its prepared answer with another seat");
                game.StageRouteCutReport(0,blocked);
                Require(!game.Apply(0,orders[1]) && game.PreparedMarchWork.PreparedFits==first.PreparedFits &&
                    game.PreparedMarchWork.EndpointTests==first.EndpointTests+1 &&
                    game.PreparedMarchWork.Used==first.Used,"Changed report reused a clear scout destination");
                game.StageRouteCutReport(0,source);
                var intervening=game.PreparedMarchWork;
                Require(game.Apply(0,orders[1]) && game.PreparedMarchWork.PreparedFits==first.PreparedFits+1 &&
                    game.PreparedMarchWork.EndpointTests==intervening.EndpointTests &&
                    game.PreparedMarchWork.Used-prior.Used==orders.Length &&
                    orders.All(o=>game.DeliveredTurns(o.Unit).SequenceEqual(new[]{target})),
                    "Interrupted direct scout commands failed to share point clearance or changed turns");
            }
            finally { game.StageRouteCutReport(0,source); game.EndPreparedMarch(); }
            foreach(var order in orders) Order(game,0,Maneuver.Stop,order.Unit);
        }

        // Physical trails can solve a whole fresh scouting sweep without
        // reaching a building corner. Stage a short file behind a real
        // headquarters so sharing the final turn has an independent witness.
        private static void ScoutCornerClearance(RidgeMap survey)
        {
            var game=CapacityGame(survey:survey);
            CapacityStart(game);
            var view=game.View(0);
            var map=view.Layout;
            var home=new RidgeSite(Own(game,0,Hull.Base));
            const Hull kind=Hull.Scout;
            int gap=map.Scale.Gap(kind,kind)+1;
            int wall=map.Scale.Wall(kind);
            bool Vacant((int X,int Y) p) => RidgeConvoy.Fits(map,kind,p.X,p.Y) &&
                !view.Units.Any(c=>RidgeStats.Mobile(c.Kind) &&
                    (long)(p.X-c.X)*(p.X-c.X)+(long)(p.Y-c.Y)*(p.Y-c.Y)<
                        (long)map.Scale.Gap(kind,c.Kind)*map.Scale.Gap(kind,c.Kind));
            foreach(int sign in new[]{1,-1})
            for(int y=-home.LocalHalfY;y<home.LocalHalfY;y+=gap)
            {
                int reach=sign*(home.LocalHalfX+gap);
                var file=new[]{home.ToWorld(-reach,y),home.ToWorld(-reach-sign*gap,y)};
                var middle=home.ToWorld(-reach-sign*(gap/2),y);
                var approach=home.ToWorld(reach,y+gap);
                var end=home.ToWorld(reach,y);
                if(!Vacant(end) || !Vacant(approach) || file.Any(p=>!Vacant(p) ||
                    !RidgeConvoy.Clear(map,kind,p.X,p.Y,middle.X,middle.Y) ||
                    !map.GroundPassage(p.X,p.Y,end.X,end.Y,wall,wall) ||
                    RidgeConvoy.Clear(map,kind,p.X,p.Y,end.X,end.Y) ||
                    RidgeConvoy.Plan(map,kind,p.X,p.Y,end.X,end.Y)==null)) continue;
                var orders=file.Select(p=>new Directive(Maneuver.March,
                    game.StageScaleActor(0,kind,p),end.X,end.Y)).ToArray();
                ScoutDirectClearance(game,orders,middle);
                var prior=game.PreparedMarchWork;
                using var log=Scenario.Record(game,watch:true);
                // Prime the current district through normal player orders.
                // Different goals prevent reusing a complete earlier path.
                foreach(var order in orders)
                {
                    Order(game,0,Maneuver.March,order.Unit,approach.X,approach.Y);
                    Order(game,0,Maneuver.Stop,order.Unit);
                }
                game.BeginPreparedMarch(0,orders);
                try
                {
                    foreach(var order in orders)
                        Require(game.Submit(0,order,InputOrigin.Controller),"Scout detour refused");
                }
                finally { game.EndPreparedMarch(); }
                var work=game.PreparedMarchWork;
                Require(work.Used-prior.Used==orders.Length && work.PreparedFits-prior.PreparedFits==orders.Length &&
                    work.GoalHits>prior.GoalHits && work.ApproachHits>prior.ApproachHits,
                    $"Missing scout corner reuse {work.Used}/{work.PreparedFits}/{work.GoalHits}/"+
                    $"{work.ApproachTests}/{work.ApproachHits} guided={work.Guided}");
                game.Step();
                var history=RecordedMatch.Read(log.Capture().Encode());
                var cursor=history.Open(history.StartTick,0);
                cursor.Advance(history.EndTick,history.InputCount);
                var replay=cursor.Game.PreparedMarchWork;
                Console.WriteLine($"Scout turn uses={work.Used-prior.Used} directed={work.ApproachTests}/{work.ApproachHits}");
                Require((work.Used-prior.Used,work.PreparedFits-prior.PreparedFits,
                    work.GoalHits-prior.GoalHits,work.ApproachHits-prior.ApproachHits)==
                    (replay.Used,replay.PreparedFits,replay.GoalHits,replay.ApproachHits) &&
                    game.SaveState().SequenceEqual(cursor.Game.SaveState()),"Scout detour replay changed work or outcome");
                return;
            }
            throw new InvalidOperationException("No supported scout approach around the headquarters");
        }

        // Exercise a packed, moving roster. The first scout has a real
        // crossing duty, so an unconditionally issued preview would be wrong.
        private static void ScoutCommandBatches()
        {
            int sight=GridField("Scout.sightMm");
            var field=RidgeConfig.Setting(sight);
            int speed=GridField("Worker.speedMm");
            var haul=RidgeConfig.Setting(speed);
            int interval=RidgeConfig.Setting(GridField("thinkTicks")).Min;
            // Keep four indexed cohorts per seat for the serial/planner comparison.
            var rules=CapacityRules(("thinkTicks",interval),("capacity",4*Duel.IndexedRoster));
            var map=RidgeMap.Generate(ScenarioRules.DefaultSeed,false);
            ScoutCornerClearance(map);
            var game=new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,rules,true,map);
            CapacityStart(game);
            // Compact scout ranks give the live planner repeated destination
            // requests. The wide crossfire columns space these observers apart.
            game.StageWatchRoster(game.SeatCount*rules.Capacity,false);
            int eye=Own(game,0,Hull.Scout).Id;
            Order(game,0,Maneuver.Stop,eye);
            Order(game,0,Maneuver.Operate,eye,(int)FieldOp.Service);
            var serial=game.CaptureCheckpoint().Restore();
            // The state fingerprint excludes each observer's acquisition
            // history. Begin both route planners at the same private cut.
            void CheckReports(string point,bool stateOnly=false)
            {
                for(int seat=0;seat<game.SeatCount;seat++)
                {
                    var live=game.View(seat);
                    var restored=serial.View(seat);
                    var actual=ObservationBytes(live);
                    var expected=ObservationBytes(restored);
                    if(actual.AsSpan().SequenceEqual(expected)) continue;
                    int at=0;
                    while(at<Math.Min(actual.Length,expected.Length) && actual[at]==expected[at]) ++at;
                    int sightings=live.Units.Count(row=>!row.SameSighting(restored.ReportedContact(row.Id)));
                    string difference=$"{point} at tick {game.Tick}, seat {seat}, byte {at}, "+
                        $"lengths {actual.Length}/{expected.Length}, differing sightings {sightings}";
                    if(stateOnly) Console.WriteLine("State-only disclosure difference "+difference);
                    else throw new InvalidOperationException("Prepared route changed private disclosure "+difference);
                }
            }
            CheckReports("before restoring knowledge",stateOnly:true);
            serial.RestoreKnowledge(game.CaptureKnowledge());
            CheckReports("before planning");
            Require(game.StagedSource && serial.StagedSource && serial.SourceSeed==game.SourceSeed,
                "Serial planning lost its staged roster origin");
            serial.CheckScoutScratch(true);
            var allocator=new Duel.PlanningAllocator();
            using(var lease=game.OwnActorColumns(allocator))
            using(var log=Scenario.Record(game,watch:true))
            using(var reference=Scenario.Record(serial,watch:true))
            {
                game.CheckPlanningStorage();
                var beforeRoutes=game.PreparedMarchWork;
                var beforeSerial=serial.PreparedMarchWork;
                int compared=0,first=0,firstSupplies=0;
                byte[]? moved=null;
                // The starting speed can equal the upper limit. Plan at
                // the adjacent legal value before restoring the opening
                // settings, so the final change must be a real edit.
                int adjacent=haul.Max-haul.Step;
                if(adjacent==rules[speed]) adjacent=haul.Min+haul.Step;
                int firstSpeed=rules[speed]==haul.Min ? haul.Max : haul.Min;
                int secondSpeed=firstSpeed==haul.Min ? haul.Max : haul.Min;
                foreach(var (value,velocity) in new[]{(rules[sight],rules[speed]),(field.Max,firstSpeed),
                    (field.Min,secondSpeed),(field.Max,adjacent),(rules[sight],rules[speed])})
                {
                    if(compared!=0)
                    {
                        for(int i=1;i<interval;i++) { game.Step(); serial.Step(); }
                        foreach(var side in new[]{game,serial})
                        {
                            var edit=new Directive(Maneuver.Tune,sight,value,side.ConfigRevision);
                            Require(side.Apply(0,edit),"Live scout sight edit refused");
                            var before=side.SaveState();
                            Require(!side.Apply(0,edit) && before.SequenceEqual(side.SaveState()),
                                "Stale sight edit changed a prepared match");
                            int prior=side.Config[speed],revision=side.ConfigRevision;
                            Require(prior!=velocity && side.Apply(0,new Directive(Maneuver.Tune,speed,velocity,revision)) &&
                                side.ConfigRevision==revision+1 && side.Config[speed]==velocity,
                                $"Worker speed edit {prior} to {velocity} failed at tick {side.Tick}, revision {revision}");
                            // The type edit already reset any scoped speed.
                            // A fresh revision alone cannot make a repeat valid.
                            before=side.SaveState();
                            int fresh=side.ConfigRevision;
                            Require(!side.Apply(0,new Directive(Maneuver.Tune,speed,velocity,fresh)) &&
                                before.SequenceEqual(side.SaveState()),"Repeated worker speed changed the match");
                            int outside=velocity==haul.Min ? haul.Min-haul.Step : haul.Max+haul.Step;
                            Require(!side.Apply(0,new Directive(Maneuver.Tune,speed,outside,fresh)) &&
                                before.SequenceEqual(side.SaveState()),$"Invalid worker speed {outside} changed the match");
                        }
                    }
                    Require(rules.PlanDue(game.Tick) && game.Config[sight]==value && game.Config[speed]==velocity,
                        "Missed planning boundary or live sight and haul settings");
                    bool reverse=value==field.Min;
                    game.WatchTick(reverse);
                    serial.WatchTick(reverse);
                    Require(log.InputCount==reference.InputCount && game.SaveState().SequenceEqual(serial.SaveState()),
                        "Scout batch changed receipts or first movement");
                    for(int i=compared;i<log.InputCount;i++)
                        Require(SameReceipt(log.Input(i),reference.Input(i),serial:true),$"Scout order or refusal changed at {i}");
                    // A solo bot is a private observer, never a network player.
                    CheckReports("after planning");
                    if(compared==0)
                    {
                        moved=game.SaveState();
                        first=game.Tick;
                        firstSupplies=allocator.Supplies;
                        if(game.View(0).Layout.FreePlacement)
                            Require(firstSupplies>0,"Supply ranks bypassed the planning allocator");
                    }
                    else Require(firstSupplies==allocator.Supplies,"Worker edits rebuilt the supply buffers");
                    compared=log.InputCount;
                    game.CheckScoutScratch(false);
                }
                var work=game.CheckScoutScratch(false);
                var routes=game.PreparedMarchWork;
                Console.WriteLine($"Scout batches={work.Batches} hints={work.Hints} revised={work.Revisions} used={routes.Used} "+
                    $"endpoints={routes.EndpointTests}/{routes.EndpointHits} preparedFits={routes.PreparedFits} goals={routes.GoalTests}/{routes.GoalHits} "+
                    $"approaches={routes.ApproachTests}/{routes.ApproachHits}");
                Require(work.Batches>0 && work.Hints>work.Batches && work.Revisions>0 && routes.Used>0 &&
                    serial.CheckScoutScratch(true).Batches==0 && serial.PreparedMarchWork.Used==0,
                    "Missing scout batch, route consumption, revision or serial control");
                // SurveyLeg can choose exclusively straight approaches. In
                // that case the first *command* tests the goal. The corner
                // control above independently requires the solver's goal hits.
                var single=serial.PreparedMarchWork;
                static long Checks(Duel.MarchWork w) => w.PreparedFits+w.EndpointTests+w.EndpointHits;
                Require(routes.PreparedFits>beforeRoutes.PreparedFits &&
                    Checks(routes)-Checks(beforeRoutes)==Checks(single)-Checks(beforeSerial),
                    $"Scout checks differed from serial demand or never shared clearance "+
                    $"({routes.PreparedFits} prepared, {single.EndpointTests}/{single.EndpointHits} serial)");
                var history=log.Capture();
                history.Verify();
                reference.Capture().Verify();
                // The deployed scout has crossing duties. A replay that merely
                // groups adjacent march commands can lose the rest of its plan.
                var lead=history.Inputs.First(row=>row.Origin==InputOrigin.Controller && row.Data!=null &&
                    new MarchPlan(row.Data).Attempts>1);
                CheckRevisedMarch(history,Own(game,1-lead.Seat,Hull.Scout).Id,Own(game,lead.Seat,Hull.Worker).Id);
                var mixed=RecordedMatch.Read(history.Encode()).Open(history.StartTick,0);
                mixed.Advance(history.EndTick,history.InputCount);
                var replay=mixed.Game.PreparedMarchWork;
                Require((routes.Hints,routes.Groups,routes.Prepared,routes.PreparedFits,routes.Used)==
                    (replay.Hints,replay.Groups,replay.Prepared,replay.PreparedFits,replay.Used),
                    $"Revised scout plan live {routes.Hints}/{routes.Groups}/{routes.Prepared}/{routes.PreparedFits}/{routes.Used} "+
                    $"replay {replay.Hints}/{replay.Groups}/{replay.Prepared}/{replay.PreparedFits}/{replay.Used}");
                var cursor=history.Open(game.Tick);
                cursor.Seek(first);
                Require(cursor.Game.SaveState().SequenceEqual(moved!),"Scout seek lost first movement");
                cursor.Seek(game.Tick);
                Require(cursor.Game.SaveState().SequenceEqual(game.SaveState()),"Scout seek lost live sight edits");
            }
            Require(allocator.Storage.Live==0,"Native scout storage survived its owner");
            Scenario.ObserveOutcome("scout-command-batches",new { game.SeatCount, game.Tick });
        }

        internal static void ControllerInputs()
        {
            using var timing=Scenario.MeasureTiming("CONTROLLER_INPUTS");
            PagedScoutInputs();
            static void Compare(Duel source,bool reverse,int workers,bool invert,bool fail=false,string? predicate=null)
            {
                var origin=source.CaptureCheckpoint();
                var actual=origin.Restore();
                var expected=origin.Restore();
                var allocator=new Duel.PlanningAllocator();
                actual.CheckControllerInputs();
                var lease=actual.OwnActorColumns(allocator);
                using(lease)
                {
                    using var log=Scenario.Record(actual,watch:true);
                    using var reference=Scenario.Record(expected,watch:true);
                    var denied=new Directive(Maneuver.Train,Own(actual,0,Hull.Base).Id,(int)Hull.Base);
                    Require(!actual.Submit(0,denied,InputOrigin.Controller) &&
                        !expected.Submit(0,denied,InputOrigin.Controller) && log.InputCount==1 && !log.Input(0).Accepted,
                        "Missing denied purchase before the planning cut");
                    actual.CheckPreparedControllers(allocator,reverse,workers,invert,fail);
                    expected.ReferenceControllers(reverse);
                    Require(log.InputCount==reference.InputCount && actual.SaveState().SequenceEqual(expected.SaveState()),
                        "Controller changed the input count or resulting state");
                    int decisions=0,attacks=0;
                    for(int i=0;i<log.InputCount;i++)
                    {
                        var a=log.Input(i);
                        var b=reference.Input(i);
                        Require(SameReceipt(a,b),
                            $"Controller command, refusal or memory changed at input {i}");
                        if(a.Origin==InputOrigin.Decision) decisions++;
                        if(a.Accepted && a.Origin==InputOrigin.Controller && a.Order.Action==Maneuver.Attack) attacks++;
                    }
                    Require(decisions==actual.SeatCount && attacks>0,"Missing live planning or patrol attack");
                    log.Capture().Verify();
                    reference.Capture().Verify();
                }
                Require((lease.AttachedColumns&Duel.ColumnUse.Planning)!=0 &&
                    (lease.WrittenLists&Duel.ColumnUse.Planning)!=0 && allocator.Picks>=source.SeatCount &&
                    allocator.Storage.Live==0,"Missing or unreleased planning columns or seat list");
                if(predicate!=null)
                    Scenario.ObserveOutcome(predicate,new { Reverse = reverse, Workers = workers, Invert = invert,
                        Fail = fail, actual.SeatCount, allocator.Picks,
                        Opening = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(origin.State)) });
            }

            var match=ActiveRoster(100,RidgeCapacity.Participants,2);
            var multi=match.Fork(match.StartTick,0);
            multi.CheckChangedRole();
            var allies=MatchFixtures.Create(multi.SeatCount,teamSize:2,sight:true,control:true);
            using(var grants=Scenario.Record(allies))
            {
                void CheckGrantedStations(bool opening)
                {
                    var views=Enumerable.Range(0,allies.SeatCount).Select(i=>allies.View(i)).ToArray();
                    foreach(var v in views)
                    foreach(int pad in v.Layout.Homelands)
                    {
                        var row=v.Features[v.Layout.ServiceId(pad)];
                        bool occupied=false,eye=false;
                        foreach(var owner in views)
                        {
                            if(owner.HomePad!=pad) continue;
                            occupied=true;
                            if(owner.Seat==v.Seat || !opening && (v.SightMask&(1<<owner.Seat))!=0) eye=true;
                        }
                        Require(row.RelaySight==eye && (!eye || row.Seen && row.Health>0 && !row.HostileRelay) &&
                            (occupied && (!opening || eye) || row.Equals(default(RidgeFeature))),
                            $"Incorrect relay visibility at pad {pad} for seat {v.Seat}, opening {opening}");
                    }
                }
                CheckGrantedStations(true);
                CommitRoster(allies);
                CheckGrantedStations(false);
                allies.CaptureCheckpoint().Restore().CheckRecruitmentSettlement();
                grants.Capture().Verify();
                allies.CheckGroupPicks();
                allies.CheckControllerJoin();
                grants.Capture().Verify();
                Scenario.ObserveOutcome("ally-relay-and-command-join",
                    new { allies.SeatCount, allies.Tick, grants.InputCount });
            }
            multi.CheckSurveyReuse();
            Scenario.ObserveOutcome("changed-role-and-survey-reuse",new { multi.SeatCount, multi.Tick });
            var dense=ActiveRoster(multi.SeatCount*Duel.SurveyThreshold,multi.SeatCount,2);
            dense.Fork(dense.StartTick,0).CheckObserverRetry();
            Scenario.ObserveOutcome("dense-observer-retry",new { dense.Seed, dense.StartTick });
            Compare(dense.Fork(dense.StartTick,0),false,2,true,true,predicate:"dense-fallback");
            Compare(multi,false,1,false,predicate:"normal-one-worker");
            Compare(multi,false,2,true,true,predicate:"normal-failed-worker");
            Compare(multi,true,multi.SeatCount,false,predicate:"reverse-many-workers");
            Compare(multi,true,1,true,predicate:"reverse-one-worker");
            var rules=Preset((GridField("thinkTicks"),30),(GridField("reactionTicks"),15),(GridField("fog"),1));
            var patrol=new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,rules,true);
            CapacityStart(patrol);
            patrol.CheckFixedOptics();
            const string predicate="patrol-decision-boundary-and-reacquisition";
            int startTick=patrol.Tick;
            Contact home;
            using(Scenario.TimedGameplay(patrol,predicate))
            {
                Until(patrol,rules.ThinkTicks,()=>rules.PatrolDue(patrol.Tick) && !rules.PlanDue(patrol.Tick),
                    "Patrol did not reach its own decision boundary");
                home=Own(patrol,1,Hull.Patrol);
                PatrolContact(patrol,0);
            }
            Compare(patrol,false,2,true,true);
            patrol.CheckControllerReacquisition(0,home);
            Scenario.ObserveOutcome(predicate,new { StartTick = startTick, EndTick = patrol.Tick,
                PatrolDue = rules.PatrolDue(patrol.Tick), PlanDue = rules.PlanDue(patrol.Tick), ForeignGuard = home.Id });
            ScoutCommandBatches();
            timing.Report(true);
            Console.WriteLine("PASS committed controller inputs, private references, ordered attacks, memory and replay");
        }
    }
}
