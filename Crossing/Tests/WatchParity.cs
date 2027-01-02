#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Exercise the same Watch entry point as the player. The
        // reference consumes neither playback time nor observer requests.
        internal static void WatchParity()
        {
            OverviewChecks();
            HudRowsChecks();
            OrdinaryRecording();
            foreach (Side west in new[] { Side.FarShore, Side.Custodians })
            {
                bool compact = west == Side.Custodians;
                var board=RidgeMap.Generate(68231, compact).WithPrivateDeposits();
                int starts=compact ? board.PairedDrawCount-1 : 0;
                // Enter from an existing no-fog sandbox preset. Neither
                // changing it in place nor passing it to either AI is valid.
                var saved = Preset((GridField("fog"), 0));
                var watch = Scenario.Watch(west, saved, board, starts);
                var reference = Scenario.Open(Arena.Ridge, west, Side.FarShore,
                    Preset((GridField("fog"), 1)), false, board, starts);
                Require(watch.Tick == 0 && !saved.Fog, "Observer changed the preset or advanced on open");
                var observed = new[] { new SeatReceiver(), new SeatReceiver() };
                var expectedSeats = new[] { new SeatReceiver(), new SeatReceiver() };
                long credit = 0;
                int pairs = 0;
                void Check(int tenth, int micros)
                {
                    watch.SpeedTenths = tenth;
                    credit += (long)micros * tenth * Duel.Rate;
                    int expected = (int)(credit / 10000000);
                    watch.Advance(micros);
                    string label = $"{west}, rate {tenth}/10, tick {expected}";
                    Require(watch.Tick == expected && watch.SpeedTenths == tenth, label + " lost time");
                    while (reference.Tick < expected)
                    {
                        reference.Think(0);
                        reference.Think(1);
                        Require(reference.AllActiveSeatsReady && reference.Winner < 0, label + " reference stopped");
                        reference.Step();
                    }
                    if (expected == 0) return;
                    // Each observation is bracketed by a look at the other
                    // side. A saved snapshot must survive that operation.
                    var a = watch.Observe(0);
                    var all = watch.Display(RidgeWatch.All,out var first,out var second);
                    var b = watch.Observe(1);
                    CheckLedger(all,first);
                    Require(second.HasValue,label+" missing paired ledger");
                    CheckLedger(b,second.GetValueOrDefault());
                    Require(all.Tick == expected && all.Units.Any(c => c.Seat == 0) &&
                        all.Units.Any(c => c.Seat == 1), label + " incomplete all-seat view");
                    foreach (var v in new[] { a, b })
                    {
                        int seat = ReferenceEquals(v, a) ? 0 : 1;
                        var shown = watch.Display(seat,out var ledger,out var other);
                        Require(other==null && ledger.Seen==v.WatchCounts.Seen,label+" exposed another ledger");
                        CheckLedger(v,ledger);
                        Require(shown.EffectsThrough == v.EventSerial && shown.Events.SequenceEqual(v.Events),
                            label + $" retained old cues or changed the history for seat {seat}");
                        Require(v.Seat == seat && v.Config.Fog && v.HomeFor(1-v.Seat) < 0 &&
                            v.Units.All(c => c.Seat == seat), label + " leaked rival");
                        Require(observed[seat].Read(v).SequenceEqual(expectedSeats[seat].Read(reference.View(seat))),
                            label + $" changed seat {seat} after looking");
                    }
                    if (pairs == 0)
                        RejectSeat(() => observed[0].Read(b), "rival packet in a Watch seat stream");
                    Require(watch.Tick == expected && !saved.Fog, label + " observation changed state");
                    pairs++;
                }
                // One second per hold. Changing the speed mid-frame below
                // also tests fractional carry over all 71 slider positions.
                foreach (int speed in new[] { 10, 11, 80 })
                    for (int n = 0; n < 50; n++) Check(speed, 20000);
                for (int speed = 10; speed <= 80; speed++) Check(speed, 13789);
                Check(10, 0);
                string predicate=compact?"observer-parity/Custodians-compact":"observer-parity/FarShore-wide";
                Scenario.ObserveOutcome(predicate,new { Faction=west.ToString(),Compact=compact,Board=board.Code,
                    WatchTick=watch.Tick,ReferenceTick=reference.Tick,PairedReports=pairs },
                    casePrefix:"SITING.DuelChecks.WatchParity");
                Console.WriteLine($"PASS Observer parity {west} board={board.Code} ticks={watch.Tick} pairedReports={pairs} rates=71");
            }
        }

        private static void CheckLedger(DuelView v,RidgeWatchLedger ledger)
        {
            var home=v.Units.FirstOrDefault(c=>c.Seat==v.Seat && c.Kind==Hull.Base && c.Health>0 && c.BuildTicks==0);
            Require(ledger.Seat==v.Seat && ledger.Own==v.Own &&
                ledger.Stock==v.Stock && ledger.Rare==v.Rare && ledger.AlloyFraction==v.AlloyFraction &&
                ledger.RareFraction==v.RareFraction && ledger.HomePad==v.HomePad &&
                ledger.Workers==v.Units.Count(c=>c.Seat==v.Seat && c.Kind==Hull.Worker) &&
                ledger.Deployed==v.Units.Count(c=>c.Seat==v.Seat && c.Kind!=Hull.Worker && RidgeStats.Mobile(c.Kind)) &&
                ledger.HasHome==(home!=null) && ledger.HomeX==(home?.X ?? 0) && ledger.HomeY==(home?.Y ?? 0),
                "Compact Watch ledger disagrees with the displayed cut.");
        }

        private static void OverviewChecks()
        {
            var site=new Contact { Id=42,Kind=Hull.Depot,Health=1,BuildTicks=1,Pad=3 };
            var idle=new Contact { Id=41,Kind=Hull.Worker,State=Work.Idle,Health=1 };
            var builder=new Contact { Id=4,Kind=Hull.Worker,State=Work.Build,Pad=3,Health=1,FoundationId=42 };
            var rival=new Contact { Seat=1,Id=7,Kind=Hull.Worker,State=Work.Build,Pad=3,Health=1,FoundationId=42 };
            var queue=new Contact { Id=2,Kind=Hull.Base,Health=1,Queued=1,State=Work.Blocked,Maintain=1,
                Jobs=new[] { new Job { Kind=Hull.Scout,Alloy=12,Rare=3 } } };
            var map=RidgeMap.Reference.WithSites(Array.Empty<RidgeSite>());
            RidgeSeatOverview Overview(RidgeMap board,params Contact[] rows) =>
                new RidgeSeatOverview(new DuelView { Layout=board,Units=rows }.WithRoster(RidgeRoster.Pair(Side.Custodians,Side.FarShore,false)));
            var first=Overview(map,site,rival,idle,queue,builder);
            var next=Overview(map,site,rival,idle,queue);
            var order=new System.Collections.Generic.List<int>();
            var picked=first.SelectedRows(new System.Collections.Generic.HashSet<int> { 4,7,42,2,9 },order);
            Require(first.HasBuilder(site) && !first.HasBuilder(site.Pad) && first.Unstaffed==null &&
                first.BuildingDepot && first.Workers==2 && first.Idle==1 && first.Roster.Queued==1 &&
                first.TrainingScout && first.QueuedAlloy==12 && first.QueuedRare==3 && first.Blocked==queue &&
                first.Home==queue && first.PreferredWorker==idle.Id && first.Waiting && first.Waits==1 &&
                first.Warning==queue && order.SequenceEqual(new[] {0,3,4}) && picked.Count==3 &&
                picked.Allied==0 && picked.Follow==site,
                "Builder after its site, live jobs or selected report order changed.");
            picked=first.SelectedRows(new System.Collections.Generic.HashSet<int> { 4,42 },order);
            Require(order.SequenceEqual(new[] {0,4}) && picked.Count==2 && picked.Follow==site,
                "Sparse selection lost authorized report order.");
            Require(!next.HasBuilder(site) && next.Unstaffed==site && next.PausedDepot==site.Id &&
                !next.BuildingDepot && first.HasBuilder(site),"Same-tick cut reused a rival or removed builder.");
            var dead=new Contact { Id=5,Kind=Hull.Worker,State=Work.Build,Pad=3,Health=0,FoundationId=42 };
            var pads=Overview(RidgeMap.Reference,dead,site);
            Require(!Overview(map,dead,site).HasBuilder(site) && pads.HasBuilder(site.Pad) &&
                pads.HasBuilder(site) && pads.Building(site.Pad)==site && !pads.HasBuilder(site.Pad+1),
                "Changed fixed-pad or free-placement casualty semantics.");
        }

        // Synthetic viewer cuts exercise the HUD's independent reduction,
        // including partial publication and mutable negative controls. Compare
        // with a cold ordered filter, never the cached rows themselves.
        private static void HudRowsChecks()
        {
            var groups=new RidgeHudRows();
            var roster=RidgeRoster.Pair(Side.Custodians,Side.FarShore,false);
            DuelView Publish(DuelView.ContactRows rows,int seat=0,bool audience=false)
            {
                var view=new DuelView { Seat=seat,IsAllSeatsObserver=audience }.WithRoster(roster);
                view.Publish(rows);
                return view;
            }
            void Check(DuelView view,bool dirty,int visits=-1)
            {
                bool changed=groups.Read(view);
                Require(changed==dirty && (visits<0 || groups.Visits==visits),
                    $"HUD invalidation expected dirty={dirty} visits={visits}, observed dirty={changed} visits={groups.Visits}");
                var all=Enumerable.Range(0,view.Units.Length);
                Require(groups.Structures.SequenceEqual(all.Where(i=>!RidgeStats.Mobile(view.Units[i].Kind))) &&
                    groups.Layer(true).SequenceEqual(all.Where(i=>view.Units[i].Seat==view.Seat && view.Units[i].Health>0)) &&
                    groups.Layer(false).SequenceEqual(all.Where(i=>view.Units[i].Seat!=view.Seat && view.Units[i].Health>0)),
                    "HUD lost report order, retained a casualty or mixed seats");
            }
            var entries=new[]
            {
                new Contact { Id=7,Seat=1,Kind=Hull.Worker,Health=1 },
                new Contact { Id=9,Kind=Hull.Dock,Health=2 },
                new Contact { Id=2,Seat=1,Kind=Hull.Depot,Health=0 },
                new Contact { Id=4,Kind=Hull.Worker,Health=1 }
            };
            var initial=Publish(new DuelView.ContactRows(null,entries,entries.Length,0));
            Check(initial,true,entries.Length);
            Check(initial,false,0);
            Check(initial.WithEvents(Array.Empty<BattleEvent>()),false,0);
            DuelView Edit(DuelView prior,int hp,int heading,Hull kind=Hull.Dock) =>
                Publish(new DuelView.ContactRows(prior.Units,
                    new[] { new Contact { Id=9,Kind=kind,Health=hp,Heading=heading } },
                    entries.Length,0,new[] { 1 },1));
            var damaged=Edit(initial,1,0);
            Check(damaged,false,1);
            var turned=Edit(damaged,1,1);
            Check(turned,true,1);
            var removed=Edit(turned,0,1);
            Check(removed,true);
            Check(Edit(removed,1,0,Hull.Worker),true);
            Check(turned,true,entries.Length); // rewind without a linked basis
            Check(Publish(turned.Units,1),true);
            Check(Publish(turned.Units,0,true),true);
            Check(Publish(turned.Units),true);
            var draft=new DuelView { Units=new[] { entries[3] } }.WithRoster(roster);
            Check(draft,true,1);
            draft.Units=Array.Empty<Contact>();
            Check(draft,true,0);
            Check(initial,true,entries.Length);
            // Explicit invalid control after binding a complete directory.
            draft.Seat=roster.Count;
            draft.Units=entries;
            Require(groups.Read(draft) && groups.Report==null &&
                groups.Structures.Count+groups.Layer(true).Count+groups.Layer(false).Count==0,
                "Missing viewer retained private HUD rows");
            Check(initial,true,entries.Length);
            groups.Clear();
            Require(groups.Report==null && groups.Structures.Count+groups.Layer(true).Count+groups.Layer(false).Count==0,
                "Revoked HUD retained contacts");
        }

        private static void OrdinaryRecording()
        {
            const int seed=76039;
            long listening=0;
            foreach (int invalid in new[] { -1, RidgeMap.Reference.PairedDrawCount })
            {
                try
                {
                    _ = new RidgeWatch(Side.FarShore, RidgeConfig.Standard, RidgeMap.Reference, invalid);
                    throw new InvalidOperationException("Invalid paired draw accepted.");
                }
                catch (ArgumentOutOfRangeException e) when (e.ParamName == "deployments") { }
            }
            foreach(bool lobby in new[] {false,true})
            {
                var west=lobby ? Side.Custodians : Side.FarShore;
                var board=RidgeMap.Generate(seed);
                if(lobby) Require(RidgeMap.TryRollBoard(seed,false,RidgeConfig.Standard.CoverCount,null,out board) &&
                    board.SameSurvey(RidgeMap.Generate(seed)) && !board.TidalWalls.IsEmpty &&
                    board.GroveCount==RidgeFeature.GroveSlots,"Missing generated Watch landscape.");
                int last=board.PairedDrawCount-1;
                int requested=lobby ? last : 0;
                var live=new RidgeWatch(west,RidgeConfig.Standard,board,requested);
                int starts=live.AssignedOpening;
                Require(starts>=0 && starts<=last && live.AppliedOpening(requested) &&
                    !live.AppliedOpening(lobby ? 0 : last),"Watch did not bind the actual requested and assigned opening");
                using var owner=Scenario.Record(live.WatchFixture,watch:true);
                // Exactly one interval yields after one completed tick. A clock
                // one stamp short must keep the first two ticks together.
                long interval=(System.Diagnostics.Stopwatch.Frequency+Duel.Rate-1)/Duel.Rate;
                live.StampTicksPerStep=lobby ? interval-1 : interval;
                const long firstMicros=(1_000_000L+Duel.Rate-1)/Duel.Rate;
                const long cost=1_000_000L*RidgeWatch.Scale;
                const int rate=RidgeWatch.Minimum*Duel.Rate;
                long total=(firstMicros+RidgeWatch.MaxGap)*rate;
                int target=(int)(total/cost);
                const string ticket="SITING.DuelChecks.WatchParity";
                string predicate=lobby?"OrdinaryRecording/from-lobby":"OrdinaryRecording/default";
                int began=live.Tick;
                DuelView displayed;
                using(Scenario.TimedGameplay(live.WatchFixture,predicate,casePrefix:ticket))
                {
                    Require(live.Advance(firstMicros)==1 && live.PollLive(RidgeWatch.MaxGap)==0,
                        "Expected a pending Watch publication.");
                    while(live.Tick<target)
                    {
                        int before=live.Tick;
                        int expected=Math.Min(lobby ? 2 : 1,target-before);
                        live.DrainLive();
                        total+=rate; // One microsecond for each nonzero publication poll.
                        Require(live.PollLive(1)==expected && live.Tick==before+expected &&
                            live.LiveBacklog==(total-live.Tick*cost,live.Tick<target),
                            "Wrong publication boundary or outstanding Watch credit.");
                    }
                    displayed=live.Display(RidgeWatch.All,out var left,out var right);
                    CheckLedger(displayed,left);
                    var work=live.DisplayedWorld.Workload;
                    listening+=work.Projection.ListeningRows;
                    Require(right.HasValue && displayed.ForestCues.Length==0 &&
                        work.Surveys==1 && work.Lenses==1 && work.Reports==1 && work.Deferred==0 &&
                        work.ObserverCandidates==0 && work.ObserverProbes==0 &&
                        work.ActorVisits>=work.Projection.ListeningRows,
                        $"Unexpected full ledger lobby={lobby} tick={live.Tick} second={right.HasValue} "+
                        $"cues={displayed.ForestCues.Length} surveys={work.Surveys} lenses={work.Lenses} "+
                        $"reports={work.Reports} deferred={work.Deferred} candidates={work.ObserverCandidates} "+
                        $"probes={work.ObserverProbes} listening={work.Projection.ListeningRows} visits={work.ActorVisits}");
                    CheckLedger(live.Observe(1),right.GetValueOrDefault());
                    Require(live.DisplayedWorld.Workload.Deferred==1 && live.DisplayedWorld.Materialized==2,
                        "First private observer was not prepared on demand");
                }
                var bytes=live.CaptureAfterBatch(owner).Encode();
                var saved=RecordedMatch.Decode(bytes);
                var replay=live.VerifyOrdinary(saved,board,west,starts,out int decisions,out string full);
                Require(decisions>=live.SeatCount && full==RidgeWatchWorkload.ObservationHash(replay.AudienceView()),
                    "Unverified Watch endpoint.");
                // Independent field counts from the live display. The timed
                // Watch must never pay for a replay's activity measurements.
                bool measuring=true;
                try { _=live.WatchFixture.WatchPopulation; }
                catch(InvalidOperationException) { measuring=false; }
                var population=replay.WatchPopulation;
                Require(!measuring && replay.WatchActivity.Steps==live.Tick &&
                    population.Seats.Count==live.SeatCount && population.Live==displayed.Units.Count(c=>c.Health>0),
                    "Ordinary Watch must measure the same occupied world after the clock.");
                for(int seat=0;seat<live.SeatCount;seat++)
                {
                    var row=population.Seats[seat];
                    var bodies=displayed.Units.Where(c=>c.Seat==seat && c.Health>0);
                    Require(row.OpeningMobile>0 && row.Opening>row.OpeningMobile &&
                        row.Mobile==bodies.Count(c=>RidgeStats.Mobile(c.Kind)) &&
                        row.Buildings==bodies.Count(c=>!RidgeStats.Mobile(c.Kind) && c.BuildTicks==0) &&
                        row.Foundations==bodies.Count(c=>!RidgeStats.Mobile(c.Kind) && c.BuildTicks>0),
                        $"Ordinary replay population differs at seat={seat} tick={live.Tick}.");
                    Require(SeatPacket(live.WatchFixture.View(seat)).SequenceEqual(SeatPacket(replay.View(seat))),
                        "Replay changed a private packet.");
                }
                void Refuse(RecordedMatch candidate,string label) =>
                    RejectRecording(()=>live.VerifyOrdinary(candidate,board,west,starts,out _,out _),label);
                RejectRecording(()=>live.VerifyOrdinary(saved,board,west,starts==last ? starts-1 : starts+1,out _,out _),"wrong starting draw");
                RejectRecording(()=>live.VerifyOrdinary(saved,RidgeMap.Generate(seed+1),west,starts,out _,out _),
                    "wrong live survey");
                if(lobby)
                {
                    var other=RidgeMap.Generate(saved.Seed!.Value,true,board.CoverCount);
                    Require(!other.SameSurvey(board),"Same-seed width control did not change the survey.");
                    RejectRecording(()=>live.VerifyOrdinary(saved,other,west,starts,out _,out _),
                        "same-seed replacement of lobby geography");
                }
                Refuse(saved.Window(1,saved.EndTick),"shifted Watch opening");
                var human=RecordedMatch.Decode(bytes);
                var first=human.Inputs[0];
                human.Inputs.SetForTest(0,new MatchInput(first.Tick,first.Seat,first.Order,InputOrigin.Player,first.Accepted));
                Refuse(human,"player-driven Watch command");
                bool refused=false;
                try { live.Observe(RidgeWatch.All).Units=Array.Empty<Contact>(); }
                catch(InvalidOperationException) { refused=true; }
                Require(refused,"A reader replaced the published Full roster.");
                var again=live.VerifyOrdinary(saved,board,west,starts,out _,out string retained);
                Require(retained==full && again.WatchPopulation.Row()==population.Row(),
                    "A rejected edit changed the Watch publication or its measured activity.");
                Scenario.ObserveOutcome(predicate,new { FromLobby=lobby,Faction=west.ToString(),Board=board.Code,
                    Requested=requested,Assigned=starts,Started=began,Ended=live.Tick,Decisions=decisions },
                    casePrefix:ticket);
            }
            Require(listening>0,"Ordinary Watch never exercised the sound ledger alongside Full.");
        }
    }
}
