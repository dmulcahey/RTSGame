#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal void CheckEventBatches()
        {
            using var edit=new Scenario.Edit(this);
            static void Expect(bool ok,string reason)
            { if(!ok) throw new InvalidOperationException(reason); }
            static void Reject(Action action,string reason)
            {
                try { action(); }
                catch(InvalidOperationException) { return; }
                catch(ArgumentOutOfRangeException) { return; }
                throw new InvalidOperationException(reason);
            }

            const int owner=0,masked=1,hidden=2;
            var host=units.First(u=>u.Kind==Hull.Base && u.Seat==owner);
            var source=units.First(u=>u.Kind==Hull.Worker && u.Seat==owner);
            var start=(long[])shotSerial.Clone();
            long full=audienceSerial;
            var batch=new ImpactBatch(this);
            int size=BattleEvent.HistoryLimit;
            Reject(()=>batch.Begin(size+1,size),"Accepted an undersized event batch");
            batch.Begin(size,size);
            Impact Hit(int amount) => new Impact(new BattleEvent {
                Damage=amount,Outcome=RidgeImpactOutcome.Hull,Source=source.Id,Target=host.Id,
                X=source.MapX,Y=source.MapY,TX=host.MapX+1,TY=host.MapY
            },(1<<owner)|(1<<masked),1<<owner,host.MapX,host.MapY);

            // Positive damage without a hull outcome cannot survive a saved match.
            var invalid=Hit(1).Fact;
            invalid.Outcome=RidgeImpactOutcome.None;
            Expect(Hit(1).Fact.ValidPayload() && !invalid.ValidPayload(),"Unclassified damage in the event batch");

            // Complete disjoint logical partitions in reverse order. The
            // primary slot and final admitted slot are both real outputs.
            batch.Put(size-1,Hit(2));
            batch.Put(0,Hit(1));
            Reject(()=>batch.Put(size,Hit(3)),"Accepted event beyond the final slot");
            Reject(()=>batch.Put(0,Hit(3)),"Replaced an earlier hit");
            Expect(shotSerial.SequenceEqual(start),"Tentative events escaped");
            batch.Commit(this);
            Reject(()=>batch.Commit(this),"Replayed a released volley");
            var first=EventsSince(owner,start[owner]);
            var redacted=EventsSince(masked,start[masked]);
            Expect(first.Events.Select(e=>e.Damage).SequenceEqual(new[]{1,2}) &&
                first.Events.All(e=>e.Source==source.Id && e.Tick==Tick && e.TX==host.MapX+1) &&
                redacted.Events.Length==2 && redacted.Events.All(e=>e.Source==-1 && e.X==host.MapX &&
                    e.TX==e.X && e.Y==host.MapY && e.TY==e.Y) &&
                EventsSince(hidden,start[hidden]).Events.Length==0 && audienceSerial==full+2,
                "Impact order, privacy or observer fan-out changed");
            var watched=audience![0].ToArray().Where(e=>e.Serial>full);
            Expect(watched.SequenceEqual(first.Events.Select(e=>{e.Serial+=full-start[owner];return e;})),
                "Full audience order changed");
            Reject(()=>EventsSince(RidgeWatch.All,0),"Full audience reached a seat cursor");
            Reject(()=>EventsSince(owner,-1),"Accepted a negative cursor");
            Reject(()=>EventsSince(owner,first.Through+1),"Cursor advanced beyond the stream");

            var held=recentShots[owner].Snapshot();
            Reject(()=>held[0]=default,"Writable event snapshot");
            Reject(()=>first.Events[0]=default,"Writable event cursor");
            var detached=first.Events.ToArray();
            detached[0]=default;
            var publish=LivePublisher();
            var delayed=publish(owner);
            var peer=new DuelHost.ViewWriter();
            Expect(peer.Send(View(owner)) && peer.Request(this,owner,out _) &&
                !new DuelHost.ViewWriter().Send(delayed.View(RidgeWatch.All)),
                "Host rejected a valid block report or admitted a Full stream");
            var idleWork=audience![masked+1].Work;
            var again=EventsSince(owner,start[owner]);
            Expect(again.Events[0].Damage==1 && ReferenceEquals(held,recentShots[owner].Snapshot()) &&
                EventsSince(owner,first.Through-1).Events.Single().Damage==2 &&
                EventsSince(owner,first.Through).Events.Length==0,"Reader consumed or rewrote a peer's events");
            RetireEvents();
            var cut=EventsSince(owner,start[owner]);
            Expect(cut.Events.Length==0 && cut.Revoked==first.Through && cut.Retired==cut.Revoked &&
                EventsRetired(owner)==cut.Revoked,"Same-serial revocation lost");
            RidgeServiceEvent(source,host,1);
            var changed=publish(owner);
            var later=changed.View(owner);
            var earlier=delayed.View(masked);
            Expect(earlier.Events.Count(e=>e.Serial>start[masked] && e.Source==-1)==2 &&
                delayed.View(hidden).EventSerial==start[hidden] &&
                later.EffectsThrough==first.Through && later.Events[^1].Repaired==1 &&
                audience![masked+1].Work.Equals(idleWork) &&
                peer.Request(this,owner,out _) && !peer.Send(delayed.View(owner)),
                "Inactive history copied, delayed audience leaked or stale grant survived a cut");
            Expect(EventsSince(owner,start[owner]).Events.Single().Repaired==1 &&
                EventsSince(masked,redacted.Through).Events.Length==0 &&
                held[held.Length-1].Damage==2,"Private service escaped or replaced a held publication");
            var state=SaveState();
            var restored=RestoreState(state,Scale);
            Reject(()=>{batch.Begin(size,size);batch.Put(0,Hit(1));batch.Commit(restored);},
                "Batch crossed a match boundary");
            batch.Release();
            Expect(restored.SaveState().SequenceEqual(state) &&
                restored.EventsSince(owner,start[owner]).Events.Single().Repaired==1 &&
                restored.EventsRetired(owner)==first.Through,"Restored cursor moved");

            var ring=new BattleHistory();
            for(int i=1;i<=3;i++)
                BattleEvent.Retain(ring,new BattleEvent{Tick=i,Serial=i},2,2);
            var tail=new BattleEventBatch(owner,3,3,0,ring,0);
            Expect(tail.Retired==1 && tail.Revoked==0 && tail.Events.Select(e=>e.Serial).SequenceEqual(new long[]{2,3}),
                "Lost prefix was not retired or wrap order changed");
            BattleEvent.Expire(ring,3+BattleEvent.RetentionTicks);
            var empty=new BattleEventBatch(owner,3+BattleEvent.RetentionTicks,3,0,ring,0);
            Expect(empty.Retired==3 && empty.Events.Length==0,"Aged-out tail lost its high-water mark");

            // Keep an early publication and a narrow unread suffix across
            // subsequent appends, directory rotation, expiration and clear.
            const int width=BattleHistory.BlockSize,capacity=2*width+5;
            var log=new BattleHistory();
            int serial=0;
            void Push()
            {
                ++serial;
                log.Enqueue(new BattleEvent{Serial=serial,Tick=(serial-1)/width,Source=source.Id},capacity);
            }
            for(int i=0;i<2*width+1;i++) Push();
            var old=log.Snapshot();
            var warm=log.Work;
            Expect(ReferenceEquals(old,log.Snapshot()) && log.Work.Equals(warm) &&
                warm.Rows==serial && warm.Blocks==3 && warm.Detached==0,"Warm read copied events");
            Push();
            var added=log.Snapshot();
            Expect(added.Length==old.Length+1 && added[^1].Serial==serial &&
                log.Work.Rows==warm.Rows+1 && log.Work.References==warm.References &&
                log.Work.Blocks==warm.Blocks,"Changed tail recopied retained history");
            Reject(()=>_=old[old.Length],"An earlier publication read a future slot");
            var cursor=new BattleEventBatch(owner,added[^1].Tick,serial,serial-1,log,0);
            Reject(()=>_=cursor.Events[-1],"A cursor read a revoked event");
            Reject(()=>new BattleEventBatch(owner,0,serial,serial+1,log,0),"Accepted future revocation");
            Reject(()=>new BattleEventBatch(owner,0,serial+1,0,log,0),"Accepted missing high-water mark");
            while(log.Count<capacity) Push();
            Reject(()=>log.Enqueue(default,capacity),"Overwrote the last retained slot");
            for(int i=0;i<capacity*4;i++)
            {
                log.Dequeue();
                Push();
                var now=log.Snapshot();
                Expect(log.LiveBlocks<=4 && now.Length==capacity && now[0].Serial==serial-capacity+1 &&
                    now[^1].Serial==serial && now[width].Serial==serial-capacity+1+width,
                    "Wrapped event directory lost its head, middle or tail");
            }
            var wrapped=log.Snapshot();
            Expect(wrapped.Select(e=>e.Serial).SequenceEqual(Enumerable.Range(serial-capacity+1,capacity).Select(n=>(long)n)) &&
                Enumerable.Range(0,capacity).All(i=>log[i].Serial==wrapped[i].Serial),
                "Checkpoint iteration differed from a wrapped publication");
            BattleEvent.Expire(log,wrapped[0].Tick+BattleEvent.RetentionTicks);
            Expect(log.Count>0 && log.Count<capacity && log.Peek().Tick>wrapped[0].Tick,
                "Expiry failed to release exactly the oldest tick");
            var surviving=log.Snapshot();
            BattleEvent.Expire(log,wrapped[^1].Tick+BattleEvent.RetentionTicks);
            Expect(log.LiveBlocks==0 && log.Snapshot().Length==0,"Expired blocks remained attached");
            Push();
            var cleared=log.Snapshot();
            log.Clear();
            log.Enqueue(new BattleEvent{Serial=1,Source=-1},capacity);
            var totals=log.Work;
            Expect(log.Snapshot()[0].Source==-1 && cleared[0].Source==source.Id &&
                old.Select(e=>e.Serial).SequenceEqual(Enumerable.Range(1,old.Length).Select(n=>(long)n)) &&
                cursor.Events.Single().Serial==cursor.Through && surviving[^1].Serial==serial-1 &&
                totals.Detached==0 && totals.References<totals.Rows && totals.Blocks<totals.Rows/2 &&
                totals.Published>totals.Rows*width,"Held history changed or published rows were recopied");
            Console.WriteLine($"event blocks={totals.Blocks} written={totals.Rows} references={totals.References} "+
                $"flatRowsAvoided={totals.Published} detached={totals.Detached}");

            var room=new Quarters(host);
            quarters.Add(room);
            room.Departed(Tick-RidgeShelter.EvacuationTicks+1);
            ShelterStep();
            Expect(host.Room==room,"Evacuation ended before its gameplay deadline");
            bool retainedBeforeDeadline = host.Room == room;
            int pendingDeadline = room.NoticeUntil;
            room.Departed(Tick-RidgeShelter.EvacuationTicks);
            ShelterStep();
            Expect(host.Room==null,"An empty shelter survived the evacuation deadline");
            Scenario.ObserveDirectOutcome("EVENT_BATCH", "evacuation-events", new
            {
                Host = host.Id,
                Tick,
                PendingDeadline = pendingDeadline,
                ExpiredDeadline = room.NoticeUntil,
                RetainedBeforeDeadline = retainedBeforeDeadline,
                EmptyAtDeadline = host.Room == null
            });
        }
    }

    internal static class EventBatchChecks
    {
        internal static void Run() => DuelChecks.EventBatches();
    }

    public static partial class DuelChecks
    {
        internal static void EventBatches()
        {
            var game=MatchFixtures.Create(4);
            game.OpenAudience();
            CommitRoster(game);
            game.CheckEventBatches();
            Console.WriteLine("PASS ordered partitions, private cursors, overflow, expiry, restore and evacuation");
        }
    }
}
