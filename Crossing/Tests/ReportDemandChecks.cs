#nullable enable
using System;
using System.Buffers;
using System.IO;
using System.Linq;
using System.Threading;
using Crossing;

internal static partial class NetworkChecks
{
    internal static void ReportDemandChecks()
    {
        PrivateRows();
        StalledSeat();
        LostGrant();
        QueuedGrant();
        CancelledReport();
        OrderOverflow(FrozenGame().View(0));
        Console.WriteLine("PASS private projection on demand, ordered retry, grant cut, recovery and bounded admission");
    }

    private static DuelView? Offer(DuelHost.ViewWriter writer, Duel game, int seat,
        Func<int,Duel.WorldGeneration> publish)
    {
        int before=game.ReportConstructions;
        Require(writer.Request(game,seat,out bool due) && game.ReportConstructions==before,
            "writer refused or materialized private demand");
        if (!due) return null;
        var world=publish(1<<seat);
        Require(world.Workload.Lenses==1 && world.Workload.Reports==0,"inactive seat or eager projection");
        var view=world.View(seat);
        Require(world.Workload.Reports==1 && game.ReportConstructions==before && view.Seat==seat &&
            view.Tick==game.Tick && view.Events.Length==0 && view.EventSerial==game.WatchSerial(seat) &&
            writer.Send(view,world.Number),"invalid detached projection");
        return view;
    }

    private static void Sent(DuelHost.ViewWriter writer,long frames) =>
        Wait(()=>Interlocked.Read(ref writer.SentFrames)==frames,$"missing private report {frames}");

    // Return an oversized, nonzero buffer. Neither padding nor a previous
    // viewer's bytes may become part of a packet, even after a failed writer.
    private sealed class MarkPool : ArrayPool<byte>
    {
        internal int Rented, Returned;
        public override byte[] Rent(int minimumLength)
        {
            Rented++;
            var bytes=new byte[minimumLength+1];
            Array.Fill(bytes,byte.MaxValue);
            return bytes;
        }
        public override void Return(byte[] array,bool clearArray=false)
        {
            Require(clearArray,"uncleared private marks returned to pool");
            Array.Clear(array,0,array.Length);
            Returned++;
        }
    }

    private static void PrivateRows()
    {
        const int seat=0, ally=1;
        var game=DuelChecks.DemandRoster();
        int id=game.StageObservedTransfer(ally);
        var publish=game.NetworkPublisher();
        var writer=new DuelHost.ViewWriter();
        using var stream=new MemoryStream();
        using var oracle=new MemoryStream();
        using var direct=new BinaryWriter(oracle);
        long revision=0;
        writer.Start(stream);
        DuelView Deliver(Duel.WorldGeneration cut,int visits)
        {
            var report=cut.View(seat);
            Require(writer.Send(report,cut.Number),"immutable private handoff rejected");
            Sent(writer,++revision);
            Require(writer.SightingVisits==(visits<0 ? report.Units.Length : visits),
                $"sighting work {writer.SightingVisits} at {cut.Number}, expected {visits}");
            DuelTransport.WriteReport(direct,writer.Epoch,revision,report,Array.Empty<BattleEvent>(),0,
                Array.Empty<(long,RidgeOrderResult)>());
            Require(stream.Length==oracle.Length && stream.GetBuffer().AsSpan(0,(int)stream.Length)
                .SequenceEqual(oracle.GetBuffer().AsSpan(0,(int)oracle.Length)),"private mark bytes or length changed");
            return report;
        }

        try
        {
            var start=publish((1<<seat)|(1<<ally));
            var first=Deliver(start,-1);
            var scout=first.ReportedContact(id)!;
            Require(scout.Seat==ally && scout.Sighting>0 && !writer.Send(first,start.Number),
                "stale generation or missing shared scout");
            Require(writer.Request(game,seat,out bool due) && due && writer.Acknowledge(1),"missing new demand");
            bool interrupted=false;
            try
            {
                game.CheckedCut(()=>publish(1<<seat),(_,_)=>throw new InvalidOperationException("private cut stopped"));
            }
            catch (InvalidOperationException error) when (error.Message=="private cut stopped") { interrupted=true; }
            Require(interrupted && !writer.CanDefer(game,seat) && writer.Acknowledged==1 &&
                writer.Request(game,seat,out bool retry) && retry,"failed publication consumed demand or acknowledgement");
            var quiet=publish(1<<seat);
            Require(quiet.Number==start.Number+1,"failed cut advanced source");
            Deliver(quiet,0);
            game.StageProjection(id,true,scout.Heading==0 ? 1 : 0);
            var edit=publish(1<<seat);
            var moved=Deliver(edit,1);
            Require(moved.ReportedContact(id)!.Heading!=scout.Heading,"stale authorized edit");

            var skipped=publish(1<<ally);
            var foreign=skipped.View(ally);
            Require(skipped.Workload.Lenses==1 && skipped.Workload.Reports==1,"unused seat work");
            var recovery=publish(1<<seat);
            var recovered=Deliver(recovery,-1);
            var pool=new MarkPool();
            using (var marks=new DuelTransport.SightingRows(pool))
            {
                using var sink=new BinaryWriter(Stream.Null);
                marks.Write(sink,writer.Epoch,start.Number,first);
                bool closedForWrites=false;
                try { _=((IBufferWriter<byte>)marks).GetMemory(1); }
                catch (InvalidDataException) { closedForWrites=true; }
                Require(closedForWrites,"mutable sighting storage escaped the writer");
                void Reject(int epoch,long number,DuelView view)
                {
                    try { marks.Write(sink,epoch,number,view); }
                    catch (InvalidDataException) { return; }
                    throw new InvalidOperationException("foreign or stale mark reference");
                }
                Reject(writer.Epoch,start.Number,first);
                Reject(writer.Epoch,skipped.Number,foreign);
                Reject(writer.Epoch==1 ? 2 : 1,quiet.Number,quiet.View(seat));
                using var closed=new MemoryStream();
                using var failed=new BinaryWriter(closed);
                closed.Dispose();
                bool stopped=false;
                try { marks.Write(failed,writer.Epoch,quiet.Number,quiet.View(seat)); }
                catch (ObjectDisposedException) { stopped=true; }
                Require(stopped && pool.Rented>0 && pool.Returned==pool.Rented,"failed mark write retained a lease");
                marks.Write(sink,writer.Epoch,quiet.Number,quiet.View(seat));
                Require(marks.Dense,"abandoned bytes reused as a baseline");
                marks.Write(sink,writer.Epoch,recovery.Number,recovered);
                Require(marks.Dense,"skipped generation silently reused stale bytes");
            }
            Require(pool.Returned==pool.Rented,"private mark lease survived writer shutdown");
            game.StageObservedTransfer(seat,id);
            var owned=publish(1<<seat);
            var converted=Deliver(owned,-1);
            Require(converted.Reports(converted.ReportedContact(id)!) && converted.ReportedContact(id)!.Sighting==0,
                "transferred scout retained a rival mark");
            Require(game.Apply(ally,new Directive(Maneuver.Concede)),"ally did not depart");
            Deliver(publish(1<<seat),-1);
        }
        finally { writer.Complete(); }

        stream.Position=0;
        using var input=new BinaryReader(stream);
        var receiver=new DuelTransport.Receiver();
        DuelView? prior=null;
        for (int i=0;i<revision;i++)
        {
            Require(input.ReadByte()==DuelTransport.Report,"missing independent private frame");
            prior=receiver.Read(input,prior,out _);
        }
        Require(prior!=null && !prior.InPlay(ally) && prior.Controls(seat) && prior.ReportedContact(id)?.Seat==seat &&
            stream.Position==stream.Length && writer.Failure.Length==0,"private receiver or retirement mismatch");
        Console.WriteLine("PASS private marks cold, quiet, one changed row, missed generation, transfer, revoke and failed lease");
    }

    private static void StalledSeat()
    {
        var game=Duel.RidgeVolleyFixture();
        var publish=game.NetworkPublisher();
        var commands=new DuelHost.Commands();
        using var gate=new DelayedStream();
        using var ready=new MemoryStream();
        var slow=new DuelHost.ViewWriter();
        var fast=new DuelHost.ViewWriter();
        slow.Start(gate);
        fast.Start(ready);
        int through;
        try
        {
            var opening=Offer(slow,game,0,publish) ?? throw new InvalidOperationException("missing first projection");
            Require(gate.Entered.Task.Wait(2000) && Offer(fast,game,1,publish)!=null,"missing independent writers");
            Sent(fast,1);
            game.Step();
            through=game.WatchSerial(0);
            Require(through>0 && opening.Tick<game.Tick && opening.EventSerial==0,"missing private volley");
            bool locked=false;
            try { opening.Tick=game.Tick; }
            catch (InvalidOperationException) { locked=true; }
            Require(locked,"late reader could mutate a private projection");

            // Two original decisions and an exact retry share a simulation
            // tick while both the world and the applied command cursor move.
            long sent=1;
            foreach (int sequence in new[]{1,1,2})
            {
                var reserve=new Directive(Maneuver.Reserve,0,sequence*RidgeStanding.ReserveStep);
                bool original=sequence>commands.Received;
                Require(commands.Decide(game,0,sequence,reserve,out bool changed,out var result) &&
                    changed==original && slow.Outcome(sequence,result),
                    "decision or exact retry lost under pressure");
                Require(Offer(slow,game,0,publish)==null && !slow.CanDefer(game,0),"stalled seat built a superseded view");
                Require(Offer(fast,game,1,publish)!=null,"slow seat blocked another viewer");
                Sent(fast,++sent);
            }
            Require(commands.Received==2 && game.Apply(1,new Directive(Maneuver.Concede)) &&
                Offer(slow,game,0,publish)?.Winner==0,"final state waited for a nonexistent next poll");
        }
        finally
        {
            gate.Release.TrySetResult();
            slow.Complete();
            fast.Complete();
        }
        Require(slow.SentFrames==2 && fast.SentFrames==4 && slow.Failure.Length==0 && fast.Failure.Length==0,
            "different reader speeds lost a report");
        gate.Position=0;
        using var input=new BinaryReader(gate);
        var rx=new DuelTransport.Receiver();
        Require(input.ReadByte()==DuelTransport.Report,"missing opening");
        var first=rx.Read(input,null,out var before);
        Require(before.Length==0 && input.ReadByte()==DuelTransport.Report,"decision crossed opening fence");
        var last=rx.Read(input,first,out var decisions);
        Require(last.Winner==0 && last.KeepAlloy==2*RidgeStanding.ReserveStep &&
            decisions.Select(x=>x.Sequence).SequenceEqual(new long[]{1,1,2}) &&
            decisions[0].Result.Equals(decisions[1].Result) && last.EventSerial==through &&
            last.Events.Select(e=>e.Serial).SequenceEqual(Enumerable.Range(1,through)) &&
            gate.Position==gate.Length,"lost, repeated or reordered state, decision or cue");
    }

    private static void CancelledReport()
    {
        var game=Duel.RidgeVolleyFixture();
        var publish=game.NetworkPublisher();
        var writer=new DuelHost.ViewWriter();
        using var gate=new DelayedStream();
        writer.Start(gate);
        try
        {
            Require(Offer(writer,game,0,publish)!=null && gate.Entered.Task.Wait(2000),"failure probe did not stall");
            game.Step();
            Require(game.Apply(1,new Directive(Maneuver.Concede)) && Offer(writer,game,0,publish)!=null &&
                writer.Queued,"missing in-flight terminal successor");
        }
        finally
        {
            gate.Release.TrySetCanceled();
            writer.Complete();
        }
        Require(writer.Failure=="write timeout" && writer.SentFrames==0 && !writer.Queued &&
            !writer.CanDecide && !writer.Request(game,0,out _),"failed write retained or reopened a private queue");
    }

    private static void QueuedGrant()
    {
        var game=DuelChecks.DemandRoster();
        var publish=game.NetworkPublisher();
        var writer=new DuelHost.ViewWriter();
        var commands=new DuelHost.Commands();
        using var stream=new MemoryStream();
        void Issue(int sequence)
        {
            var reserve=new Directive(Maneuver.Reserve,0,sequence*RidgeStanding.ReserveStep);
            Require(commands.Decide(game,0,sequence,reserve,out bool changed,out var result) &&
                changed && writer.Outcome(sequence,result),"queued order refused");
        }

        // Do not start the reader until a grant has been withdrawn. Unlike
        // a write already owned by the socket, this cut can still be revoked.
        Issue(1);
        Require(Offer(writer,game,0,publish)?.Controls(1)==true,"missing queued grant");
        Issue(2);
        Require(game.Apply(1,new Directive(Maneuver.Concede)) && Offer(writer,game,0,publish)==null,
            "grant loss projected a second queued copy");
        writer.Start(stream);
        try { Wait(()=>Offer(writer,game,0,publish)!=null,"revocation blocked replacement"); }
        finally { writer.Complete(); }
        stream.Position=0;
        using var reader=new BinaryReader(stream);
        Require(writer.SentFrames==1 && reader.ReadByte()==DuelTransport.Report,"queued grant crossed retirement");
        var last=new DuelTransport.Receiver().Read(reader,null,out var replies);
        Require(!last.InPlay(1) && !last.Controls(1) && last.KeepAlloy==2*RidgeStanding.ReserveStep &&
            replies.Select(x=>x.Sequence).SequenceEqual(new long[]{1,2}) && stream.Position==stream.Length,
            "queued retirement dropped a decision or exposed the old grant");
    }

    private static void LostGrant()
    {
        const int seat=0, ally=1, enemy=2;
        var game=DuelChecks.DemandRoster();
        var publish=game.NetworkPublisher();
        var writer=new DuelHost.ViewWriter();
        using var gate=new DelayedStream();
        writer.Start(gate,true);
        int serial;
        try
        {
            Require(Offer(writer,game,seat,publish)?.Controls(ally)==true && gate.Entered.Task.Wait(2000),
                "missing allied grant");
            game.StageRosterGun(ally,0,automatic:true);
            game.StageRosterGun(enemy,game.Config.Reach(Hull.Patrol)/2);
            game.Step();
            serial=game.WatchSerial(seat);
            Require(serial>0 && Offer(writer,game,seat,publish)==null,"shared volley was not queued");
            Require(game.Apply(ally,new Directive(Maneuver.Concede)) && game.WatchSerial(seat)==serial &&
                game.EventsRetired(seat)==serial && Offer(writer,game,seat,publish)==null,
                "same-serial revocation missed during coalescing");
            gate.Release.TrySetResult();
            Sent(writer,1);
            Require(writer.Acknowledge(1) && Offer(writer,game,seat,publish)!=null,"lost deferred authorization cut");
            Sent(writer,2);
            Require(writer.Acknowledge(1) && Offer(writer,game,seat,publish)!=null,"late acknowledgement refused");
            Sent(writer,3);
            Require(writer.Acknowledge(3) && Offer(writer,game,seat,publish)!=null,"missing post-cut reference");
        }
        finally
        {
            gate.Release.TrySetResult();
            writer.Complete();
        }
        gate.Position=0;
        using var reader=new BinaryReader(gate);
        var rx=new DuelTransport.Receiver();
        DuelView? previous=null;
        for (int i=1;i<=4;i++)
        {
            byte tag=reader.ReadByte();
            Require((tag==DuelTransport.Changes)==(i==4),"revoked reference reused or recovery unavailable");
            previous=tag switch
            {
                DuelTransport.Gzip=>rx.Unpack(reader,previous,out _),
                DuelTransport.Report=>rx.Read(reader,previous,out _),
                DuelTransport.Changes=>rx.Update(reader,previous),
                _=>throw new InvalidDataException("invalid grant frame")
            };
            Require(previous!=null && previous.Events.Length==0 && (i==1 ? previous.Controls(ally) :
                !previous.InPlay(ally) && !previous.Controls(ally) && (previous.SightMask & (1<<ally))==0 &&
                previous.EffectsThrough==serial && previous.EventSerial==serial),
                "revoked cue, controller or viewer survived a missed state");
        }
        Require(gate.Position==gate.Length && writer.Failure.Length==0,"unexpected grant traffic");
    }
}

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static Duel DemandRoster()
        {
            var game=MatchFixtures.Create(4,teamSize:2,sight:true,control:true);
            CommitRoster(game);
            return game;
        }
    }
}
