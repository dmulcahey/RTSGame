#nullable enable
using System;
using System.IO;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // A roster slot, an active seat, a controller and the right to see a
        // contact have different lifetimes. Use real commitments and withdrawals.
        internal static void ActiveSeatReadiness() => Checks.RunFamilies("ACTIVE_SEAT_READY");

        internal static Checks.Family[] ActiveSeatReadinessFamilies() => new[]
        {
            new Checks.Family("mixed-third-unready",MixedThirdSeatReadiness),
            new Checks.Family("retired-middle-slot",RetiredMiddleSeatReadiness)
        };

        private static void MixedThirdSeatReadiness()
        {
            var mixed=MatchFixtures.Open(new RidgeRoster(MatchFixtures.People(3,mixed:true)));
            using var journal=Scenario.Record(mixed);
            Require(!mixed.AllActiveSeatsReady && !mixed.IsParticipantSeat(-1) && !mixed.IsParticipantSeat(3) &&
                mixed.IsParticipantSeat(1) && mixed.InPlay(1) && mixed.Apply(0,Ready),"Mixed opening");
            mixed.ThinkControllers();
            Require(mixed.View(0).Plan==1 && mixed.View(1).Plan==1 && mixed.View(2).Plan==0 &&
                !mixed.AllActiveSeatsReady && journal.InputCount==2 && journal.Input(1).Seat==1 &&
                journal.Input(1).Origin==InputOrigin.Controller,"Two commitments admitted a third unready seat");
            mixed.Step();
            int heldTick=mixed.Tick;
            Require(mixed.Tick==0 && mixed.Apply(2,Ready) && mixed.AllActiveSeatsReady,"Third commitment ignored");
            mixed.Step();
            Require(mixed.Tick==1,"Three active seats did not enter play");
            var restricted=new RidgeWatch(journal.Capture());
            restricted.Seek(1);
            CheckWatchAudiences(restricted,3,false);
            DenyObservation(()=>restricted.Display(-1),"Full on a seat-only recording");
            Scenario.ObserveOutcome("mixed-third-ready",new
            {
                HeldTick=heldTick,mixed.Tick,mixed.ActiveMask,mixed.AllActiveSeatsReady,
                ControllerSeat=journal.Input(1).Seat,Origin=journal.Input(1).Origin.ToString(),
                ObserverTick=restricted.Tick,Full=restricted.CanObserve(RidgeWatch.All),restricted.SeatCount
            });
            Console.WriteLine("PASS mixed-third-unready held tick zero, controller readiness and seat-only replay");
        }

        private static void RetiredMiddleSeatReadiness()
        {
            var game=MatchFixtures.Create(4);
            using var log=Scenario.Record(game);
            Require(game.Apply(1,new Directive(Maneuver.Concede)) && game.IsParticipantSeat(1) && !game.InPlay(1) &&
                !game.Apply(1,Ready) && game.Apply(3,Ready) && game.Apply(0,Ready) &&
                !game.AllActiveSeatsReady && game.View(1).Plan==0,"An inactive middle seat counted toward readiness");
            game.Step();
            int heldTick=game.Tick;
            Require(game.Tick==0 && game.Apply(2,Ready) && game.AllActiveSeatsReady,
                "A retired slot blocked the remaining three");
            game.Step();
            var restored=Duel.RestoreState(game.SaveState());
            Require(game.Tick==1 && restored.AllActiveSeatsReady && restored.ActiveMask==0b1101 &&
                restored.IsParticipantSeat(1) && !restored.InPlay(1) && !restored.Apply(1,Ready),
                "Restore changed active readiness");
            Scenario.ObserveOutcome("retired-middle-ready",new
            {
                HeldTick=heldTick,game.Tick,restored.ActiveMask,restored.AllActiveSeatsReady,restored.SeatCount,
                Participant=restored.IsParticipantSeat(1),RetiredActive=restored.InPlay(1),RestoredTick=restored.Tick
            });
            Console.WriteLine("PASS retired-middle-slot held tick zero, restored active mask and repeated readiness refusal");
        }

        private static void DenyObservation(Action attempt,string why)
        {
            try { attempt(); }
            catch(InvalidOperationException) { return; }
            throw new InvalidOperationException("Accepted "+why);
        }

        // DL46 has no Full packet. Check its actual private directory against
        // the fixture declarations independently of both serializer and reader.
        internal static void AudienceProjection()
        {
            var game=MatchFixtures.Create(4,teamSize:2,sight:true,control:true);
            var publish=game.NetworkPublisher();
            var narrow=publish(1);
            DenyObservation(()=>game.AudienceView(),"ungranted observer");
            DenyObservation(()=>narrow.View(-1),"Full on a player publication");
            DenyObservation(()=>narrow.View(1),"unrequested foreign seat");
            Require(narrow.View(0).IsPublished && !narrow.View(0).IsAllSeatsObserver,
                "Invalid player publication");
            using var record=Scenario.Record(game,watch:true);
            var watch=new RidgeWatch(game);
            var opening=watch.Observe(0);
            Require(opening.Units.All(c=>c.Seat==0) && opening.Participants.Length==4,
                "Shared sight disclosed an uncommitted position");
            CommitRoster(game);
            var full=watch.Observe(-1);
            var seat=watch.Observe(0);
            var ally=watch.Observe(1);
            var enemy=watch.Observe(2);
            Require(full.IsPublished && seat.IsPublished && full.IsAllSeatsObserver && !seat.IsAllSeatsObserver &&
                full.Seat==0 && seat.Seat==0 && seat.Config.Fog && full.Participants.SequenceEqual(seat.Participants) &&
                full.Units.All(c=>c.HasOwnerFacts) && PrivateRows(seat) && PrivateRows(ally) && PrivateRows(enemy),
                "Ledger zero bypassed participant privacy");
            var own=seat.Units.Single(c=>c.Seat==0 && c.Kind==Hull.Lead);
            var friend=ally.Units.Single(c=>c.Seat==1 && c.Kind==Hull.Lead);
            var unseen=enemy.Units.Single(c=>c.Seat==2 && c.Kind==Hull.Lead);
            var visible=seat.ReportedContact(friend.Id)!;
            Require(seat.Hostile(2) && seat.FactionOf(2)==seat.Own && seat.HomeFor(2)==-1 &&
                seat.ReportedContact(unseen.Id)==null && full.ReportedContact(unseen.Id)?.HasOwnerFacts==true &&
                seat.Friendly(1) && visible is {HasOwnerFacts:false} && !seat.Reports(visible) &&
                RidgeActions.CanDirect(seat,own) && RidgeActions.CanDirect(seat,visible) &&
                !RidgeActions.CanDirect(seat,friend) && !RidgeActions.CanDirect(full,full.ReportedContact(own.Id)!) &&
                new RidgeSeatOverview(full).SelectableMobile==0,"Visible, commanding and owning were conflated");
            // Shared faction, hostility and control queries are legal. Neither
            // the projected nor live rule query can read the unseen enemy.
            void CheckParticipant(DuelView report)
            {
                var input=Duel.ProbeControllerInput(report);
                var query=new RuleQuery(input);
                Require(ReferenceEquals(input,report) && query.FactionOf(2)==seat.Own && query.Hostile(2) &&
                    query.Contact(unseen.Id)==null && query.Contact(friend.Id) is {HasOwnerFacts:false} row &&
                    RidgeActions.CanDirect(input,row),"Controller lost public facts or disclosed private ones");
            }
            var live=new RuleQuery(game,seat.Seat);
            Require(live.FactionOf(2)==seat.Own && live.Hostile(2) && live.Contact(unseen.Id)==null &&
                live.Contact(friend.Id) is {HasOwnerFacts:false},"Live rule query bypassed participant sight");
            CheckParticipant(seat);
            DenyObservation(()=>Duel.ProbeControllerInput(full),"Full as controller input");
            var lens=new RidgeWatch.Lens();
            DenyObservation(()=>lens.Cut(full,0),"Full as seat zero");
            DenyObservation(()=>lens.Cut(seat,-1),"seat zero as Full");
            DenyObservation(()=>lens.Cut(ally,0),"another seat as self");
            DenyObservation(()=>seat.IsAllSeatsObserver=true,"promotion of a sealed seat");
            RejectRecording(()=>new MatchIssue(full,0,Array.Empty<int>(),0,IssueTest.None,record.InputCount),
                "Full issue attributed to seat zero");
            RejectRecording(()=>new MatchIssue(seat,-1,Array.Empty<int>(),0,IssueTest.None,record.InputCount),
                "private issue promoted to Full");
            using var packet=new MemoryStream();
            using var writer=new BinaryWriter(packet);
            RejectRecording(()=>DuelWire.WriteView(writer,full),"Full encoded as a player packet");
            Require(packet.Length==0,"Privileged prefix escaped on refusal");
            var bytes=SeatPacket(seat,out var decoded,preparedSurvey:seat.Layout.Survey);
            // DL46: Playing, tick, viewer, winner, stock, plan, map, count,
            // aim revision, 64 ASCII digest bytes and projectile speed precede the directory.
            using var header=new BinaryReader(new MemoryStream(bytes,false));
            Require(DuelWire.Version==0x36344C44 && header.ReadByte()==2 && header.ReadInt32()==1 &&
                header.ReadInt32()==0 && header.ReadInt32()==-1 && header.ReadInt32()==seat.Stock &&
                header.ReadInt32()==1 && header.ReadByte()==0xD2 && header.ReadInt32()==seat.Units.Length &&
                header.ReadInt32()==3 && header.ReadBytes(64).Length==64 && header.ReadInt32()==seat.GuardSpeedMmPerSecond &&
                header.ReadInt32()==4 && !header.ReadBoolean() && header.ReadInt32()==15 &&
                header.ReadInt32()==3 && header.ReadInt32()==12 && header.ReadInt32()==3 &&
                header.ReadInt32()==3 && header.ReadBytes(12).SequenceEqual(new byte[]{0,0,0,0,1,0,1,0,0,1,0,0}) &&
                !decoded.IsAllSeatsObserver && decoded.Seat==0 && decoded.SightMask==3 && decoded.ControlMask==3 &&
                decoded.ReportedContact(unseen.Id)==null && decoded.ReportedContact(friend.Id)?.HasOwnerFacts==false,
                "DL46 private directory, grants or decoded contacts changed");
            CheckParticipant(decoded);
            int before=record.InputCount;
            Require(game.Apply(1,new Directive(Maneuver.Concede)) && !game.Controls(0,1) &&
                !game.CanSeeThrough(0,1),"Withdrawal left a live grant");
            var after=watch.Observe(0);
            Require(after.Tick==seat.Tick && !after.Controls(1) && after.SightMask==1 &&
                after.ReportedContact(friend.Id)==null && !RidgeActions.CanDirect(after,visible) &&
                seat.Controls(1) && seat.ReportedContact(friend.Id)==visible,"Held report or revoked sight changed");
            var replay=new RidgeWatch(record.Capture());
            replay.Seek(game.Tick,before);
            Require(replay.Observe(0).ReportedContact(friend.Id)?.HasOwnerFacts==false &&
                replay.Observe(-1).ReportedContact(unseen.Id)?.HasOwnerFacts==true,"Prior replay grants drifted");
            replay.Seek(game.Tick);
            var lost=replay.Observe(0);
            Require(!lost.IsAllSeatsObserver && lost.ControlMask==1 && lost.SightMask==1 &&
                lost.ReportedContact(friend.Id)==null && lost.ReportedContact(unseen.Id)==null &&
                replay.Observe(-1).ReportedContact(friend.Id)==null,"Revoked or hidden rows returned on seek");
            Scenario.ObserveOutcome("four-commit-ally-concede",new {
                Seats=opening.Participants.Length,BeforeTick=seat.Tick,AfterTick=after.Tick,
                BeforeCursor=before,AfterCursor=record.InputCount,BeforeSight=seat.SightMask,
                AfterSight=lost.SightMask,AfterControl=lost.ControlMask,
                HiddenAlly=lost.ReportedContact(friend.Id)==null,
                HiddenRival=lost.ReportedContact(unseen.Id)==null });
            Console.WriteLine("PASS public roster, private sight, Full, command and same-tick grant revocation");
        }

        // Hold just the managed queue. No socket, background pump or host is
        // needed to test admission. Exercise the actual generation handoff.
        internal static void AudienceHandoffs()
        {
            var game=MatchFixtures.Create(4,teamSize:2,sight:true,control:true);
            using var log=Scenario.Record(game,watch:true);
            for(int i=0;i<4;i++) Require(game.Apply(i,Ready),"Missing commitment");
            Require(game.AllActiveSeatsReady && game.Tick==0,"Invalid pre-step publication");
            var publish=game.NetworkPublisher();
            var held=publish(3);
            var old=held.View(0);
            var repeat=new DuelHost.ViewWriter();
            Require(repeat.Request(game,0,out bool requested) && requested && repeat.Send(old,held.Number),
                "First numbered report refused");
            Require(old.Controls(1) && game.Apply(1,new Directive(Maneuver.Concede)) &&
                game.Winner<0 && !game.Controls(0,1),"Revocation witness");
            var fresh=publish(1);
            var seat=fresh.View(0);
            var draft=game.View(0);
            draft.Units=seat.Units;
            Require(!draft.IsPublished && draft.Units.Closed && seat.IsPublished &&
                old.Tick==seat.Tick && old.ActiveMask!=seat.ActiveMask,"Unsealed envelope or stale grant missing");
            bool Admit(DuelView report,long revision)
            {
                var sender=new DuelHost.ViewWriter();
                try
                {
                    Require(sender.Request(game,0,out bool due) && due,"No initial request");
                    return sender.Send(report,revision);
                }
                finally { sender.Complete(); }
            }
            var lens=new RidgeWatch.Lens();
            bool DraftDisplayed()
            {
                try { lens.Cut(draft,0); return true; }
                catch(InvalidOperationException) { return false; }
            }
            bool ownerAccepted=Admit(seat,fresh.Number);
            bool foreignSeatAccepted=Admit(held.View(1),held.Number);
            bool fullAccepted=Admit(new RidgeWatch(game).Observe(-1),fresh.Number);
            bool published=lens.Cut(seat,0).IsPublished;
            Require(ownerAccepted && !foreignSeatAccepted && !fullAccepted && published,
                "Valid admission, foreign refusal or Full refusal changed");
            Scenario.ObserveDirectOutcome("AUDIENCE_HANDOFFS","private-audience-admission",
                new { Seat=seat.Seat, OwnerAccepted=ownerAccepted, ForeignSeatAccepted=foreignSeatAccepted,
                    FullAccepted=fullAccepted, Published=published });
            Require(Admit(game.View(0),0),"Direct private report refused");
            bool displayed=DraftDisplayed(), queued=Admit(draft,fresh.Number), stale=Admit(old,held.Number);
            bool stripped=Admit(seat,0);
            // Even the same legal save, viewer, roster, grants, tick and
            // publication number belong to a different live match on restore.
            var restored=game.CaptureCheckpoint().Restore();
            var fork=restored.NetworkPublisher();
            _=fork(1);
            var copy=fork(1);
            var foreign=copy.View(0);
            Require(copy.Number==fresh.Number && foreign.Seat==seat.Seat && foreign.Tick==seat.Tick &&
                foreign.SightMask==seat.SightMask && foreign.ControlMask==seat.ControlMask &&
                foreign.ActiveMask==seat.ActiveMask && foreign.Participants.SequenceEqual(seat.Participants),
                "Restored match did not reproduce the original grant");
            var replayed=new DuelHost.ViewWriter();
            var retry=new DuelHost.ViewWriter();
            bool crossed;
            try
            {
                Require(replayed.Request(restored,0,out bool own) && own && replayed.Send(foreign,copy.Number) &&
                    retry.Request(game,0,out bool due) && due,"Fresh writer did not bind its own match");
                crossed=retry.Send(foreign,copy.Number);
                if(!crossed)
                    Require(!retry.Queued && !retry.Send(seat,fresh.Number+1) && !retry.Queued &&
                        retry.Send(seat,fresh.Number),"Rejected report consumed or poisoned a valid request");
                Require(repeat.Send(seat,fresh.Number) && !repeat.Send(old,held.Number),
                    "Grant withdrawal needed a second poll or allowed an older generation");
            }
            finally { retry.Complete(); replayed.Complete(); repeat.Complete(); }
            Require(!displayed && !queued && !stale && !crossed && !stripped,
                $"Unpublished at Watch={displayed}, unpublished queued={queued}, revoked queued={stale}, foreign queued={crossed}, stripped queued={stripped}");
            Scenario.ObserveDirectOutcome("AUDIENCE_HANDOFFS","same-tick-revocation-and-origin",
                new { OldTick=old.Tick, CurrentTick=seat.Tick, RestoredTick=foreign.Tick,
                    GrantBefore=old.Controls(1), GrantAfter=seat.Controls(1), DraftDisplayed=displayed,
                    DraftQueued=queued, StaleQueued=stale, RestoredQueued=crossed, StrippedQueued=stripped });
            Console.WriteLine("PASS immutable and current handoffs at Watch and private queue admission");
        }
    }
}

// RST v10 and DL46 both encode a participant's commitment as an Int32.
// Exercise each direction independently. Never corrupt an attached recorder.
namespace Crossing
{
    public sealed partial class Duel
    {
        // BOT1. Exercise the same private constructor used before planning.
        internal static DuelView ProbeControllerInput(DuelView view) =>
            new ControllerInput(view,false,view.Units.Count(c=>c.Seat!=view.Seat)).Rules;

        internal int CommitmentOffset(byte[] state)
        {
            using var data=new MemoryStream(state,false);
            using var reader=new BinaryReader(data);
            var io=new MatchStream(reader);
            Header(io,null,Scale,out _,out _);
            Setup(io,null,out var roster,out _,out _);
            if(roster.Paired) throw new InvalidOperationException("Expected an explicit roster");
            _=new RidgeMap.Layers.Origin(io,layout).Restore(Scale,layout);
            ClockState(io,null,roster);
            // One pending-step flag and one searches Int32 precede the commitments.
            return checked((int)data.Position+1+sizeof(int));
        }

        // Mutate only a restored test copy, away from its recording.
        internal byte[] WorkerAssignmentBytes(int id,Duty duty,Standby standby)
        {
            var worker=Find(id)!;
            var saved=(worker.Duty,worker.Standby);
            try { worker.Duty=duty; worker.Standby=standby; return SaveState(); }
            finally { (worker.Duty,worker.Standby)=saved; }
        }

        // Exhaust only a detached restore. Overflow must precede entry to
        // the writer, even for an otherwise valid command or active step.
        internal void CheckClockExhaustion()
        {
            Tick=int.MaxValue;
            Operation=long.MaxValue;
            var before=SaveState();
            try { Step(); throw new InvalidOperationException("Wrapped the last tick."); }
            catch(OverflowException) { }
            try { Apply(0,new Directive(Maneuver.Concede)); throw new InvalidOperationException("Wrapped the last operation."); }
            catch(OverflowException) { }
            if(Tick!=int.MaxValue || Operation!=long.MaxValue || Phase!=RidgePhase.Idle ||
                !SaveState().SequenceEqual(before))
                throw new InvalidOperationException("Exhaustion changed authority.");
        }

        internal void WriteInvalidCommitment(int seat,int value)
        {
            int original=plans[seat];
            try { plans[seat]=value; SaveState(); }
            finally { plans[seat]=original; }
        }
    }

    public static partial class DuelChecks
    {
        internal static void ReadinessCodec()
        {
            const int last=2, wire=1+4*sizeof(int);
            var game=MatchFixtures.Create(3);
            using var journal=Scenario.Record(game);
            Require(game.Apply(0,Ready) && game.Apply(1,Ready) && !game.AllActiveSeatsReady,"Two pending commitments");
            var state=game.SaveState();
            var isolated=Duel.RestoreState(state);
            int first=game.CommitmentOffset(state);
            var view=game.View(last);
            var bytes=SeatPacket(view,out var decoded,preparedSurvey:view.Layout.Survey);
            Require(Duel.StateFormat==10 && DuelWire.Version==0x36344C44 && bytes[0]==2 &&
                state.AsSpan(first,12).SequenceEqual(new byte[]{1,0,0,0,1,0,0,0,0,0,0,0}) &&
                BitConverter.ToInt32(bytes,wire)==0 && decoded.Plan==0 && !isolated.AllActiveSeatsReady,
                "Pending commitment bytes or meaning changed");

            var failures=new System.Collections.Generic.List<string>();
            void Refuse(Action attempt,string input)
            {
                try { attempt(); }
                catch(InvalidDataException) { return; }
                failures.Add(input);
            }
            // All-zero fields are legal when explicitly declared for seat
            // zero. Neither an unset declaration nor a missing row is one.
            var people=MatchFixtures.People(game.SeatCount);
            Require(new RidgeRoster(people)[0].Identity.Equals(decoded.Participants[0]),"Lost zero identity.");
            people[0]=default;
            try { _=new RidgeRoster(people); throw new Exception("Undeclared first participant."); }
            catch(ArgumentException) { }
            using(var writer=new BinaryWriter(Stream.Null))
            {
                var firstRow=decoded.Participants[0];
                decoded.Participants[0]=default;
                Refuse(()=>DuelWire.WriteView(writer,decoded),"undeclared audience row");
                decoded.Participants[0]=firstRow;
                int tick=decoded.Tick;
                decoded.Tick=-1;
                Refuse(()=>DuelWire.WriteView(writer,decoded),"negative tick");
                decoded.Tick=tick;
                var actor=decoded.Units[0];
                int id=actor.Id;
                foreach(int bad in new[]{0,-1,int.MaxValue})
                {
                    actor.Id=bad;
                    Refuse(()=>DuelWire.WriteView(writer,decoded),"contact identity "+bad);
                }
                actor.Id=id;
                DuelWire.WriteView(writer,decoded);
            }
            foreach(int wrong in new[]{-1,2})
            {
                var altered=(byte[])state.Clone();
                System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(altered.AsSpan(first+last*sizeof(int)),wrong);
                Refuse(()=>Duel.RestoreState(altered),"state read "+wrong);
                Refuse(()=>isolated.WriteInvalidCommitment(last,wrong),"state write "+wrong);
                var packet=(byte[])bytes.Clone();
                System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(wire),wrong);
                using var reader=new BinaryReader(new MemoryStream(packet,false));
                Require(reader.ReadByte()==2,"Missing private packet");
                Refuse(()=>DuelWire.ReadView(reader,preparedSurvey:view.Layout.Survey),"wire read "+wrong);
                using var writer=new BinaryWriter(Stream.Null);
                Refuse(()=>{ decoded.Plan=wrong; DuelWire.WriteView(writer,decoded); },"wire write "+wrong);
            }
            Require(game.Apply(last,Ready) && game.AllActiveSeatsReady,"Legal final commitment refused");
            var ready=game.SaveState();
            var accepted=SeatPacket(game.View(last),out var peer,preparedSurvey:view.Layout.Survey);
            Require(BitConverter.ToInt32(accepted,wire)==1 && peer.Plan==1 &&
                BitConverter.ToInt32(ready,first+last*sizeof(int))==1 && Duel.RestoreState(ready).AllActiveSeatsReady,
                "Legal commitment did not survive both formats");
            Duel.RestoreState(ready).CheckClockExhaustion();
            Require(failures.Count==0,"Invalid readiness accepted by "+string.Join(", ",failures));
            Console.WriteLine($"PASS binary deployment commitments, independent checkpoint and {NetworkChecks.WireLabel} refusals");
        }

        private static void StandingAssignmentCodecs(Duel game,int seat,int id)
        {
            Order(game,seat,Maneuver.Duty,id,(int)Duty.Alloy);
            var state=game.SaveState();
            var copy=Duel.RestoreState(state,game.Scale);
            var view=game.View(seat);
            var worker=view.ReportedContact(id)!;
            var packet=SeatPacket(view,out var decoded,preparedSurvey:view.Layout.Survey);
            Require(worker.Duty==Duty.Alloy && worker.Standby==Standby.Ready &&
                copy.View(seat).ReportedContact(id)!.Duty==Duty.Alloy &&
                decoded.ReportedContact(id)!.Duty==Duty.Alloy,
                "Legal worker standing order did not survive both formats");

            static int Changed(byte[] a,byte[] b)
            {
                if(a.Length!=b.Length) throw new Exception("Assignment length changed.");
                int at=Enumerable.Range(0,a.Length).Single(i=>a[i]!=b[i]);
                if(a[at]!=1 || b[at]!=2) throw new Exception("Unexpected duty code.");
                return at;
            }
            byte[] Row(Contact row)
            {
                using var stream=new MemoryStream();
                using var writer=new BinaryWriter(stream);
                DuelWire.WriteContact(writer,view,row);
                return stream.ToArray();
            }
            var row=Row(worker);
            int start=packet.AsSpan().IndexOf(row);
            Require(start>=0 && packet.AsSpan().LastIndexOf(row)==start,"Missing unique owned worker row.");
            var control=worker.Fork();
            control.Duty=Duty.Rare;
            int wire=start+Changed(row,Row(control));
            var archive=copy.SaveState();
            int duty=Changed(archive,copy.WorkerAssignmentBytes(id,Duty.Rare,Standby.Ready));
            static void RefuseAssignment(Action transfer,string action)
            {
                try { transfer(); }
                catch(InvalidDataException e) when(e.Message=="Invalid actor assignment.") { return; }
                throw new InvalidOperationException("Accepted invalid assignment: "+action);
            }

            foreach(bool waiting in new[]{false,true})
            {
                var wrong=worker.Fork();
                if(waiting) wrong.Standby=Standby.EscortEnded;
                else wrong.Duty=Duty.ReturnOnContact;
                RefuseAssignment(()=>Row(wrong),"sent worker assignment");
                RefuseAssignment(()=>copy.WorkerAssignmentBytes(id,wrong.Duty,wrong.Standby),"saved worker assignment");
                var incoming=(byte[])packet.Clone();
                var saved=(byte[])archive.Clone();
                // Published codes 14 and 4 belong to other roles. The private
                // packet has byte fields and the checkpoint has Int32 fields.
                byte code=waiting ? (byte)14 : (byte)4;
                incoming[wire+(waiting ? 1 : 0)]=code;
                saved[duty+(waiting ? sizeof(int) : 0)]=code;
                void Read()
                {
                    using var reader=new BinaryReader(new MemoryStream(incoming,false));
                    Require(reader.ReadByte()==DuelWire.Playing,"Missing private packet.");
                    DuelWire.ReadView(reader,scale:game.Scale,preparedSurvey:view.Layout.Survey);
                }
                RefuseAssignment(Read,"received worker assignment");
                RefuseAssignment(()=>Duel.RestoreState(saved,game.Scale),"restored worker assignment");
            }
            Require(archive.SequenceEqual(copy.SaveState()),"Adverse assignment changed the legal worker.");
            Scenario.Audience(copy);
            var observer=copy.WatchReport(RidgeWatch.All);
            var subject=observer.ReportedContact(id);
            Require(observer.IsAllSeatsObserver && subject!=null &&
                !RidgeStanding.CanSetDuty(observer,subject,Duty.Rare),"Watch issued a private duty.");
            Console.WriteLine("PASS standing roles in private wire and save, and all-seats observer refusal");
        }
    }
}
