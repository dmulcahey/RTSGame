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
            var start=(int[])shotSerial.Clone();
            int full=audienceSerial;
            var batch=new ImpactBatch(this);
            int size=BattleEvent.HistoryLimit(layout.WorldScale);
            Reject(()=>batch.Begin(size+1,size),"Accepted an undersized event batch");
            batch.Begin(size,size);
            Impact Hit(int amount) => new Impact(new BattleEvent {
                Damage=amount,Source=source.Id,Target=host.Id,
                X=source.MapX,Y=source.MapY,TX=host.MapX+1,TY=host.MapY
            },(1<<owner)|(1<<masked),1<<owner,host.MapX,host.MapY);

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
            first.Events[0]=default;
            var again=EventsSince(owner,start[owner]);
            Expect(again.Events[0].Damage==1 && ReferenceEquals(held,recentShots[owner].Snapshot()) &&
                EventsSince(owner,first.Through-1).Events.Single().Damage==2 &&
                EventsSince(owner,first.Through).Events.Length==0,"Reader consumed or rewrote a peer's events");
            RetireEvents();
            var cut=EventsSince(owner,start[owner]);
            Expect(cut.Events.Length==0 && cut.Revoked==first.Through && cut.Retired==cut.Revoked &&
                EventsRetired(owner)==cut.Revoked,"Same-serial revocation lost");
            RidgeServiceEvent(source,host,1);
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
            Expect(tail.Retired==1 && tail.Revoked==0 && tail.Events.Select(e=>e.Serial).SequenceEqual(new[]{2,3}),
                "Lost prefix was not retired or wrap order changed");
            BattleEvent.Expire(ring,3+BattleEvent.RetentionTicks);
            var empty=new BattleEventBatch(owner,3+BattleEvent.RetentionTicks,3,0,ring,0);
            Expect(empty.Retired==3 && empty.Events.Length==0,"Aged-out tail lost its high-water mark");

            var room=new Quarters(host);
            quarters.Add(room);
            room.Departed(Tick-RidgeShelter.EvacuationTicks+1);
            ShelterStep();
            Expect(host.Room==room,"Evacuation ended before its gameplay deadline");
            room.Departed(Tick-RidgeShelter.EvacuationTicks);
            ShelterStep();
            Expect(host.Room==null,"An empty shelter survived the evacuation deadline");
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
