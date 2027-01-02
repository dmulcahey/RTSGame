#nullable enable
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Crossing;

internal static partial class NetworkChecks
{
    internal static void ReportDemandChecks()
    {
        OpeningPublicationRequiresEpoch();
        OpeningConfirmationAtDeadline();
        PrivateRows();
        IncrementalReports();
        StalledSeat();
        LostGrant();
        QueuedGrant();
        FreshSession();
        CancelledReport();
        ReceiptPublicationCut();
        VolleyConnection(FrozenGame(), PlannedVolley);
        OrderOverflow(FrozenGame().View(0));
        Console.WriteLine("PASS private projection on demand, ordered retry, grant cut, recovery and bounded admission");
    }

    private static void OpeningPublicationRequiresEpoch()
    {
        var game=FrozenGame();
        const int seat=0;
        using var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start(1);
        using var client=new TcpClient(AddressFamily.InterNetwork){ReceiveTimeout=2000};
        client.Connect((IPEndPoint)listener.LocalEndpoint);
        using var socket=listener.AcceptTcpClient();
        using var peer=new DuelHost.Peer(socket);
        using var stream=client.GetStream();
        using var input=new BinaryReader(stream,Encoding.UTF8,true);
        using var output=new BinaryWriter(stream,Encoding.UTF8,true);
        byte[] invite=Encoding.ASCII.GetBytes(Guid.NewGuid().ToString("N"));
        output.Write(DuelWire.Version);
        output.Write(invite);
        output.Write((byte)game.Participants[seat].Faction);
        DuelTransport.WriteCapabilities(output);
        Wait(()=>peer.CheckInvite(invite)==true,"opening publication admission");
        Require(peer.Bind(game,seat),"opening publication seat");
        var publish=game.NetworkPublisher();
        void Send()
        {
            var world=publish(1<<seat);
            Require(peer.Send(world.View(seat),world.Number),"opening publication send: "+peer.Disconnect);
        }
        using var receiver=new DuelTransport.Receiver(preparedSurvey:game.View(seat).Layout.Survey);
        DuelView Read(DuelView? previous=null)
        {
            Require(input.ReadByte()==DuelTransport.Report,"expected raw opening report");
            return receiver.Read(input,previous,out _);
        }
        void Pulse(int epoch)
        {
            DuelTransport.WriteCommand(output,epoch,0,new Directive((Maneuver)DuelWire.Pulse));
            Wait(()=>socket.Available>=DuelTransport.CommandBytes,"opening publication pulse");
            Require(peer.Receive(game,seat,out bool changed) && !changed,
                "opening pulse changed authority or closed the seat: "+peer.Disconnect);
        }
        Require(peer.Request(out bool due) && due,"first publication was withheld");
        Send();
        var first=Read();
        long initialRevision=receiver.Revision;
        Pulse(0);
        var held=Stopwatch.StartNew();
        do
        {
            Require(peer.Request(out due) && !due && peer.Acknowledged==0,
                "Unconfirmed opening admitted another report while reading the initial survey.");
            Thread.Sleep(5);
        } while(held.ElapsedMilliseconds<150);
        // An uncompressed opening has no delta reference, and revision zero
        // is still lawful once the validated session epoch is available.
        Pulse(receiver.Epoch);
        Wait(()=>peer.Request(out due) && due,"validated opening did not resume publication");
        Send();
        var next=Read(first);
        Require(first.Seat==seat && next.Seat==seat && next.Tick==first.Tick &&
            next.Winner==first.Winner && receiver.Revision>initialRevision && peer.ReceivedOrders==0,
            "opening acknowledgement changed the private viewer, clock or command cursor");
        Console.WriteLine("PASS first publication waits for its session epoch and resumes a raw reader without a delta acknowledgement");
    }

    private static void OpeningConfirmationAtDeadline()
    {
        var game=FrozenGame();
        const int seat=0;
        var pulse=new Directive((Maneuver)DuelWire.Pulse);
        using var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start(1);
        byte[] invite=Encoding.ASCII.GetBytes(Guid.NewGuid().ToString("N"));
        foreach(bool confirmed in new[]{false,true})
        {
            long now=1;
            using var client=new HostSeat(listener,invite,game,seat,()=>now);
            var peer=client.Peer;
            Require(peer.Bind(game,seat) && peer.Send(game.View(seat)),"deadline opening send");
            var view=client.Read(false);
            now+=(DuelSession.StartupTimeoutMs+DuelLink.FrameTimeoutMs)*Stopwatch.Frequency/1000;
            client.Write(0,pulse,epoch:confirmed ? client.Epoch : 0);
            Require(peer.Receive(game,seat,out bool changed)==confirmed && !changed &&
                peer.ReceivedOrders==0 && peer.Acknowledged==0 && peer.LastPulse>0 && game.Tick==view.Tick &&
                peer.Disconnect==(confirmed ? "" : "opening report not confirmed"),
                "buffered session confirmation was lost at the cutoff or an epoch-zero pulse renewed the deadline");
        }
        Console.WriteLine("PASS buffered opening confirmation at cutoff, while an epoch-zero pulse cannot extend startup");
    }

    private static void ReceiptPublicationCut()
    {
        var game=FrozenGame();
        int tick=game.Tick;
        const int seat=0;
        using var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start(1);
        string token=Guid.NewGuid().ToString("N");
        using var link=new DuelLink("127.0.0.1",((IPEndPoint)listener.LocalEndpoint).Port,token,Side.FarShore,true,
            preparedSurvey:game.View(seat).Layout.Survey);
        Wait(listener.Pending,"receipt cut connection");
        using var peer=new DuelHost.Peer(listener.AcceptTcpClient());
        var invite=Encoding.ASCII.GetBytes(token);
        Wait(()=>peer.CheckInvite(invite)==true,"receipt cut admission");
        Require(peer.Bind(game,seat),"receipt cut seat");
        game.OrderChanged+=peer.Notify;
        var publish=game.NetworkPublisher();
        var receipts=new List<OrderReceipt>();

        void Report()
        {
            var before=link.Latest;
            Wait(()=>
            {
                Require(peer.Request(out bool due),"receipt cut demand: "+peer.Disconnect);
                return due;
            },"receipt cut writer release");
            var world=publish(1<<seat);
            Require(peer.Send(world.View(seat),world.Number),"receipt cut send: "+peer.Disconnect);
            Wait(()=>link.Closed || !ReferenceEquals(before,link.Latest),"receipt cut publication");
            Require(link.Latest is { } current && !ReferenceEquals(before,current) && current.Tick==tick &&
                current.Seat==seat && current.Winner==game.Winner,"wrong receipt cut publication");
        }

        long Command(Directive order)
        {
            Require(link.Send(order,out long sequence),"receipt cut order");
            bool applied=false;
            Wait(()=>
            {
                Require(peer.Receive(game,seat,out bool changed),"receipt cut receive: "+peer.Disconnect);
                applied|=changed;
                return peer.ReceivedOrders==sequence;
            },"receipt cut decision");
            Require(applied,"receipt cut command did not take effect");
            return sequence;
        }

        DuelView Consume() =>
            link.Consume(receipts) ?? throw new InvalidOperationException("missing receipt cut report");

        try
        {
            Report();
            var opening=Consume();
            var hq=Headquarters(opening);
            int price=opening.Config.Price(Hull.Worker);
            Require(opening.Paused && hq.Jobs.Length==0 && price>0 && receipts.Count==0,
                "receipt cut opening state");

            var train=new Directive(Maneuver.Train,hq.Id,(int)Hull.Worker);
            long operation=game.Operation;
            long paidSequence=Command(train);
            long firstDecision=peer.LastDecision;
            Require(link.Retry(paidSequence),"receipt cut retry in flight");
            Wait(()=>
            {
                Require(peer.Receive(game,seat,out bool changed) && !changed,"receipt cut repeated paid work");
                return peer.LastDecision>firstDecision;
            },"receipt cut retry admission");
            Require(peer.ReceivedOrders==paidSequence && game.Operation==operation+1,"receipt cut retry advanced authority");

            // Force a real later publication before the held cut reaches its HUD receipt step.
            Report();
            var later=link.Latest!;
            Require(later.Stock==opening.Stock-price && Headquarters(later).Jobs.Length==1,
                "missing independently visible debit and queued Worker");
            Require(receipts.Count==0 && hq.Jobs.Length==0,"later paid decision reached the held opening report");
            var paid=Consume();
            Require(paid!=opening && paid.Paused && paid.Stock==opening.Stock-price && receipts.Count==1,
                "paid publication did not carry exactly one decision");
            var reservation=receipts[0];
            var job=Headquarters(paid).Jobs.Single();
            int ticket=reservation.Result.Ticket;
            Require(reservation.Sequence==paidSequence && reservation.Order.Equals(train) &&
                reservation.Result.Seat==seat && reservation.Result.Tick==tick &&
                reservation.Result.Stage==RidgeOrderStage.Reserved && reservation.Result.Alloy==price &&
                ticket>0 && job.Id==ticket && job.Kind==Hull.Worker && !link.Retry(paidSequence),
                "wrong paid decision or duplicate retry");

            long cancel=Command(new Directive(Maneuver.CancelJob,hq.Id,ticket));
            Report();
            Require(receipts.Count==1 && receipts[0].Sequence==paidSequence && Headquarters(paid).Jobs.Single().Id==ticket,
                "later settlement changed the held paid cut");
            var refund=Consume();
            Require(refund!=paid && refund.Paused && refund.Stock==opening.Stock && Headquarters(refund).Jobs.Length==0 &&
                receipts.Count==2 && receipts[0].Sequence==cancel && receipts[0].Result.Stage==RidgeOrderStage.Accepted &&
                !receipts[1].Decision && receipts[1].Result.Stage==RidgeOrderStage.Cancelled &&
                receipts[1].Result.Seat==seat && receipts[1].Result.Tick==tick && receipts[1].Result.Ticket==ticket,
                "refund publication lost its decision or settlement");

            long final=Command(new Directive(Maneuver.Concede));
            Report();
            Wait(()=>link.Closed,"receipt cut terminal close");
            Require(refund.Winner<0 && receipts.Count==2 && receipts[0].Sequence==cancel,
                "terminal decision reached the held refund report");
            var terminal=Consume();
            Require(terminal.Winner==1 && receipts.Count==1 && receipts[0].Sequence==final &&
                receipts[0].Result.Stage==RidgeOrderStage.Accepted && receipts[0].Result.Tick==tick &&
                link.Consume(receipts)==null && receipts.Count==0 && !link.TryReadReceipt(out _),
                "terminal cut was lost or replayed");
            Scenario.ObserveOutcome(nameof(ReceiptPublicationCut),new {
                Seat=seat,OpeningTick=opening.Tick,TerminalTick=terminal.Tick,Winner=terminal.Winner,
                OpeningStock=opening.Stock,PaidStock=paid.Stock,RefundStock=refund.Stock,Price=price,
                Ticket=ticket,PaidSequence=paidSequence,CancelSequence=cancel,TerminalSequence=final,
                RemainingReceipts=receipts.Count });
            Console.WriteLine("PASS receipt publication cut: held opening, paid retry, refund and terminal on one paused tick");
        }
        finally { game.OrderChanged-=peer.Notify; }
    }

    private static void SearchIncompleteReceipt(DuelView owner,DuelView other,int scout)
    {
        const int epoch=7;
        var actor=owner.ReportedContact(scout);
        Require(actor is { Kind:Hull.Scout } && actor.Seat==owner.Seat && owner.Seat!=other.Seat,
            "Search receipt needs a Scout in the requesting seat's report");

        var orders=new DuelOrders();
        var march=new Directive(Maneuver.March,scout,actor!.X,actor.Y+RidgeMap.ReliefPitch);
        long sequence=orders.Enqueue(march);
        Require(orders.Dequeue().Order.Equals(march),"Search receipt lost its submitted March");

        RidgeOrderResult Refusal(DuelView view,int unit) =>
            new RidgeOrderResult(view.Tick,view.Seat,unit,RidgeOrderStage.Refused,RidgeReason.SearchIncomplete);
        byte[] Report(DuelView view,long revision,(long Sequence,RidgeOrderResult Result)[] results)
        {
            using var stream=new MemoryStream();
            using var writer=new BinaryWriter(stream);
            DuelTransport.WriteReport(writer,epoch,revision,view,Array.Empty<BattleEvent>(),results.Length,results);
            return stream.ToArray();
        }
        using var reader=new DuelTransport.Receiver(preparedSurvey:owner.Layout.Survey);
        DuelView Read(byte[] packet,DuelView? previous,out (long Sequence,RidgeOrderResult Result)[] results)
        {
            using var input=new BinaryReader(new MemoryStream(packet,false));
            Require(input.ReadByte()==DuelTransport.Report,"Search receipt report tag");
            return reader.Read(input,previous,out results,bounded:true);
        }
        void Reject(Action receive,string label)
        {
            bool rejected=false;
            try { receive(); }
            catch(InvalidDataException) { rejected=true; }
            Require(rejected,"Search receipt admitted "+label);
        }

        var prior=Read(Report(owner,1,Array.Empty<(long,RidgeOrderResult)>()),null,out var empty);
        Require(prior.Seat==owner.Seat && empty.Length==0,"Search receipt baseline crossed seats");
        var good=Report(owner,2,new[]{(sequence,Refusal(owner,scout))});
        // The outcome is last. Mutate the independently specified wire
        // fields after the writer accepted the valid refusal.
        const int outcomeBytes=sizeof(long)+7*sizeof(int)+2*sizeof(byte);
        const int unitOffset=sizeof(long)+sizeof(int),stageOffset=unitOffset+sizeof(int);
        int tail=good.Length-outcomeBytes;
        void RejectPacket(byte[] packet,string label)
        {
            Reject(()=>Read(packet,prior,out _),label);
            Require(reader.Epoch==epoch && reader.Revision==1,"Rejected "+label+" advanced the report");
        }
        void Alter(int offset,Action<BinaryWriter> write,string label)
        {
            var changed=(byte[])good.Clone();
            using(var output=new BinaryWriter(new MemoryStream(changed,true)))
            {
                output.BaseStream.Position=tail+offset;
                write(output);
            }
            RejectPacket(changed,label);
        }
        Alter(0,w=>w.Write(0L),"unsolicited sequence-zero refusal");
        Alter(unitOffset,w=>w.Write(0),"non-actor refusal");
        Alter(stageOffset,w=>w.Write((byte)RidgeOrderStage.Accepted),"success with search refusal");
        Alter(stageOffset+sizeof(byte),w=>w.Write(byte.MaxValue),"unknown reason");
        int otherUnit=Headquarters(other).Id;
        RejectPacket(Report(other,2,new[]{(sequence,Refusal(other,otherUnit))}),"other seat's report");
        Reject(()=>Report(owner,2,new[]{(sequence,Refusal(other,otherUnit))}),"other seat's result under this report");

        var current=Read(good,prior,out var outcomes);
        var result=outcomes.Single();
        Require(reader.Revision==2 && current.Seat==owner.Seat && result.Sequence==sequence &&
            result.Result.Seat==owner.Seat && result.Result.Unit==scout &&
            result.Result.Stage==RidgeOrderStage.Refused && result.Result.Reason==RidgeReason.SearchIncomplete,
            "Search refusal did not survive the settled private report");
        Reject(()=>orders.Publish(new[]{(sequence,Refusal(current,Headquarters(current).Id))},current),
            "unrelated actor");
        Reject(()=>orders.Publish(new[]{(sequence+1,result.Result)},current),"unsubmitted sequence");
        Require(!orders.TryRead(out _),"An unrelated outcome mutated the pending inbox");

        var stop=new Directive(Maneuver.Stop,scout);
        long stopSequence=orders.Enqueue(stop);
        Require(orders.Dequeue().Order.Equals(stop),"Search receipt lost its submitted Stop");
        Reject(()=>orders.Publish(new[]{result,(stopSequence,Refusal(current,scout))},current),
            "search refusal for a Stop on the same actor");
        Require(!orders.TryRead(out _),"Invalid Stop decision published the earlier valid March refusal");

        var stopped=new RidgeOrderResult(current.Tick,current.Seat,scout,RidgeOrderStage.Accepted);
        Reject(()=>orders.Publish(new[]{result,(stopSequence,stopped),(sequence,stopped)},current),
            "changed retry after two undecided outcomes");
        Require(!orders.TryRead(out _),"A changed in-batch retry partially published the batch");
        orders.Publish(new[]{result,(stopSequence,stopped),result},current);
        Require(orders.TryRead(out var receipt) && receipt.Decision && receipt.Sequence==sequence &&
            receipt.Order.Equals(march) && receipt.Result.Reason==RidgeReason.SearchIncomplete,
            "Search refusal did not settle the matching March after the invalid batch");
        Require(orders.TryRead(out var stopReceipt) && stopReceipt.Decision && stopReceipt.Sequence==stopSequence &&
            stopReceipt.Order.Equals(stop) && stopReceipt.Result.Stage==RidgeOrderStage.Accepted &&
            stopReceipt.Result.Reason==RidgeReason.None && !orders.TryRead(out _) && !orders.Retry(sequence) &&
            !orders.Retry(stopSequence),"Ordinary reply did not settle the original Stop exactly once");

        long next=orders.Enqueue(stop);
        Require(orders.Dequeue().Order.Equals(stop),"Retry control lost the next submitted Stop");
        Reject(()=>orders.Publish(new[]{(next,stopped),(sequence,stopped)},current),
            "changed retry for a published sequence");
        Require(!orders.TryRead(out _),"A changed retry published an unrelated new decision");
        orders.Publish(new[]{result,(next,stopped),result},current);
        Require(orders.TryRead(out var only) && only.Sequence==next && !orders.TryRead(out _),
            "Identical retries changed the order or count of new decisions");

        var batch=new (long Sequence,RidgeOrderResult Result)[1];
        for (int i=3;i<DuelOrders.Window;i++)
        {
            batch[0]=(orders.Enqueue(stop),stopped);
            orders.Dequeue();
            orders.Publish(batch,current);
            Require(orders.TryRead(out _),"Retry-window control lost a decision");
        }
        orders.Publish(new[]{result},current);
        Require(!orders.TryRead(out _),"Oldest retained retry published a second decision");
        next=orders.Enqueue(stop);
        orders.Dequeue();
        Reject(()=>orders.Publish(new[]{(next,stopped),result},current),"expired retry");
        Require(!orders.TryRead(out _),"Expired retry partially published a batch");
        orders.Publish(new[]{(next,stopped)},current);
        Require(orders.TryRead(out var final) && final.Sequence==next && !orders.TryRead(out _),
            "Expired retry advanced or blocked the next decision");
    }

    private static DuelView? Offer(DuelHost.ViewWriter writer, Duel game, int seat,
        Func<int,Duel.WorldGeneration> publish, bool awaitingOpening=false)
    {
        int before=game.ReportConstructions;
        Require(writer.Request(game,seat,out bool due,awaitingOpening) && game.ReportConstructions==before,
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
            Require(clearArray,"uncleared private bytes returned to pool");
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
        // A committed opening can already include combat. The network
        // projection carries the cursor, while Request queues the seat's
        // events. Compare with the independent direct-view history.
        var opening=game.View(seat).Events.ToArray();
        long revision=0;
        writer.Start(stream);
        DuelView Deliver(Duel.WorldGeneration cut,int visits)
        {
            var report=cut.View(seat);
            Require(writer.Send(report,cut.Number),"immutable private handoff rejected");
            Sent(writer,++revision);
            Require(writer.EncodedRows==(visits<0 ? report.Units.Length : visits),
                $"actor work {writer.EncodedRows} at {cut.Number}, expected {visits}");
            long start=oracle.Length;
            DuelTransport.WriteReport(direct,writer.Epoch,revision,report,
                revision==1 ? opening : Array.Empty<BattleEvent>(),0,
                Array.Empty<(long,RidgeOrderResult)>());
            Require(writer.EncodedBytes+writer.CopiedBytes+writer.SharedBytes==oracle.Length-start &&
                (visits!=0 || writer.SharedBytes>0 && writer.CopiedBytes==0),"duplicated or missing body bytes");
            Require(stream.Length==oracle.Length && stream.GetBuffer().AsSpan(0,(int)stream.Length)
                .SequenceEqual(oracle.GetBuffer().AsSpan(0,(int)oracle.Length)),"private report bytes or length changed");
            return report;
        }

        try
        {
            Require(writer.Request(game,seat,out bool initial) && initial,"missing initial private demand");
            var start=publish((1<<seat)|(1<<ally));
            var first=Deliver(start,-1);
            var scout=first.ReportedContact(id)!;
            Require(scout.Seat==ally && scout.Sighting>0 && !writer.Send(first,start.Number),
                "stale generation or missing shared scout");
            SearchIncompleteReceipt(start.View(ally),first,id);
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
            using var retained=new ReportChanges();
            using (var body=new DuelTransport.ReportBody(pool))
            {
                var events=Array.Empty<BattleEvent>();
                var none=Array.Empty<(long,RidgeOrderResult)>();
                body.Build(writer.Epoch,1,first,opening,0,none,start.Number);
                bool closedForWrites=false;
                try { _=((IBufferWriter<byte>)body).GetMemory(1); }
                catch (InvalidDataException) { closedForWrites=true; }
                Require(closedForWrites,"mutable report storage escaped the writer");
                void Reject(int epoch,long number,DuelView view)
                {
                    try { body.Build(epoch,2,view,events,0,none,number); }
                    catch (InvalidDataException) { return; }
                    throw new InvalidOperationException("foreign or stale report reference");
                }
                Reject(writer.Epoch,start.Number,first);
                Reject(writer.Epoch,skipped.Number,foreign);
                Reject(writer.Epoch==1 ? 2 : 1,quiet.Number,quiet.View(seat));
                // A malformed final reply fails after the shared actor pages
                // were borrowed. Neither directory may survive this failure.
                var bad=new RidgeOrderResult(first.Tick,ally,0,RidgeOrderStage.Refused,RidgeReason.Unavailable);
                bool stopped=false;
                try { body.Build(writer.Epoch,2,quiet.View(seat),events,1,new[]{(1L,bad)},quiet.Number); }
                catch (InvalidDataException) { stopped=true; }
                Require(stopped && pool.Rented>0 && pool.Returned==pool.Rented,"failed report retained a lease");
                body.Build(writer.Epoch,2,quiet.View(seat),events,0,none,quiet.Number);
                Require(body.Dense,"abandoned bytes reused as a baseline");
                var image=body.Build(writer.Epoch,3,recovered,events,0,none,recovery.Number);
                Require(body.Dense,"skipped generation silently reused stale bytes");
                using var packed=new MemoryStream();
                retained.Select(image,packed,writer.Epoch,seat,3,0,true);
            }
            Require(pool.Returned<pool.Rented,"writer shutdown released a retained baseline");
            retained.Revoke();
            Require(pool.Returned==pool.Rented,"private page lease survived history revocation");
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
        Console.WriteLine("PASS private body cold, quiet, one changed row, missed generation, transfer, revoke and failed lease");
    }

    private static void IncrementalReports()
    {
        var game=DuelChecks.DemandRoster();
        int id=game.StageObservedTransfer(0);
        var publish=game.NetworkPublisher();
        var writer=new DuelHost.ViewWriter();
        var policy=new ReportPolicy(ReportPolicy.DefaultDepth,ReportPolicy.FullPercent);
        var rx=new DuelTransport.Receiver(policy);
        var control=new DuelTransport.Receiver();
        DuelView? directView=null;
        using var stream=new MemoryStream();
        writer.Start(stream,true,policy);
        DuelView? prior=null;
        long revision=0;
        int pos=0,lastSize=0;
        long full=0,changes=0,copied=0;
        var lengths=new int[policy.Depth];

        var opening=game.View(0).Events.ToArray();
        byte[] Full(DuelView view,BattleEvent[]? events=null)
        {
            using var output=new MemoryStream();
            using var direct=new BinaryWriter(output);
            DuelTransport.WriteReport(direct,writer.Epoch,revision,view,events??view.Events.ToArray(),0,
                Array.Empty<(long,RidgeOrderResult)>());
            return output.ToArray();
        }

        DuelView Deliver(bool delta,int visits,int resize=0,bool acknowledge=true)
        {
            var view=Offer(writer,game,0,publish) ?? throw new InvalidOperationException("missing private demand");
            Sent(writer,++revision);
            int count=checked((int)stream.Length-pos);
            using var input=new BinaryReader(new MemoryStream(stream.GetBuffer(),pos,count,false));
            pos+=count;
            byte tag=input.ReadByte();
            Require((tag==DuelTransport.Changes)==delta && writer.EncodedRows==(visits<0 ? view.Units.Length : visits),
                $"unexpected report {revision} tag {tag}, actor work {writer.EncodedRows}");
            var decoded=tag switch
            {
                DuelTransport.Gzip=>rx.Unpack(input,prior,out _),
                DuelTransport.Changes=>rx.Update(input,prior),
                _=>throw new InvalidDataException("expected a recoverable private frame")
            } ?? throw new InvalidDataException("missing retained page");
            byte[] raw=revision==1 ? Full(view,opening) : Full(view);
            if(delta) changes+=count; else full+=count;
            copied+=writer.CopiedBytes;
            lengths[(revision-1)%policy.Depth]=raw.Length;
            Require(writer.FullBytes==full && writer.DeltaBytes==changes && writer.SentBytes==pos &&
                writer.RowCopyBytes==copied && writer.HistoryBytes==lengths.Sum() &&
                writer.PeakHistoryBytes<=DuelTransport.MaxReport && writer.InFlightBytes==0,
                $"incorrect private delivery accounting at {revision}");
            using var plain=new BinaryReader(new MemoryStream(raw,false));
            Require(plain.ReadByte()==DuelTransport.Report,"independent frame tag");
            directView=control.Read(plain,directView,out _);
            Require(Full(directView).SequenceEqual(Full(decoded)) && input.BaseStream.Position==count &&
                writer.EncodedBytes+writer.CopiedBytes+writer.SharedBytes==raw.Length &&
                (lastSize==0 || raw.Length-lastSize==resize),"incorrect private body or length");
            if(delta && visits==0)
            {
                Require(writer.CopiedBytes==0 && writer.SkippedBytes>0 && writer.SharedBytes==writer.SkippedBytes,
                    $"unchanged actor body copied {writer.CopiedBytes}, shared {writer.SharedBytes}, skipped {writer.SkippedBytes}");
                if(resize==0) Require(writer.ComparedBytes<raw.Length,"unchanged actor body traversed again");
            }
            if(acknowledge) Require(rx.Acknowledge==revision && writer.Acknowledge(revision),"acknowledgement lost");
            prior=decoded;
            lastSize=raw.Length;
            return decoded;
        }

        try
        {
            var first=Deliver(false,-1);
            // Drain any opening events exactly once. A resized patch searches
            // for the split, so measure quiet reuse on the next equal-size cut.
            if(opening.Length!=0)
                Deliver(true,0,Full(first,Array.Empty<BattleEvent>()).Length-lastSize);
            Deliver(true,0,acknowledge:false);
            Console.WriteLine($"Quiet network cut encoded {writer.EncodedBytes} of {lastSize} bytes, " +
                $"shared {writer.SharedBytes}, compared {writer.ComparedBytes}, skipped {writer.SkippedBytes}");
            var actor=first.ReportedContact(id)!;
            game.StageProjection(id,true,actor.Heading==0 ? 1 : 0);
            Deliver(true,1); // still using the prior acknowledged body
            game.StageProjection(id,false,1);
            Deliver(true,1,DirectiveCodec.Size);
            Require(game.Apply(0,new Directive(Maneuver.Stop,id)),"stop failed to clear queued order");
            Deliver(true,1,-DirectiveCodec.Size);
            Require(writer.Acknowledge(0) && writer.Acknowledge(revision) && writer.Acknowledged==0,
                "late pulse undid a recovery request");
            Deliver(false,0);
            Deliver(true,0);
        }
        finally { writer.Complete(); }
        Require(writer.Failure.Length==0 && writer.HistoryBytes==0 && writer.RowCopyBytes>0 &&
            writer.EncodeTicks>0 && writer.MaxQueueTicks<=writer.MaxAge && writer.MaxWriteTicks<=writer.MaxAge,
            "sparse delivery failed or retained an inactive baseline");
        Console.WriteLine($"PASS {revision} reports, {full} full and {changes} delta wire bytes, " +
            $"{copied} copied row bytes, {writer.PeakHistoryBytes} peak logical reference bytes");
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
        long through;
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
            last.Events.Length==through && last.Events.Select((e,i)=>e.Serial==i+1L).All(ok=>ok) &&
            gate.Position==gate.Length,"lost, repeated or reordered state, decision or cue");
    }

    private static void CancelledReport()
    {
        var game=Duel.RidgeVolleyFixture();
        var publish=game.NetworkPublisher();
        var writer=new DuelHost.ViewWriter();
        using var gate=new DelayedStream();
        writer.Start(gate,true);
        try
        {
            Require(Offer(writer,game,0,publish)!=null && gate.Entered.Task.Wait(2000) &&
                writer.InFlightBytes>0 && writer.HistoryBytes>0,"failure probe did not stall");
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
            writer.InFlightBytes==0 && writer.HistoryBytes==0 && writer.FullBytes==0 && writer.DeltaBytes==0 &&
            writer.MaxWriteTicks>0 && !writer.Acknowledge(1) && !writer.CanDecide && !writer.Request(game,0,out _),
            "failed write retained or reopened a private queue");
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
        Require(Offer(writer,game,0,publish,awaitingOpening:true)?.Controls(1)==true,"missing queued grant");
        long queued=Stopwatch.GetTimestamp();
        Issue(2);
        Require(game.Apply(1,new Directive(Maneuver.Concede)) &&
            Offer(writer,game,0,publish,awaitingOpening:true)==null,
            "grant loss projected a second queued copy");
        long held=Stopwatch.GetTimestamp()-queued;
        writer.Start(stream);
        try
        {
            Wait(()=>Offer(writer,game,0,publish,awaitingOpening:true)!=null,"revocation blocked replacement opening");
            Sent(writer,1);
            Require(Offer(writer,game,0,publish,awaitingOpening:true)==null,
                "unconfirmed replacement opening released another report");
            Require(writer.MaxQueueTicks>=held && writer.Acknowledge(1) && writer.Acknowledged==1 &&
                writer.Request(game,0,out bool due) && due,
                "queue delay missing, discarded grant consumed the replacement revision or confirmation did not resume demand");
        }
        finally { writer.Complete(); }
        stream.Position=0;
        using var reader=new BinaryReader(stream);
        Require(writer.SentFrames==1 && reader.ReadByte()==DuelTransport.Report,"queued grant crossed retirement");
        var last=new DuelTransport.Receiver().Read(reader,null,out var replies);
        Require(!last.InPlay(1) && !last.Controls(1) && last.KeepAlloy==2*RidgeStanding.ReserveStep &&
            replies.Select(x=>x.Sequence).SequenceEqual(new long[]{1,2}) && stream.Position==stream.Length,
            "queued retirement dropped a decision or exposed the old grant");
    }

    // The lobby has no mid-game replacement. Exercise a fresh connection to
    // the verified replay position through the same assigned Peer and codec.
    internal static void FreshSession()
    {
        const int seat=0,ally=1;
        var game=DuelChecks.DemandRoster();
        using var recording=Scenario.Record(game);
        using var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start(1);
        byte[] invite=Encoding.ASCII.GetBytes(Guid.NewGuid().ToString("N"));

        static void SameDeposits(DuelView expected,DuelView received)
        {
            Require(expected.Seat==received.Seat && received.Layout.SameDeposits(expected.Layout) &&
                !received.Layout.HasPrivateDeposits && !received.Layout.Survey.HasPrivateDeposits &&
                expected.ObservedSeams==received.ObservedSeams &&
                expected.Remaining.SequenceEqual(received.Remaining) &&
                expected.SurveyTicks.SequenceEqual(received.SurveyTicks),"session changed authorized deposits");
        }
        DuelView Send(HostSeat client,Duel match,bool delta,bool shared)
        {
            var direct=match.View(seat);
            Require(client.Peer.Send(direct),"session refused a current report");
            var view=client.Read(delta);
            match.CheckViewerRows(view);
            SameDeposits(direct,view);
            Require(view.InPlay(ally)==shared && view.Controls(ally)==shared &&
                ((view.SightMask & (1<<ally))!=0)==shared,"wrong grants after session transition");
            return view;
        }
        void Pulse(HostSeat client,Duel match,long expected)
        {
            client.Ack();
            Require(client.Peer.Receive(match,seat,out bool changed) && !changed &&
                client.Peer.Acknowledged==expected,$"expected session acknowledgment {expected}, got {client.Peer.Acknowledged}");
        }

        DuelView held,lost;
        int before=recording.InputCount;
        var friendly=game.View(ally);
        using(var original=new HostSeat(listener,invite,game,seat))
        {
            Require(original.Peer.Bind(game,seat),"first private session refused");
            held=Send(original,game,false,true);
            Pulse(original,game,1);
            Send(original,game,true,true);
            Require(game.Apply(ally,new Directive(Maneuver.Concede)) && original.Peer.Request(out _) &&
                original.Peer.Acknowledged==0,"existing grant acknowledgment survived revocation");
            Pulse(original,game,0); // A real delayed pulse for the second report.
            lost=Send(original,game,false,false);
            Pulse(original,game,3);
            Send(original,game,true,false);
        }
        var recorded=recording.Capture();
        recorded.Verify();
        // Same tick, distinct order cursors. The old reader stays valid and
        // the revoked seat gets no observations added by a viewer switch.
        var cursor=recorded.Open(game.Tick,before);
        var earlier=cursor.Observe(seat);
        SameDeposits(held,earlier);
        SameDeposits(friendly,cursor.Observe(ally));
        cursor.Seek(game.Tick);
        SameDeposits(lost,cursor.Observe(seat));
        Require(held.Controls(ally) && !lost.Controls(ally) &&
            Enumerable.Range(0,held.Layout.SiteTotal).Any(id=>!held.Layout.TrySite(id,out _) && !lost.Layout.TrySite(id,out _)),
            "no undisclosed deposit or held grant across revocation");
        cursor.Seek(game.Tick,before);
        SameDeposits(held,cursor.Observe(seat));
        var replay=recorded.Fork(game.Tick);
        Require(game.SaveState().SequenceEqual(replay.SaveState()),"restored session changed authority");
        using var fresh=new HostSeat(listener,invite,replay,seat);
        Require(fresh.Peer.Bind(replay,seat) && fresh.Peer.Acknowledged==0,"new connection inherited an acknowledgment");
        SameDeposits(lost,Send(fresh,replay,false,false));
        Pulse(fresh,replay,1);
        Send(fresh,replay,true,false);
        SameDeposits(held,earlier);
        Console.WriteLine("PASS restored peer, prior grant, observed deposit positions, dates and same-tick replay");
    }

    private static void LostGrant()
    {
        const int seat=0, ally=1, enemy=2;
        var game=DuelChecks.DemandRoster();
        var publish=game.NetworkPublisher();
        var writer=new DuelHost.ViewWriter();
        using var gate=new DelayedStream();
        writer.Start(gate,true);
        var opening=game.View(seat);
        long serial;
        try
        {
            Require(Offer(writer,game,seat,publish)?.Controls(ally)==true && gate.Entered.Task.Wait(2000),
                "missing allied grant");
            int held=writer.HistoryBytes,wire=writer.InFlightBytes;
            long stalled=Stopwatch.GetTimestamp();
            game.StageRosterGun(ally,0,automatic:true);
            game.StageRosterGun(enemy,game.Config.Reach(Hull.Patrol)/2);
            game.Step();
            serial=game.WatchSerial(seat);
            Require(serial>opening.EventSerial && Offer(writer,game,seat,publish)==null,"shared volley was not queued");
            Require(game.Apply(ally,new Directive(Maneuver.Concede)) && game.WatchSerial(seat)==serial &&
                game.EventsRetired(seat)==serial && Offer(writer,game,seat,publish)==null,
                "same-serial revocation missed during coalescing");
            Require(held>0 && wire>0 && writer.HistoryBytes==held && writer.InFlightBytes==wire && !writer.Queued,
                "stalled seat observer retained another report");
            long wait=Stopwatch.GetTimestamp()-stalled;
            gate.Release.TrySetResult();
            Sent(writer,1);
            Require(writer.MaxWriteTicks>=wait && writer.FullBytes==wire,"stalled write age or volume missing");
            Require(writer.Acknowledge(1) && writer.Acknowledged==0,
                $"retired in-flight grant restored acknowledgment {writer.Acknowledged}, expected 0");
            Require(Offer(writer,game,seat,publish)!=null,"lost deferred authorization cut");
            Sent(writer,2);
            Require(writer.SharedBytes==0 && writer.SkippedBytes==0 && writer.HistoryBytes==writer.EncodedBytes,
                "revocation retained an old page");
            Require(writer.Acknowledge(1) && writer.Acknowledged==0 && Offer(writer,game,seat,publish)!=null,
                "late acknowledgement restored a revoked reference");
            Sent(writer,3);
            Require(writer.Acknowledge(3) && writer.Acknowledge(2) && writer.Acknowledged==3 &&
                Offer(writer,game,seat,publish)!=null,"reordered pulse rewound the post-cut reference");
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
            Require(previous!=null && (i==1 ?
                previous.Controls(ally) && previous.Events.SequenceEqual(opening.Events) :
                previous.Events.Length==0 && !previous.InPlay(ally) && !previous.Controls(ally) && (previous.SightMask & (1<<ally))==0 &&
                previous.EffectsThrough==serial && previous.EventSerial==serial),
                "revoked cue, controller or viewer survived a missed state");
        }
        Require(gate.Position==gate.Length && writer.Failure.Length==0 && writer.HistoryBytes==0 &&
            writer.InFlightBytes==0 && writer.Acknowledged==0 && !writer.Acknowledge(4),
            "unexpected grant traffic or stale cursor after drain");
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
