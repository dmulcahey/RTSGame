#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Crossing
{
    internal static class PacketChangeChecks
    {
        private const int Epoch=47;
        private static void Require(bool ok,string message)
        {
            if(!ok) throw new InvalidOperationException(message);
        }

        // Deliver one private stream over both the raw and negotiated paths.
        // Every accepted revision must serialize identically, sighting IDs and
        // ordered effects included. Lost frames advance neither receiver.
        private sealed class Feed : IDisposable
        {
            private readonly ReportChanges sender=new();
            private readonly DuelTransport.Receiver receiver=new(), raw=new();
            private DuelView? previous, uncompressed;
            private long revision;
            internal int LastSize { get; private set; }
            internal long Ack=>receiver.Acknowledge;
            internal int Deltas, Resized, Anchors;

            private static void Write(MemoryStream stream,long number,DuelView view,BattleEvent[] events)
            {
                using var writer=new BinaryWriter(stream,System.Text.Encoding.UTF8,true);
                DuelTransport.WriteReport(writer,Epoch,number,view,events,0,Array.Empty<(long,RidgeOrderResult)>());
            }

            internal (byte[] Raw,byte[] Wire) Encode(DuelView view,long? ack=null)
            {
                using var data=new MemoryStream();
                using var packed=new MemoryStream();
                var events=previous==null ? view.Events.ToArray() : view.Events.Where(e=>e.Serial>previous.EventSerial).ToArray();
                Write(data,++revision,view,events);
                bool replaceable=events.Length==0 && view.Winner==RidgeOutcome.Playing;
                var frame=sender.Select(data,packed,Epoch,view.Seat,revision,ack??Ack,replaceable);
                if(frame.GetBuffer()[0]==DuelTransport.Changes)
                {
                    Require(replaceable,"reliable report depended on a delta");
                    bool resized=BitConverter.ToInt32(frame.GetBuffer(),Source)!=data.Length;
                    if(resized)
                        Require(frame.Length<ReportPolicy.Standard.PatchBudget((int)Math.Min(data.Length,packed.Length)),
                            "resize exceeded the independent report budget");
                    else Require(packed.Length==0,"stable sparse path recompressed the report");
                }
                return (data.ToArray(),frame.ToArray());
            }

            internal DuelView? Read(byte[] bytes)
            {
                using var r=new BinaryReader(new MemoryStream(bytes,false));
                var result=r.ReadByte() switch
                {
                    DuelTransport.Report=>receiver.Read(r,previous,out _),
                    DuelTransport.Gzip=>receiver.Unpack(r,previous,out _),
                    DuelTransport.Changes=>receiver.Update(r,previous),
                    _=>throw new InvalidDataException()
                };
                Require(r.BaseStream.Position==bytes.Length,"trailing frame data");
                return result;
            }

            internal void Reject(byte[] bytes,string why)
            {
                long ack=Ack, published=receiver.Revision;
                try { Read(bytes); }
                catch(Exception e) when(e is InvalidDataException or EndOfStreamException)
                {
                    Require(Ack==ack && published==receiver.Revision,"invalid delta changed published history");
                    return;
                }
                throw new InvalidOperationException("Accepted "+why);
            }

            internal DuelView Deliver((byte[] Raw,byte[] Wire) frame)
            {
                using var r=new BinaryReader(new MemoryStream(frame.Raw,false));
                Require(r.ReadByte()==DuelTransport.Report,"raw frame marker");
                static long Copies()=>ReportRows<Contact>.CopiedRows+ReportRows<BattleEvent>.CopiedRows+
                    ReportRows<Job>.CopiedRows+ReportRows<Directive>.CopiedRows;
                long before=Copies();
                uncompressed=raw.Read(r,uncompressed,out _);
                previous=Read(frame.Wire) ?? throw new InvalidDataException("Lost an acknowledged base.");
                Require(uncompressed.IsPublished && previous.IsPublished &&
                    uncompressed.Units.Closed && previous.Units.Closed,
                    "raw or negotiated receiver exposed a mutable report");
                Require(before==Copies(),"receiver recopied owned contacts, jobs, orders or effects");
                using var direct=new MemoryStream();
                using var copy=new MemoryStream();
                Write(direct,raw.Revision,uncompressed,uncompressed.Events.ToArray());
                Write(copy,receiver.Revision,previous,previous.Events.ToArray());
                Require(direct.ToArray().SequenceEqual(frame.Raw) && copy.ToArray().SequenceEqual(frame.Raw),
                    $"wire drift for seat {previous.Seat}, revision {receiver.Revision}");
                if(frame.Wire[0]==DuelTransport.Changes)
                {
                    Deltas++;
                    if(BitConverter.ToInt32(frame.Wire,Source)!=frame.Raw.Length) Resized++;
                }
                else Anchors++;
                LastSize=frame.Raw.Length;
                return previous;
            }

            internal DuelView Send(DuelView view)=>Deliver(Encode(view));
            public void Dispose()=>sender.Dispose();
        }

        // Tag, epoch, seat, reference, distance, source length, target length,
        // encoded byte count. A resize then carries a split and inserted bytes.
        private const int Seat=sizeof(byte)+sizeof(int), Source=Seat+2*sizeof(int)+sizeof(long),
            Target=Source+sizeof(int), Size=Target+sizeof(int), Split=Size+sizeof(int);
        private static byte[] Set(byte[] packet,int offset,int value)
        {
            var copy=(byte[])packet.Clone();
            BitConverter.GetBytes(value).CopyTo(copy,offset);
            return copy;
        }

        // A structurally valid append updates the absolute revision and
        // reconstructs a complete unchanged report followed by one stray byte.
        // Only the canonical decoded-length check should reject it.
        private static void RejectTrailingByte(Feed feed,int viewer)
        {
            using var bytes=new MemoryStream();
            using var writer=new BinaryWriter(bytes);
            writer.Write(DuelTransport.Changes);
            writer.Write(Epoch);
            writer.Write(viewer);
            writer.Write(feed.Ack);
            writer.Write(1);
            writer.Write(feed.LastSize);
            writer.Write(feed.LastSize+1);
            writer.Write(sizeof(int)+sizeof(byte)+sizeof(int)+sizeof(ushort)+sizeof(long));
            writer.Write(feed.LastSize);
            writer.Write((byte)0);
            writer.Write(sizeof(byte)+sizeof(int));
            writer.Write((ushort)sizeof(long));
            writer.Write(feed.Ack+1);
            feed.Reject(bytes.ToArray(),"trailing reconstructed byte");
        }

        private static DuelView CheckResize(Feed feed,(byte[] Raw,byte[] Wire) frame,bool growth)
        {
            var wire=frame.Wire;
            int source=feed.LastSize, target=frame.Raw.Length;
            Require(wire[0]==DuelTransport.Changes && BitConverter.ToInt32(wire,Source)==source &&
                BitConverter.ToInt32(wire,Target)==target && (growth ? source<target : source>target),
                $"expected {(growth ? "growth" : "shrink")} delta, {source} to {target}, tag {wire[0]}");
            feed.Reject(wire[..^1],"truncated resize");
            feed.Reject(Set(wire,Source,source+1),"wrong reference length");
            feed.Reject(Set(wire,Target,0),"zero target");
            feed.Reject(Set(wire,Target,target+1),"uncounted target byte");
            feed.Reject(Set(wire,Size,int.MaxValue),"oversized resize");
            feed.Reject(Set(wire,Split,-1),"negative split");
            feed.Reject(Set(wire,Split,Math.Min(source,target)+1),"overlong split");
            if(growth)
            {
                int inserted=target-source;
                feed.Reject(Set(wire,Size,sizeof(int)+inserted-1),"missing inserted bytes");
                feed.Reject(Set(wire,Split+sizeof(int)+inserted,BitConverter.ToInt32(wire,Split)),
                    "sparse run overlapping the insertion");
            }
            var delivered=feed.Deliver(frame);
            feed.Reject(wire,"duplicate resize");
            return delivered;
        }

        private static void Ready(Duel game)
        {
            for(int seat=0;seat<game.SeatCount;seat++) Scenario.Order(game,seat,new Directive(Maneuver.Commit,1));
            game.Step();
            Require(game.Tick==1 && game.AllActiveSeatsReady,"deployment failed");
        }

        private static void Replay(Duel game,bool staged=false)
        {
            var recording=RecordedMatch.Read(game.Recording!.Capture().Encode());
            recording.Verify();
            var state=game.SaveState();
            Require(recording.Staged==staged && !recording.StagedAtStart &&
                recording.FinalFingerprint==RecordedMatch.Hex(MatchRecording.Fingerprint(state)) &&
                state.SequenceEqual(recording.Fork(game.Tick).SaveState()),"raw replay fingerprint or origin drift");
        }

        private static void RejectEdit(Action write)
        {
            try { write(); }
            catch(InvalidOperationException) { return; }
            throw new InvalidOperationException("mutable wire publication");
        }

        internal sealed record PacketOpeningInputs(int Tick,int? Seed,string Rules);
        internal sealed record PacketCombatInputs(PacketOpeningInputs Opening,int Gun,int Target,
            int GunX,int GunY,int TargetX,int TargetY);

        private static PacketOpeningInputs OpeningInputs(Duel game) =>
            new(game.Tick,game.SourceSeed,game.Config.Digest);

        private static bool AtOpening(Duel game,PacketOpeningInputs inputs,RidgeConfig rules,int tick,bool staged=false) =>
            game.Tick==tick && inputs.Tick==tick && game.SourceSeed==inputs.Seed &&
            game.Config.Digest==inputs.Rules && inputs.Rules==rules.Digest &&
            game.StagedSource==staged && game.AllActiveSeatsReady==(tick!=0);

        internal static (Duel Game,PacketOpeningInputs Inputs) AuthorDepositProjection()
        {
            var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,
                survey:Scenario.Situation.Proposals(RidgeMap.Reference));
            return (game,OpeningInputs(game));
        }

        internal static bool AtDepositProjectionCut(Duel game,PacketOpeningInputs inputs) =>
            game.SeatCount==RidgeCapacity.PairedSeats && !game.Solo &&
            AtOpening(game,inputs,RidgeConfig.Standard,0);

        // Link owns the sparse table. Derive the expected mask and byte
        // order here without using either codec or the production predicate.
        // Exercise both raw and negotiated readers before any new grant.
        internal static void DepositProjection()
        {
            var (game,inputs)=Scenario.Situation.Load<PacketOpeningInputs>("packet-deposit-projection");
            Require(AtDepositProjectionCut(game,inputs),"Wrong opening for the deposit packet");
            var source=game.View(0);
            int count=source.Layout.SiteTotal,home=RidgeLayout.HomeNode(source.HomePad);
            var slots=Enumerable.Range(0,count).ToArray();
            var known=slots.Where(i=>i==home || source.Observed(i) || source.SurveyTicks[i]>=0).ToArray();
            int hidden=slots.First(i=>!known.Contains(i));
            int width=sizeof(ulong)*((count+63)/64);
            byte[] mask=new byte[width];
            foreach(int id in known) mask[id/8]|=(byte)(1<<(id%8));
            using var section=new MemoryStream();
            using(var writer=new BinaryWriter(section,System.Text.Encoding.UTF8,true))
            {
                writer.Write(mask);
                foreach(int id in known)
                {
                    var p=source.Layout.Site(id);
                    writer.Write(id); writer.Write(p.X); writer.Write(p.Y);
                }
            }
            var expected=section.ToArray();
            using var feed=new Feed();
            var first=feed.Encode(source);
            int start=first.Raw.AsSpan().IndexOf(expected);
            Require(start>0 && start==first.Raw.AsSpan().LastIndexOf(expected),"missing or ambiguous deposit table");
            var omit=first.Raw.ToArray();
            omit[start+home/8]^=(byte)(1<<(home%8));
            feed.Reject(omit,"missing home grant");
            var widen=first.Raw.ToArray();
            widen[start+hidden/8]|=(byte)(1<<(hidden%8));
            feed.Reject(widen,"blind deposit grant");
            feed.Reject(first.Raw[..start].Concat(first.Raw[(start+width)..]).ToArray(),"omitted deposit mask");
            feed.Reject(Set(first.Raw,start+width,hidden),"foreign deposit row");
            feed.Reject(Set(first.Raw,start+width+sizeof(int),int.MaxValue),"out-of-survey deposit");
            var held=feed.Deliver(first);
            Require(source.Layout.SameDeposits(held.Layout) && !held.Layout.HasPrivateDeposits &&
                !held.Layout.Survey.HasPrivateDeposits && slots.All(i=>known.Contains(i)==held.Layout.TrySite(i,out _)),
                "wire carried a different seat or a hidden position");
            var second=feed.Encode(source);
            int x=start+width+sizeof(int);
            feed.Reject(Set(second.Raw,x,BitConverter.ToInt32(second.Raw,x)+1),"changed deposit on the same survey");
            Require(feed.Deliver(second).Layout.SameDeposits(held.Layout) && !held.Layout.TrySite(hidden,out _),
                "rejected map corrupted the held reader or delta base");
            var shortView=source.WithEvents(source.Events);
            shortView.Layout=source.Layout.WithDisclosedDeposits(source.Layout.DisclosedDeposits.With(home,false));
            try
            {
                using var writer=new BinaryWriter(Stream.Null);
                DuelWire.WriteView(writer,shortView);
                throw new InvalidOperationException("sender accepted an incomplete grant");
            }
            catch(InvalidDataException) { }
            var recording=game.Recording!.Capture();
            MatchIssue Capture(DuelView view)=>new MatchIssue(view,source.Seat,Array.Empty<int>(),0,
                IssueTest.None,recording.InputCount);
            var issue=Capture(held);
            issue.Bind(recording,"private");
            Require(issue.contacts.All(c=>held.ReportedContact(c.id)!=null),
                "issue restored a private contact");
            var different=source.WithEvents(source.Events);
            different.Remaining=source.Remaining.ToArray();
            var range=Duel.DepositRange(source.Layout,source.Config,home,source.SeatCount);
            different.Remaining[home]=source.Remaining[home]==range.Max ? range.Max-1 : range.Max;
            Require(different.Remaining[home]>=range.Min,"need distinct lawful founding amounts");
            try
            {
                Capture(different).Bind(recording,"stale");
                throw new InvalidOperationException("capture accepted different observed stock on the same public map");
            }
            catch(InvalidDataException) { }
            Console.WriteLine("PASS seat deposits, sparse identity, omission, widening, mutation and retained reader");
        }

        private static RidgeConfig ProductionRules()
        {
            int duration=RidgeConfig.IndexOf("Worker.ticks");
            Require(RidgeConfig.Standard.TrySet(duration,RidgeConfig.Setting(duration).Min,out var rules),"worker quote");
            return rules;
        }

        internal static (Duel Game,PacketOpeningInputs Inputs) AuthorProduction()
        {
            var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,ProductionRules(),solo:true,
                survey:Scenario.Situation.Proposals(RidgeMap.Reference));
            Ready(game);
            return (game,OpeningInputs(game));
        }

        internal static bool AtProductionCut(Duel game,PacketOpeningInputs inputs) =>
            game.SeatCount==RidgeCapacity.PairedSeats && game.Solo && AtOpening(game,inputs,ProductionRules(),1);

        private static void Production()
        {
            var (game,inputs)=Scenario.Situation.Load<PacketOpeningInputs>("packet-production");
            Require(AtProductionCut(game,inputs),"Wrong opening before the first training order");
            var rules=game.Config;
            using var feed=new Feed();
            var opening=feed.Send(game.View(0));
            RejectTrailingByte(feed,opening.Seat);
            int hq=opening.Units.Single(c=>c.Kind==Hull.Base && c.Seat==0).Id;
            var train=new Directive(Maneuver.Train,hq,(int)Hull.Worker);
            Scenario.Order(game,0,train);
            var order=game.View(0);
            var grown=feed.Encode(order);
            var held=CheckResize(feed,grown,true);
            var paid=held.Units.Single(c=>c.Id==hq);
            Require(paid.Jobs.Length==1 && paid.Jobs.Closed,"unsealed paid order");
            // Probe all write surfaces on a real resized report before using it
            // as the next private baseline. A flag alone would let aliases through.
            RejectEdit(()=>held.ControlMask=0);
            RejectEdit(()=>held.Participants[0]=default);
            RejectEdit(()=>held.Units[0]=paid);
            RejectEdit(()=>paid.Id++);
            RejectEdit(()=>paid.Sighting++);
            RejectEdit(()=>paid.QueueTicks++);
            RejectEdit(()=>paid.Jobs[0]=default);
            var job=order.Units.Single(c=>c.Id==hq).Jobs.Single();
            Scenario.Order(game,0,new Directive(Maneuver.CancelJob,hq,job.Id));
            var cancelled=game.View(0);
            var replacement=CheckResize(feed,feed.Encode(cancelled),false);
            Require(replacement.Units.Single(c=>c.Id==hq).Jobs.Length==0 && held.Tick==replacement.Tick &&
                paid.Jobs.Single().Equals(job) && held.Stock==order.Stock && opening.Stock==cancelled.Stock,
                "same-tick cancellation rewrote a held receipt");
            // The first, shorter reference must remain usable despite both
            // resizes. The new publication still advances from the latest view.
            var delayed=feed.Encode(cancelled,1);
            Require(delayed.Wire[0]==DuelTransport.Changes && BitConverter.ToInt64(delayed.Wire,Seat+sizeof(int))==1,
                "late acknowledgement lost a retained length");
            feed.Deliver(delayed);
            feed.Reject(grown.Wire,"stale growth");
            long lost=feed.Ack+1;
            _=feed.Encode(cancelled,0);
            Scenario.Order(game,0,train);
            var gap=feed.Encode(game.View(0),lost);
            Require(gap.Wire[0]==DuelTransport.Changes,"missing-base size control");
            feed.Reject(Set(gap.Wire,Split,-1),"malformed resize with absent base");
            Require(feed.Read(gap.Wire)==null && feed.Ack==0,"missing resize base was published");
            var recovery=feed.Encode(game.View(0));
            Require(recovery.Wire[0]==DuelTransport.Gzip,"missing base did not request independent recovery");
            feed.Deliver(recovery);
            int workers=opening.Units.Count(c=>c.Kind==Hull.Worker);
            for(int i=0;i<rules.Duration(Hull.Worker)+Duel.Rate;i++)
            {
                game.Step();
                var report=feed.Send(game.View(0));
                if(report.Units.Count(c=>c.Kind==Hull.Worker)>workers) break;
            }
            Require(game.View(0).Units.Count(c=>c.Kind==Hull.Worker)>workers,"worker never deployed");
            int fog=RidgeConfig.IndexOf("fog");
            foreach(int value in new[]{0,1,0})
            {
                Scenario.Order(game,0,new Directive(Maneuver.Tune,fog,value,game.ConfigRevision));
                var survey=feed.Encode(game.View(0));
                if(value==0) Require(survey.Wire[0]==DuelTransport.Gzip && survey.Raw.Length>feed.LastSize,
                    "large disclosure did not fall back to an independent report");
                var view=feed.Deliver(survey);
                Require(view.Units.Any(c=>c.Seat!=0)==(value==0),"lost fog transition");
            }
            game.Step();
            feed.Send(game.View(0));
            Require(held.Units.Single(c=>c.Id==hq).Jobs.Single().Equals(job) &&
                held.Units.Select(c=>c.Id).SequenceEqual(order.Units.Select(c=>c.Id)),
                "late reader lost its paid queue or inherited a later disclosure");
            Replay(game);
            Console.WriteLine($"PASS training, cancellation, birth and visibility changes, {feed.Deltas} deltas ({feed.Resized} resized), {feed.Anchors} full");
        }

        private static RidgeConfig QueuedMarchRules()
        {
            Require(RidgeConfig.Standard.TrySet(RidgeConfig.IndexOf("fog"),0,out var rules),"shared sight setup");
            return rules;
        }

        internal static (Duel Game,PacketOpeningInputs Inputs) AuthorQueuedMarch()
        {
            var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,QueuedMarchRules(),
                survey:Scenario.Situation.Proposals(RidgeMap.Reference));
            Ready(game);
            return (game,OpeningInputs(game));
        }

        internal static bool AtQueuedMarchCut(Duel game,PacketOpeningInputs inputs) =>
            game.SeatCount==RidgeCapacity.PairedSeats && !game.Solo && AtOpening(game,inputs,QueuedMarchRules(),1);

        private static void QueuedMarch()
        {
            // The rival sees the worker, never its queued route. Keep the
            // owner's earlier cuts through an equal-length replacement.
            var (game,inputs)=Scenario.Situation.Load<PacketOpeningInputs>("packet-queued-march");
            Require(AtQueuedMarchCut(game,inputs),"Wrong open-sight opening before queued march");
            using var feed=new Feed();
            var opening=feed.Send(game.View(0));
            var worker=opening.Units.First(c=>c.Seat==0 && c.Kind==Hull.Worker);
            var goal=opening.Units.First(c=>c.Seat==0 && c.Kind==Hull.Worker && c.Id!=worker.Id);
            var move=new Directive(Maneuver.March,worker.Id,goal.X,goal.Y,flags:OrderFlags.Direct);
            var leg=new Directive(Maneuver.March,worker.Id,worker.X,worker.Y,flags:OrderFlags.Append);
            var cautious=new Directive(Maneuver.March,worker.Id,worker.X,worker.Y,
                flags:OrderFlags.Append|OrderFlags.Cautious);
            Scenario.Order(game,0,move);
            Scenario.Order(game,0,leg);
            var queued=feed.Send(game.View(0)).ReportedContact(worker.Id)!;
            var repeated=feed.Send(game.View(0)).ReportedContact(worker.Id)!;
            using var rival=new Feed();
            var foreign=rival.Send(game.View(1)).ReportedContact(worker.Id);
            Require(foreign!=null && foreign.Orders.Length==0 && queued.Orders.Single().Equals(leg),
                "lost or disclosed a private march");
            RejectEdit(()=>queued.Orders[0]=default);
            Scenario.Order(game,0,new Directive(Maneuver.Stop,worker.Id));
            Scenario.Order(game,0,move);
            Scenario.Order(game,0,cautious);
            var changed=feed.Send(game.View(0)).ReportedContact(worker.Id)!;
            Scenario.Order(game,0,new Directive(Maneuver.Stop,worker.Id));
            game.Step();
            var stopped=feed.Send(game.View(0)).ReportedContact(worker.Id)!;
            Require(queued.Orders.Single().Equals(leg) && repeated.Orders.Single().Equals(leg) &&
                changed.Orders.Single().Equals(cautious) && stopped.Orders.Length==0 && foreign!.Orders.Length==0,
                "route replacement or stop changed a held reader");
            Replay(game);
            Console.WriteLine("PASS private march queue, held replacement, stop and visible rival");
        }

        private const int CombatVictim=1, CombatObserver=0;
        private static RidgeConfig CombatRules()
        {
            int hp=RidgeConfig.IndexOf("Patrol.hp"), damage=RidgeConfig.IndexOf("Patrol.damage");
            Require(MatchFixtures.Rules(RidgeCapacity.Participants).TrySet(hp,RidgeConfig.Setting(hp).Min,out var affordable),
                "patrol health");
            Require(affordable.TrySet(damage,RidgeConfig.Setting(damage).Max,out var rules),"patrol damage");
            return rules;
        }

        private static Contact Patrol(Duel game,int seat) =>
            game.View(seat).Units.First(c=>c.Seat==seat && c.Kind==Hull.Patrol);

        internal static (Duel Game,PacketCombatInputs Inputs) AuthorCombat()
        {
            var roster=new RidgeRoster(MatchFixtures.People(RidgeCapacity.Participants));
            var game=new Duel(new RidgeDeployment(roster,Scenario.Situation.Proposals(RidgeMap.Reference),CombatRules()));
            _=Scenario.Record(game,MatchRecording.DefaultSnapshotEvery,MatchRecording.DefaultFingerprintEvery,watch:true);
            Ready(game);
            Require(game.SeatCount==RidgeCapacity.Participants,"combat roster was reduced");
            for(int seat=0;seat<game.SeatCount;seat++) game.CheckViewerRows(game.View(seat));
            Replay(game);

            int viewer=game.SeatCount-1;
            var gun=Patrol(game,viewer);
            var target=Patrol(game,CombatVictim);
            Scenario.Order(game,viewer,new Directive(Maneuver.Stance,gun.Id,(int)FirePolicy.Hold));
            Scenario.Order(game,CombatVictim,new Directive(Maneuver.Stance,target.Id,(int)FirePolicy.Hold));
            using(new Scenario.Edit(game)) DuelChecks.StageWatchContact(game,gun,target);
            var shooter=Patrol(game,viewer);
            var struck=Patrol(game,CombatVictim);
            return (game,new PacketCombatInputs(OpeningInputs(game),gun.Id,target.Id,
                shooter.X,shooter.Y,struck.X,struck.Y));
        }

        internal static bool AtCombatCut(Duel game,PacketCombatInputs inputs)
        {
            int viewer=game.SeatCount-1;
            return game.SeatCount==RidgeCapacity.Participants && game.CanWatch && !game.Solo &&
                AtOpening(game,inputs.Opening,CombatRules(),1,staged:true) &&
                game.View(viewer).ReportedContact(inputs.Gun) is Contact gun && gun.Seat==viewer && gun.Kind==Hull.Patrol &&
                game.View(CombatVictim).ReportedContact(inputs.Target) is Contact target &&
                target.Seat==CombatVictim && target.Kind==Hull.Patrol &&
                gun.Fire==FirePolicy.Hold && target.Fire==FirePolicy.Hold &&
                (gun.X,gun.Y)==(inputs.GunX,inputs.GunY) && (target.X,target.Y)==(inputs.TargetX,inputs.TargetY) &&
                Battlefield.Length(gun.X-target.X,gun.Y-target.Y)>game.Scale.Gap(gun.Kind,target.Kind);
        }

        private const int CombatReadyInputs=RidgeCapacity.Participants,
            CombatFixtureInput=CombatReadyInputs+2;

        internal static bool AtCombatHistory(RecordedMatch cut)
        {
            if(cut.StartTick!=0 || cut.EndTick!=1 || cut.InputCount!=CombatFixtureInput+1 ||
                !cut.Staged || cut.StagedAtStart || cut.SnapshotEvery!=MatchRecording.DefaultSnapshotEvery ||
                cut.FingerprintEvery!=MatchRecording.DefaultFingerprintEvery) return false;

            bool Player(int index,int tick,int seat,Directive order)
            {
                var item=cut.Input(index);
                return item.Accepted && item.Origin==InputOrigin.Player && item.Tick==tick &&
                    item.Seat==seat && item.Order.Same(order);
            }
            for(int seat=0;seat<CombatReadyInputs;seat++)
                if(!Player(seat,0,seat,new Directive(Maneuver.Commit,1))) return false;

            var gun=cut.Input(CombatReadyInputs).Order.Unit;
            var target=cut.Input(CombatReadyInputs+1).Order.Unit;
            var edit=cut.Input(CombatFixtureInput);
            return gun>0 && target>0 && gun!=target &&
                Player(CombatReadyInputs,1,RidgeCapacity.Participants-1,
                    new Directive(Maneuver.Stance,gun,(int)FirePolicy.Hold)) &&
                Player(CombatReadyInputs+1,1,CombatVictim,
                    new Directive(Maneuver.Stance,target,(int)FirePolicy.Hold)) &&
                edit.Accepted && edit.Origin==InputOrigin.Fixture && edit.Tick==1 &&
                edit.Seat==-1 && edit.Data!=null && edit.FixtureIds(out _).IsEmpty;
        }

        private static void CheckCombatOpening(Duel game,PacketCombatInputs inputs)
        {
            using var verification=Scenario.TimingVerification();
            var prefix=game.Recording!.Capture();
            Require(AtCombatHistory(prefix) && prefix.Input(CombatReadyInputs).Order.Unit==inputs.Gun &&
                prefix.Input(CombatReadyInputs+1).Order.Unit==inputs.Target,"Changed combat opening or fixture history");
            prefix.Verify();
            // A fork inherits the archive's staged provenance even before
            // the fixture entry. AtCombatHistory checks the unstaged origin.
            var openingMark=prefix.Open(game.Tick,CombatReadyInputs);
            var opening=openingMark.Game;
            Require(openingMark.Applied==CombatReadyInputs && opening.Tick==inputs.Opening.Tick &&
                opening.SourceSeed==inputs.Opening.Seed && opening.Config.Digest==inputs.Opening.Rules &&
                opening.AllActiveSeatsReady && opening.CanWatch && opening.SeatCount==RidgeCapacity.Participants,
                "Replay lost the ordinary eight-seat deployment");
            int viewer=opening.SeatCount-1;
            var gun=opening.View(viewer).ReportedContact(inputs.Gun);
            var target=opening.View(CombatVictim).ReportedContact(inputs.Target);
            Require(gun!=null && target!=null && (gun.X,gun.Y)!=(inputs.GunX,inputs.GunY) &&
                (target.X,target.Y)!=(inputs.TargetX,inputs.TargetY),
                "Combat fixture did not relocate its two deployed Patrols");
            for(int seat=0;seat<opening.SeatCount;seat++) opening.CheckViewerRows(opening.View(seat));
        }

        internal static void Combat()
        {
            // Keep the recorded deployment, both Hold orders and the exact
            // authored encounter. Attack, flight and death still run live.
            var (game,inputs)=Scenario.Situation.Load<PacketCombatInputs>("packet-combat");
            Require(AtCombatCut(game,inputs),"Wrong opening before the eight-seat combat encounter");
            CheckCombatOpening(game,inputs);

            const int victim=CombatVictim, observer=CombatObserver;
            int viewer=game.SeatCount-1;
            var gun=game.View(viewer).ReportedContact(inputs.Gun)!;
            var target=game.View(victim).ReportedContact(inputs.Target)!;
            var bystander=Patrol(game,observer);

            using var feed=new Feed();
            using var struck=new Feed();
            using var other=new Feed();
            var first=feed.Send(game.View(viewer));
            var defender=struck.Send(game.View(victim));
            var hidden=other.Send(game.View(observer));
            Require(first.Hostile(victim) && first.ReportedContact(target.Id)?.Seat==victim &&
                defender.ReportedContact(gun.Id)?.Seat==viewer, "authored Patrols lack reciprocal hostile contact");
            Require(hidden.ReportedContact(gun.Id)==null && hidden.ReportedContact(target.Id)==null &&
                !game.Apply(observer,new Directive(Maneuver.Attack,bystander.Id,target.Id)),
                "hidden combat contact was disclosed or could be targeted");

            Scenario.Order(game,viewer,new Directive(Maneuver.Attack,gun.Id,target.Id));
            var launches=new HashSet<long>();
            bool fired=false, death=false, victimDeath=false, wrongAudienceChecked=false;
            for(int i=0;i<Duel.Rate*4 && !(fired && death && victimDeath);i++)
            {
                var frame=feed.Encode(game.View(viewer));
                if(frame.Wire[0]==DuelTransport.Changes)
                {
                    other.Reject(frame.Wire,"another participant's change");
                    wrongAudienceChecked=true;
                }
                var delivered=feed.Deliver(frame);
                var casualty=struck.Send(game.View(victim));
                var unseen=other.Send(game.View(observer));
                game.CheckViewerRows(delivered);
                game.CheckViewerRows(casualty);
                game.CheckViewerRows(unseen);
                Require(unseen.ReportedContact(gun.Id)==null && unseen.ReportedContact(target.Id)==null &&
                    unseen.Events.Length==0,"combat reached an unauthorized report");

                foreach(var e in delivered.Events)
                {
                    if(e.Phase==RidgeEventPhase.Launch && e.Source==gun.Id)
                    {
                        Require(e.Target==-1 && e.Damage==0,"launch disclosed the shot outcome early");
                        launches.Add(e.Serial);
                    }
                    if(e.Phase!=RidgeEventPhase.Impact || e.Target!=target.Id || !launches.Contains(e.LaunchSerial))
                        continue;
                    Require(e.Source==-1,"impact disclosed its source outside the launch link");
                    fired|=e.Damage>0;
                    death|=e.Lethal && delivered.ReportedContact(target.Id)==null;
                }
                victimDeath|=casualty.Events.Any(e=>e.Phase==RidgeEventPhase.Impact && e.Target==target.Id &&
                    e.Lethal && e.Damage>0) && casualty.ReportedContact(target.Id)==null;
                game.Step();
            }
            Require(fired && death && victimDeath && wrongAudienceChecked && feed.Deltas>0 && feed.Anchors>1,
                $"combat at tick {game.Tick}, hit={fired}, lethal={death}/{victimDeath}, " +
                $"foreign delta rejected={wrongAudienceChecked}, deltas={feed.Deltas}, anchors={feed.Anchors}");
            game.CheckViewerRows(feed.Send(game.View(viewer)));
            Replay(game,staged:true);
            Console.WriteLine($"PASS ordinary eight-seat opening and authored ordered combat and death for seat {viewer}, " +
                $"{feed.Deltas} deltas ({feed.Resized} resized), {feed.Anchors} full");
        }

        // Exercise the byte codec directly. A much larger independent
        // publication must not subsidize a delta from a small retained base.
        // A dense run can even exceed the length accepted by the decoder.
        private const int BudgetWidth=256;
        private static void DelayedBudget(int changed)
        {
            var large=new byte[BudgetWidth*16];
            new Random(Epoch).NextBytes(large.AsSpan(0,large.Length/2));
            using var sender=new ReportChanges();
            using var body=new MemoryStream();
            using var packed=new MemoryStream();
            byte Send(long number,long ack,byte[] bytes)
            {
                body.SetLength(0);
                body.Write(bytes);
                return sender.Select(body,packed,Epoch,0,number,ack,true).GetBuffer()[0];
            }
            var small=new byte[BudgetWidth];
            Require(Send(1,0,small)==DuelTransport.Gzip && Send(2,0,large)==DuelTransport.Gzip &&
                ReportPolicy.Standard.PatchBudget((int)packed.Length)>BudgetWidth+Split,
                "missing independent budget contrast");
            Array.Fill(small,byte.MaxValue,0,changed);
            Require(Send(3,1,small)==DuelTransport.Gzip,
                $"delayed {changed}-byte run inherited another report's budget");
        }

        internal static IEnumerable<Checks.Family> Families()
        {
            yield return Checks.Family.Probe(() => NetworkChecks.ReportCodecChecks(),nameof(NetworkChecks.ReportCodecChecks));
            yield return Checks.Family.Probe(DepositProjection);
            yield return Checks.Family.Probe(() => DelayedBudget(BudgetWidth),"DelayedBudget.Dense");
            yield return Checks.Family.Probe(() => DelayedBudget(BudgetWidth/4),"DelayedBudget.Sparse");
            yield return Checks.Family.Probe(Production);
            yield return Checks.Family.Probe(QueuedMarch);
            yield return Checks.Family.Probe(Combat);
        }

        internal static void Run() => Checks.RunFamilies("PACKET_CHANGES");
    }
}
