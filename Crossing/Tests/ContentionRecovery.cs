#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal void ContentionReload(IEnumerable<int> guards,int ticks)
        {
            // A focus order can override held fire. Set only this fixture's
            // initial reload and leave ordinary AI decisions and settlement live.
            using var edit=new Scenario.Edit(this);
            foreach(int id in guards)
            {
                var gun=Find(id)!;
                if(gun.Kind!=Hull.Patrol || gun.Cooldown!=0 || ticks<=0 || ticks>gun.Period)
                    throw new InvalidOperationException("Invalid guard reload");
                gun.Cooldown=ticks;
            }
        }
    }

    public static partial class DuelChecks
    {
        private static Peak DeliveryPeak(int at)
        {
            var d=Duel.RidgeVolleyFixture(repair:true,scaled:true);
            Scenario.Audience(d);
            var p=new Peak(d);
            // Keep the entire authority history as the oracle. The transport
            // retires expired cues, but never decisions or their effects on play.
            var sender=new DuelHost.ViewWriter();
            var expected=new List<BattleEvent>();
            var results=new List<(long,RidgeOrderResult)>();
            int retired=0;
            void Stage(DuelView west)
            {
                var fresh=west.Events.Where(e=>e.Tick==west.Tick).ToArray();
                foreach(var hit in fresh)
                {
                    Require(hit.Serial==expected.Count+1,"Authority event gap before release");
                    expected.Add(hit);
                }
                Require(expected.Count==west.EventSerial,"Held event serial mismatch");
                bool sent;
                using(p.Time(Part.Views)) sent=sender.Send(west);
                Require(sent,"Sender rejected held events");
                // Compute the eligible suffix from the submitted tick, independent
                // of the packet's own cutoff and the later pump release tick.
                while(retired<expected.Count && west.Tick-expected[retired].Tick>=BattleEvent.NetworkTicks) retired++;
                Require(expected.Count-retired<BattleEvent.Backlog,"This control isolates expiry from overflow");
                p.Pending=expected.Count-retired+results.Count;
                p.Backlog=Math.Max(p.Backlog,p.Pending);
            }
            void Reserve(int seat,int amount)
            {
                Require(d.Apply(seat,new Directive(Maneuver.Reserve,0,amount,0),out var answer),"Reserve order");
                results.Add((results.Count+1,answer));
                Require(sender.Outcome(results.Count,answer),"Lost reserve result");
            }
            Reserve(0,20);
            Stage(d.View(0));
            int period=Own(d,0,Hull.Patrol).Period;
            int held=period*((BattleEvent.NetworkTicks+period-1)/period);
            for(int i=1;i<=held;i++)
            {
                d.Step();
                Stage(d.View(0));
            }
            Reserve(0,40);
            DuelView? frozen=null;
            p.After=(t,w,e)=>
            {
                if(t==Together)
                {
                    // The release time varies, never the submitted recovery payload.
                    frozen=w;
                    Stage(w);
                    p.PeakCount=w.Events.Count(hit=>hit.Tick==d.Tick && hit.Damage>0);
                    Require(p.PeakCount>20 && expected.Count>w.Events.Length && w.Events.All(hit=>hit.Serial>1),
                        $"Held volley weak or still local, peak={p.PeakCount} serial={expected.Count}");
                }
                if(t!=at) return;
                using var stream=new MemoryStream();
                using var r=new BinaryReader(stream);
                using var rx=new DuelTransport.Receiver();
                DuelView actual;
                (long,RidgeOrderResult)[] answers;
                var snapshot=frozen!;
                long acknowledged;
                Segment receive=default;
                try
                {
                    // The prefilled channel and MemoryStream complete this cut
                    // inline. Verify the send before reading the live reply.
                    using(p.Time(Part.Operation)) sender.Start(stream,gzip:true);
                    Require(sender.Failure=="" && sender.SentFrames==1,"Replacement snapshot");
                    p.Bytes=checked((int)stream.Length);
                    stream.Position=0;
                    Require(r.ReadByte()==DuelTransport.Gzip,"Compressed recovery");
                    receive=p.Time(Part.Operation);
                    actual=rx.Unpack(r,null,out answers);
                    acknowledged=sender.CanDefer(snapshot.EventSerial) && rx.Acknowledge==1 &&
                        sender.Acknowledge(rx.Acknowledge) ? sender.Acknowledged : 0;
                }
                finally
                {
                    // Include the drain in the second operation, after the
                    // live acknowledgement and outside the assertions.
                    using(receive) sender.Complete();
                }
                Require(stream.Position==stream.Length && actual.Tick==snapshot.Tick && actual.EventSerial==w.EventSerial &&
                    actual.EventSerial==expected.Count && actual.KeepAlloy==40 && answers.SequenceEqual(results) &&
                    results.Count==2 && acknowledged==1,
                    "Missing decisions, acknowledgement or recovery fence");
                Require(sender.Failure=="" && sender.SentFrames==1 && sender.Acknowledged==0 &&
                    !sender.Acknowledge(acknowledged) && sender.Acknowledged==0,
                    "Completed recovery retained or accepted an acknowledgement");
                Require(retired>0 && retired<expected.Count && expected[0].Lethal &&
                    expected.Take(retired).All(hit=>hit.Tick==1 && hit.Damage>0) &&
                    expected.Take(retired).Select(hit=>hit.Source).Distinct().Count()==70 &&
                    actual.Units.All(c=>c.Id!=expected[0].Target) && expected.Sum(hit=>hit.Repaired)==7 &&
                    actual.Events.Sum(hit=>hit.Repaired)==7 && e.Events.All(hit=>hit.Repaired==0),
                    "First volley, casualty or private service changed");
                bool Complete(DuelView packet) => packet.EffectsThrough==retired &&
                    packet.Events.SequenceEqual(expected.Skip(retired));
                Require(Complete(actual),$"Wrong recovery suffix: expected {retired} retired of {expected.Count}, " +
                    $"received {actual.Events.Length} after {actual.EffectsThrough}");
                var missed=actual.WithEvents(actual.Events.Skip(1).ToArray(),actual.EffectsThrough+1);
                Require(!Complete(missed) && !Complete(actual.WithEvents(expected.ToArray())),
                    "Accepted a missing live cue or a resurrected expired volley");
                var reference=snapshot.WithEvents(expected.Skip(retired).ToArray(),retired);
                Require(SeatPacket(reference).SequenceEqual(SeatPacket(actual)) &&
                    actual.Units.Select(c=>c.Id).SequenceEqual(snapshot.Units.Select(c=>c.Id)),
                    "Recovered seat lost state or exposed contacts");
                // Replay the identical delivery. It must never publish the
                // same decisions and volley twice.
                stream.Position=1;
                bool rejected=false;
                try { rx.Unpack(r,actual,out _); }
                catch(InvalidDataException) { rejected=true; }
                Require(rejected && rx.Revision==1,"Duplicate accepted or receipt cursor mutated");
                p.OtherCount=actual.Events.Length+answers.Length;
                p.Pending=0;
                p.Detail=$"heldFrom=0 authority={expected.Count} retired={retired} events={actual.Events.Length} outcomes={answers.Length} ack={acknowledged} channel=memory";
            };
            return p;
        }

        private static Peak EconomyPeak(Duel d,int at)
        {
            // Use ordinary Watch ticks until a mature, paid economy reaches
            // another joint planning boundary. Only the contact is staged.
            int planning=1+60*d.Config.ThinkTicks;
            for(int i=0;i<planning;i++) d.WatchTick();
            var capture=d.Recording!;
            int delivered=d.View(0).Delivered+d.View(1).Delivered;
            Require(d.Tick==planning && d.Config.PlanDue(d.Tick) && delivered>0,
                $"No economic history before contact on {d.Tick}, delivered {delivered}");
            var p=new Peak(d);
            var grid=new List<(int Seat,int X,int Y)>();
            // WatchPressure owns the scaled physical volley grid.
            Scenario.Isolated(()=>
            {
                var load=Duel.RidgeVolleyFixture(scaled:true);
                var actors=load.View(0).Units.Where(c=>c.Seat==0 && c.Kind==Hull.Patrol)
                    .Concat(load.View(1).Units.Where(c=>c.Seat==1 && c.Kind==Hull.Patrol));
                foreach(var c in actors.OrderBy(c=>c.Id)) grid.Add((c.Seat,c.X,c.Y));
            });
            var added=new HashSet<int>();
            using(new Scenario.Edit(d))
            {
                var map=d.View(0).Layout;
                foreach(var c in grid)
                    if(RidgeConvoy.Fits(map,Hull.Patrol,c.X,c.Y))
                    {
                        added.Add(d.StageScaleActor(c.Seat,Hull.Patrol,(c.X,c.Y)));
                    }
            }
            int cursor=capture.InputCount;
            p.Before=t=>
            {
                if(t==Together) using (p.Time(Part.Fixture)) d.ContentionReload(added,at);
            };
            p.After=(t,w,e)=>
            {
                if(t==Together)
                {
                    p.PeakCount=Enumerable.Range(cursor,capture.InputCount-cursor)
                        .Count(i=>capture.Input(i).Origin==InputOrigin.Decision);
                    Require(p.PeakCount==2,"Expected both seats' AI decisions");
                }
                if(t<at) Require(!d.WatchReport(-1).Events.Any(hit=>hit.Tick==d.Tick && added.Contains(hit.Source)),
                    "Combat began before reload");
                if(t==at)
                {
                    p.OtherCount=d.WatchReport(-1).Events.Count(hit=>hit.Tick==d.Tick &&
                        added.Contains(hit.Source) && added.Contains(hit.Target) && hit.Damage>0);
                    Require(p.OtherCount==added.Count && added.Count==70,
                        $"Staged {added.Count}, concentrated hits {p.OtherCount}");
                    p.Detail=$"aiSteps={planning} delivered={delivered} staged={added.Count}";
                }
            };
            return p;
        }
    }
}
