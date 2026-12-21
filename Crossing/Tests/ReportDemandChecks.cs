#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading;
using Crossing;

internal static partial class NetworkChecks
{
    internal static void ReportDemandChecks()
    {
        StalledSeat();
        LostGrant();
        QueuedGrant();
        CancelledReport();
        OrderOverflow(FrozenGame().View(0));
        Console.WriteLine("PASS private projection on demand, ordered retry, grant cut, recovery and bounded admission");
    }

    private static DuelView? Offer(DuelHost.ViewWriter writer, Duel game, int seat)
    {
        int before=game.ReportConstructions;
        Require(writer.Request(game,seat,out var view),"private demand refused");
        Require(game.ReportConstructions-before==(view==null ? 0 : 1),"unused or duplicate private projection");
        if (view != null)
            Require(view.Seat==seat && view.Tick==game.Tick && view.Events.Length==0 &&
                view.EventSerial==game.WatchSerial(seat) && writer.Send(view),"invalid detached projection");
        return view;
    }

    private static void Sent(DuelHost.ViewWriter writer,long frames) =>
        Wait(()=>Interlocked.Read(ref writer.SentFrames)==frames,$"missing private report {frames}");

    private static void StalledSeat()
    {
        var game=Duel.RidgeVolleyFixture();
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
            var opening=Offer(slow,game,0) ?? throw new InvalidOperationException("missing first projection");
            Require(gate.Entered.Task.Wait(2000) && Offer(fast,game,1)!=null,"missing independent writers");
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
                Require(Offer(slow,game,0)==null && !slow.CanDefer(game,0),"stalled seat built a superseded view");
                Require(Offer(fast,game,1)!=null,"slow seat blocked another viewer");
                Sent(fast,++sent);
            }
            Require(commands.Received==2 && game.Apply(1,new Directive(Maneuver.Concede)) &&
                Offer(slow,game,0)?.Winner==0,"final state waited for a nonexistent next poll");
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
        var writer=new DuelHost.ViewWriter();
        using var gate=new DelayedStream();
        writer.Start(gate);
        try
        {
            Require(Offer(writer,game,0)!=null && gate.Entered.Task.Wait(2000),"failure probe did not stall");
            game.Step();
            Require(game.Apply(1,new Directive(Maneuver.Concede)) && Offer(writer,game,0)!=null &&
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
        Require(Offer(writer,game,0)?.Controls(1)==true,"missing queued grant");
        Issue(2);
        Require(game.Apply(1,new Directive(Maneuver.Concede)) && Offer(writer,game,0)==null,
            "grant loss projected a second queued copy");
        writer.Start(stream);
        try { Wait(()=>Offer(writer,game,0)!=null,"revocation blocked replacement"); }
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
        var writer=new DuelHost.ViewWriter();
        using var gate=new DelayedStream();
        writer.Start(gate,true);
        int serial;
        try
        {
            Require(Offer(writer,game,seat)?.Controls(ally)==true && gate.Entered.Task.Wait(2000),
                "missing allied grant");
            game.StageRosterGun(ally,0,automatic:true);
            game.StageRosterGun(enemy,game.Config.Reach(Hull.Patrol)/2);
            game.Step();
            serial=game.WatchSerial(seat);
            Require(serial>0 && Offer(writer,game,seat)==null,"shared volley was not queued");
            Require(game.Apply(ally,new Directive(Maneuver.Concede)) && game.WatchSerial(seat)==serial &&
                game.EventsRetired(seat)==serial && Offer(writer,game,seat)==null,
                "same-serial revocation missed during coalescing");
            gate.Release.TrySetResult();
            Sent(writer,1);
            Require(writer.Acknowledge(1) && Offer(writer,game,seat)!=null,"lost deferred authorization cut");
            Sent(writer,2);
            Require(writer.Acknowledge(1) && Offer(writer,game,seat)!=null,"late acknowledgement refused");
            Sent(writer,3);
            Require(writer.Acknowledge(3) && Offer(writer,game,seat)!=null,"missing post-cut reference");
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
