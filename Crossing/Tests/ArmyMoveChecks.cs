#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        private const int ArmyEpoch=5;
        private static byte[] MarchGroup(long first,int revision,int[] ids,int x,int y,
            int heading=900,int spacing=RidgeFormation.DefaultPitch,int turns=0,OrderFlags flags=OrderFlags.Direct) =>
            RidgeArmyGesture.Encode(ArmyEpoch,first,1,revision,ids,x,y,heading,spacing,turns,flags);

        internal static void ArmyMoveChecks()
        {
            FormationFrames();
            ArmyFrames();
            ArmyOrders(0);
            ArmyOrders(48);
            ArmyOrders(64);
        }

        private static void FormationFrames()
        {
            var flags=OrderFlags.AttackMove|OrderFlags.Cautious;
            var a=new Directive(Maneuver.March,int.MaxValue,RidgeLayout.MinX,RidgeMap.LowestY,flags:flags);
            var b=new Directive(Maneuver.March,1,RidgeLayout.MaxX,RidgeLayout.MaxY,flags:flags);
            using var data=new MemoryStream();
            using var output=new BinaryWriter(data);
            DuelTransport.WritePair(output,ArmyEpoch,long.MaxValue-1,a,b);
            data.Position=0;
            using var input=new BinaryReader(data);
            var pair=DuelTransport.ReadCommand(input);
            Require(data.Length==DuelTransport.CommandBytes && data.Position==data.Length &&
                pair.Epoch==ArmyEpoch && pair.Sequence==long.MaxValue-1 && pair.Order.Equals(a) &&
                pair.Next?.Equals(b)==true,"Paired command lost member bits or order");
            void Reject(byte[] bytes)
            {
                using var reader=new BinaryReader(new MemoryStream(bytes,false));
                try { _=DuelTransport.ReadCommand(reader); }
                catch(Exception ex) when(ex is InvalidDataException or EndOfStreamException) { return; }
                throw new InvalidOperationException("Malformed pair accepted");
            }
            var original=data.ToArray();
            Reject(original[..^1]);
            var bad=(byte[])original.Clone();
            BitConverter.GetBytes(long.MaxValue).CopyTo(bad,sizeof(int));
            Reject(bad);
            foreach (var invalid in new[]{a,new Directive(Maneuver.Stop,1),
                new Directive(Maneuver.March,1,heading:1,flags:flags),
                new Directive(Maneuver.March,1,flags:flags|OrderFlags.Exact),
                new Directive(Maneuver.March,1,flags:flags|OrderFlags.Append),
                new Directive(Maneuver.March,1,flags:OrderFlags.Direct),
                new Directive(Maneuver.March,1,flags:flags,x2:42)})
            {
                var queue=new DuelOrders();
                Require(queue.EnqueueFormation(new[]{a,invalid},out long seq)==0 && seq==0 &&
                    queue.Count==0 && queue.Submitted==0,"Malformed formation reached the queue");
            }
            var pending=new DuelOrders();
            Require(pending.EnqueueFormation(new[]{a,b,a},out _)==0 && pending.Submitted==0,
                "Duplicate member across frames entered a formation");
            for(int i=1;i<RidgeCapacity.Wire.Orders;i++) pending.Enqueue(new Directive(Maneuver.Stop,1));
            Require(pending.EnqueueFormation(new[]{a,b},out long first)==1 && first==RidgeCapacity.Wire.Orders &&
                !pending.Fits(1),"Last slot dropped or overbooked");
            for(int i=1;i<RidgeCapacity.Wire.Orders;i++) _=pending.Dequeue();
            data.SetLength(0);
            pending.WriteNext(output,ArmyEpoch);
            data.Position=0;
            var single=DuelTransport.ReadCommand(input);
            Require(single.Next==null && single.Order.Equals(a) && single.Sequence==first &&
                pending.Count==0 && !pending.Retry(first+1) && pending.Retry(first),
                "Unsent suffix acquired an acknowledgement or retry slot");
            Console.WriteLine($"PASS {NetworkChecks.WireLabel} pair limits, flags, truncation, one-slot admission and unsent suffix");
        }

        private static void ArmyFrames()
        {
            bool Refused(Action test)
            {
                try { test(); }
                catch (InvalidDataException) { return true; }
                catch (ArgumentException) { return true; }
                catch (EndOfStreamException) { return true; }
                return false;
            }
            int limit=RidgeArmyGesture.JournalMembers;
            Require(RidgeArmyGesture.FrameLength(limit)>ushort.MaxValue-sizeof(int) &&
                Refused(()=>RidgeArmyGesture.FrameLength(limit+1)) &&
                Refused(()=>MarchGroup(1,1,new int[RidgeArmyGesture.MaximumMembers+1],0,0)) &&
                Refused(()=>MarchGroup(1,1,new[]{1,1},0,0)) &&
                Refused(()=>MarchGroup(1,1,new[]{1},0,0,flags:OrderFlags.Exact)),
                "Unrepresentable, duplicate or exact membership encoded");
            var frame=MarchGroup(1,1,Enumerable.Range(1,RidgeArmyGesture.MaximumMembers).ToArray(),0,0);
            Require(RidgeArmyGesture.TryDecode(frame,out var parsed) && parsed!=null &&
                parsed.Members.Count==RidgeArmyGesture.MaximumMembers &&
                !RidgeArmyGesture.TryDecode(frame.Append((byte)0).ToArray(),out _) &&
                !RidgeArmyGesture.TryDecode(frame.Take(frame.Length-1).ToArray(),out _),
                "Accepted truncated or oversized army frame");
            using var bytes=new MemoryStream();
            using var writer=new BinaryWriter(bytes);
            Require(Refused(()=>RidgeArmyGesture.WriteJournal(writer,1,new byte[ushort.MaxValue+1])) &&
                bytes.Length==0,"Journal length wrapped or partially written");
            RidgeArmyGesture.WriteJournal(writer,1,frame);
            bytes.SetLength(bytes.Length-1);
            bytes.Position=0;
            using var reader=new BinaryReader(bytes);
            Require(Refused(()=>RidgeArmyGesture.ReadJournal(reader)),"Truncated journal replayed");
            Console.WriteLine($"PASS checked army framing, journal width {limit} members, installed {parsed!.Members.Count}");
        }

        private static void ArmyReceipts(DuelOrders queue,RidgeArmyGesture.Receipt receipt,DuelView report)
        {
            Require(queue.Fits(receipt.Count),"Receipt window exhausted");
            var batch=new (long Sequence,RidgeOrderResult Result)[receipt.Count];
            for (int i=0;i<batch.Length;i++)
            {
                var outcome=receipt.Outcomes[i];
                long number=queue.Enqueue(new Directive(Maneuver.March,outcome.Unit));
                Require(number==receipt.FirstSequence+i && queue.Dequeue().Sequence==number,"Sequence gap");
                batch[i]=(number,outcome);
            }
            queue.Publish(batch,report);
            queue.Publish(batch,report);
            foreach (var entry in batch)
                Require(queue.TryRead(out var item) && item.Sequence==entry.Sequence && item.Result.Equals(entry.Result),
                    "Missing, reordered or mismatched army decision");
            Require(!queue.TryRead(out _),"A duplicate decision escaped the retry filter");
        }

        private static void ArmySessions(Duel game,int[] ids,int x,int y)
        {
            using var history=Scenario.Record(game,seed:68231);
            var session=new RidgeArmyGesture.Session(game,0,ArmyEpoch,retryWindow:DuelOrders.Window);
            byte[] Frame(int group,int revision,int[]? members=null,int spacing=RidgeFormation.DefaultPitch) =>
                RidgeArmyGesture.Encode(session.Epoch,session.Through+1,group,revision,
                    members ?? Array.Empty<int>(),x,y,spacing:spacing);
            // Record host boundaries separately. A compact payload alone
            // cannot tell a resume from a retry or establish a fresh epoch.
            var recovered=history.Capture().Fork(game.Tick);
            var script=new List<(int Tick,Action<RidgeArmyGesture.Session> Replay)>();
            RidgeArmyGesture.Receipt? Track(Func<RidgeArmyGesture.Session,RidgeArmyGesture.Receipt?> operation)
            {
                var reply=operation(session);
                var decisions=reply?.Outcomes.ToArray();
                long through=session.Through;
                script.Add((game.Tick,target=>
                {
                    var again=operation(target);
                    Require(target.Through==through && (decisions==null ? again==null :
                        again!=null && again.Outcomes.SequenceEqual(decisions)),"Recovery changed a decision prefix");
                }));
                return reply;
            }
            RidgeArmyGesture.Receipt? Receive(byte[] frame,int budget=RidgeCapacity.Mobile) =>
                Track(s=>s.Receive(frame,budget));
            bool Reset(int epoch,long through=0)
            {
                bool accepted=session.Resync(epoch,through);
                script.Add((game.Tick,s=>Require(s.Resync(epoch,through)==accepted,"Epoch boundary drift")));
                return accepted;
            }
            var first=Frame(1,1,ids);
            var split=Receive(first,2) ?? throw new InvalidOperationException("Missing partial receipt");
            int inputs=history.InputCount;
            Require(!split.Complete && session.Through==2 && split.Outcomes.Count==2 &&
                Receive(first)==split && Receive(Frame(2,1,ids))==null &&
                !Reset(ArmyEpoch+1) && history.InputCount==inputs,"Retry or reconnect advanced a partial gesture");
            game.Step();
            Require(Track(s=>s.Continue())==split && split.Complete && session.Through==ids.Length &&
                split.Outcomes.Select(o=>o.Unit).SequenceEqual(ids.OrderBy(id=>id)) &&
                split.Outcomes[0].Tick+1==split.Outcomes[2].Tick,"Lost frozen prefix on continuation");
            var other=Frame(2,1,ids.Skip(1).ToArray());
            var cut=Receive(other,1) ?? throw new InvalidOperationException("Interrupted receipt");
            int sent=history.InputCount;
            Require(Track(s=>s.Interrupt())==cut && cut.Complete && cut.Orders.Count==1 &&
                cut.Outcomes.Skip(1).All(o=>o.Stage==RidgeOrderStage.Refused) &&
                Receive(other)==cut && history.InputCount==sent,"Interrupted suffix applied or lost");
            var reduced=ids.Take(2).ToArray();
            Require(Receive(Frame(1,2,reduced))?.Count==2 && Receive(Frame(1,1))==null &&
                Receive(Frame(2,1))?.Count==ids.Length-1 &&
                Receive(Frame(1,2))?.Outcomes.Select(o=>o.Unit).SequenceEqual(reduced)==true,
                "Overlapping groups lost independent revisions");
            Require(Reset(ArmyEpoch+1) && session.Through==0 && Receive(first)==null &&
                Receive(Frame(1,1))==null && Receive(Frame(2,1))==null,
                "Reconnection reused an old epoch or cached group");
            var blocked=RidgeArmyGesture.Encode(session.Epoch,1,1,1,ids,RidgeLayout.MinX,RidgeMap.LowestY);
            var narrow=Receive(blocked) ?? throw new InvalidOperationException("Fresh full resync");
            Require(narrow.Plan.Unassigned.Count==ids.Length && narrow.Orders.Count==0 &&
                narrow.Outcomes.Where(o=>o.Reason==RidgeReason.Position).Select(o=>o.Unit)
                    .SequenceEqual(narrow.Plan.Unassigned),"Unassigned IDs did not receive position failures");
            ArmyReceipts(new DuelOrders(),narrow,game.View(0));
            var stale=Frame(1,1);
            Require(Receive(stale)!=null,"New epoch lost member cache");
            var obsolete=Enumerable.Range(1_000_000,RidgeArmyGesture.MaximumMembers).ToArray();
            Require(Receive(Frame(3,1,obsolete))!=null,"Missing unavailable group");
            while (session.Through<=DuelOrders.Window+ids.Length)
                Require(Receive(Frame(3,1))!=null,"Lost retry window progress");
            Require(Receive(stale)==null && Reset(ArmyEpoch+2,long.MaxValue-1) &&
                Receive(Frame(1,1,reduced))==null,"Expired replay or sequence overflow");
            using var check=Scenario.Record(recovered,seed:68231);
            var replay=new RidgeArmyGesture.Session(recovered,0,ArmyEpoch,retryWindow:DuelOrders.Window);
            foreach (var entry in script)
            {
                Advance(recovered,entry.Tick-recovered.Tick);
                entry.Replay(replay);
            }
            Require(recovered.SaveState().SequenceEqual(game.SaveState()) &&
                history.Capture().Encode().SequenceEqual(check.Capture().Encode()),"Recovery changed RCM or game state");
            CapacityReplay(history,game);
            Console.WriteLine("PASS independent groups, partial continuation, interrupted suffix, reductions, resync and retry expiry");
        }

        private static int[] ArmyLine(Duel game,int count)
        {
            using var edit=new Scenario.Edit(game);
            game.StageScaleDuel();
            var map=game.View(0).Layout;
            int gap=Math.Max(1950,map.Scale.Gap(Hull.Worker,Hull.Worker));
            for (int y=map.Bottom-18000;y>map.Top+10000;y-=8000)
            for (int x=RidgeLayout.OriginX-map.Margin+13000;x<RidgeLayout.OriginX-55000;x+=8000)
            {
                if (!Enumerable.Range(0,(count+7)/8).All(i=>RidgeConvoy.Clear(map,Hull.Worker,
                    x-7000,y+i*gap,x+7*gap+7000,y+i*gap))) continue;
                return Enumerable.Range(0,count).Select(i=>game.StageScaleActor(0,Hull.Worker,
                    (x+i%8*gap,y+i/8*gap))).ToArray();
            }
            throw new InvalidOperationException("No legal staged formation");
        }

        private static void ArmyOrders(int count)
        {
            bool staged=count>0;
            var opening=CapacityGame(solo:false);
            using var setup=Scenario.Record(opening,seed:68231);
            CapacityStart(opening);
            var ids=staged ? ArmyLine(opening,count) :
                opening.View(0).Units.Where(c=>c.Seat==0 && c.Kind==Hull.Worker).Select(c=>c.Id).ToArray();
            Require(ids.Length>=3,"Expected selectable crews");
            var start=setup.Capture();
            var game=start.Fork(opening.Tick);
            var ordinary=start.Fork(opening.Tick);
            // The same candidate ID is missing on one branch, alive under
            // enemy fog on the other. Neither case may reveal its owner.
            var rivalMap=opening.View(1).Layout;
            var point=Enumerable.Range(0,50).Select(i=>(X:RidgeLayout.OriginX+53000+i*2000,Y:6000))
                .First(p=>RidgeConvoy.Fits(rivalMap,Hull.Worker,p.X,p.Y));
            int hidden=opening.StageScaleActor(1,Hull.Worker,point);
            Require(opening.View(1).Units.Any(c=>c.Id==hidden) &&
                !game.View(1).Units.Any(c=>c.Id==hidden) &&
                SeatPacket(opening.View(0)).SequenceEqual(SeatPacket(game.View(0))),"Blind counterpart differs");
            using var history=Scenario.Record(game,seed:68231);
            using var direct=Scenario.Record(ordinary,seed:68231);
            var session=new RidgeArmyGesture.Session(game,0,ArmyEpoch,retryWindow:DuelOrders.Window);
            var blind=new RidgeArmyGesture.Session(opening,0,ArmyEpoch);
            var loopback=new DuelOrders();
            var before=game.View(0);
            int unavailable=Own(game,0,Hull.Base).Id;
            var origin=before.Units.Where(c=>ids.Contains(c.Id)).ToArray();
            int mx=(int)origin.Average(c=>c.X),my=(int)origin.Average(c=>c.Y);
            var aims=Enumerable.Range(0,31*31).Select(i=>(X:mx+(i%31-15)*2000,Y:my+(i/31-15)*2000))
                .OrderBy(p=>(long)(p.X-mx)*(p.X-mx)+(long)(p.Y-my)*(p.Y-my))
                .Where(p=>Math.Abs(p.X-mx)+Math.Abs(p.Y-my)>=6000 &&
                    !before.Layout.Blocked(p.X,p.Y) && RidgeConvoy.Fits(before.Layout,Hull.Worker,p.X,p.Y))
                .Take(3).ToArray();
            Require(aims.Length==3,"Need three land targets");
            var a=aims[0]; var b=aims[1]; var c=aims[2];
            int[] reduced=ids.Skip(1).Append(hidden).Append(unavailable).ToArray();
            var packets=new[]{
                MarchGroup(1,1,ids,a.X,a.Y),
                MarchGroup(1+ids.Length,1,Array.Empty<int>(),b.X,b.Y,2700,3000,2,OrderFlags.Direct|OrderFlags.Append),
                MarchGroup(1+2*ids.Length,2,reduced,c.X,c.Y)
            };
            Require(packets[0].SequenceEqual(MarchGroup(1,1,ids.Reverse().ToArray(),a.X,a.Y)),
                "Membership enumeration changed bytes");
            using var journal=new MemoryStream();
            using var save=new BinaryWriter(journal);
            long wire=0,work=0,pairs=0;
            int repairs=0,growth=0,tick=game.Tick,movement=-1;
            for (int n=0;n<packets.Length;n++)
            {
                byte[] frame=packets[n];
                int startBytes=history.CapturedBytes;
                var receipt=session.Receive(frame) ?? throw new InvalidOperationException("Gesture refused");
                var other=blind.Receive(frame);
                Require(other!=null && other.Orders.SequenceEqual(receipt.Orders) &&
                    other.Outcomes.SequenceEqual(receipt.Outcomes),"Hidden actor changed assignment or result");
                Require(receipt.Outcomes.All(o=>o.Tick==game.Tick) && receipt.Outcomes.Any(o=>o.Stage!=RidgeOrderStage.Refused),
                    $"No same-tick acceptance at command {n+1}, orders {receipt.Orders.Count}, reasons " +
                    string.Join(',',receipt.Outcomes.Select(o=>o.Reason).Distinct()));
                if (n==1) Require(receipt.Orders.All(d=>d.Heading==2700 && (d.Flags&OrderFlags.Append)!=0) &&
                    receipt.Outcomes.Any(o=>o.Stage==RidgeOrderStage.Queued),"Reversal dropped facing or queued intent");
                if (n==2) Require(receipt.Orders.All(d=>d.Unit!=ids[0] && d.Unit!=hidden && d.Unit!=unavailable) &&
                    receipt.Outcomes.Count(o=>o.Reason==RidgeReason.Unavailable && (o.Unit==hidden || o.Unit==unavailable))==2,
                    "Removed or unavailable member received an order");
                Require(receipt.Complete && receipt.Count==(n==2 ? reduced.Length : ids.Length) &&
                    receipt.Outcomes.Select(o=>o.Unit).SequenceEqual((n==2 ? reduced : ids).OrderBy(id=>id)),
                    "Receipt sequence no longer follows the complete membership");
                ArmyReceipts(loopback,receipt,game.View(0));
                var state=game.SaveState();
                int inputs=history.InputCount;
                Require(session.Receive(frame)==receipt && session.Receive(frame.SkipLast(1).ToArray())==null &&
                    (n==0 ? session.Receive(packets[2])==null : session.Receive(packets[0])?.FirstSequence==1),
                    "Duplicate, old, future or short sequence");
                if (n==0)
                {
                    if (count==RidgeFormation.RegionalMinimum)
                    {
                        var slots=receipt.Orders.Select(d=>new Directive(Maneuver.March,d.Unit,d.X,d.Y,flags:d.Flags))
                            .Reverse().ToArray();
                        Require(slots.Length==count,"Live formation requires a full control");
                        NetworkChecks.FormationConnection(start.Fork(tick),start.Fork(tick),slots,hidden);
                        foreach (bool malformed in new[]{true,false})
                            NetworkChecks.FormationBudget(start.Fork(tick),slots[0],slots[1],malformed);
                    }
                    var stale=MarchGroup(1+ids.Length,1,reduced,b.X,b.Y);
                    var duplicate=MarchGroup(1+ids.Length,2,new[]{ids[0],ids[1]},b.X,b.Y);
                    Buffer.BlockCopy(duplicate,duplicate.Length-8,duplicate,duplicate.Length-4,4);
                    var wrongEpoch=(byte[])packets[1].Clone(); wrongEpoch[0]++;
                    Require(session.Receive(stale)==null && session.Receive(duplicate)==null &&
                        session.Receive(wrongEpoch)==null &&
                        session.Receive(MarchGroup(1,1,ids,b.X,b.Y))==null,
                        "Changed membership, retry bytes or stale connection accepted");
                }
                Require(inputs==history.InputCount && state.SequenceEqual(game.SaveState()),"Retry mutated history or match");
                growth+=history.CapturedBytes-startBytes;
                work+=receipt.Plan.Probes; pairs+=receipt.Plan.Comparisons; repairs+=receipt.Plan.Displaced.Count;
                // A coalesced socket write contains the same epoch, sequence
                // and extended directive for every actor, with no delimiter.
                using var burst=new MemoryStream();
                using var writer=new BinaryWriter(burst);
                foreach (var order in receipt.Orders)
                {
                    DuelTransport.WriteCommand(writer,ArmyEpoch,
                        direct.InputCount+burst.Position/DuelTransport.CommandBytes+1,order);
                }
                Require(burst.Length==receipt.Orders.Count*DuelTransport.CommandBytes,"Batch changed payload size");
                burst.Position=0;
                using var decoder=new BinaryReader(burst);
                foreach (var order in receipt.Orders)
                {
                    var received=DuelTransport.ReadCommand(decoder);
                    Require(received.Epoch==ArmyEpoch && received.Sequence==direct.InputCount+1 &&
                        received.Order.Equals(order),"Ordinary frame lost order or sequence");
                    ordinary.Apply(0,received.Order);
                }
                wire+=burst.Length;
                Require(state.SequenceEqual(ordinary.SaveState()),"Direct operations diverged");
                RidgeArmyGesture.WriteJournal(save,game.Tick,frame);
                game.Step(); ordinary.Step(); opening.Step();
                if (movement<0 && game.View(0).Units.Any(m=>origin.Any(p=>p.Id==m.Id && (p.X!=m.X || p.Y!=m.Y))))
                    movement=game.Tick-tick;
            }
            Require(movement>0 && (!staged || repairs>0) && game.SaveState().SequenceEqual(ordinary.SaveState()),
                $"No progress, displacement or direct parity for {ids.Length} members, movement {movement}, repairs {repairs}");
            var recovered=start.Fork(tick);
            using var recovery=Scenario.Record(recovered,seed:68231);
            var retry=new RidgeArmyGesture.Session(recovered,0,ArmyEpoch);
            journal.Position=0;
            using var reader=new BinaryReader(journal);
            while (journal.Position<journal.Length)
            {
                var (at,command)=RidgeArmyGesture.ReadJournal(reader);
                Advance(recovered,at-recovered.Tick);
                Require(recovered.Tick==at && retry.Receive(command)!=null,"Compact replay lost a gesture");
            }
            Advance(recovered,game.Tick-recovered.Tick);
            var encoded=history.Capture().Encode();
            var replay=RecordedMatch.Read(encoded);
            replay.Verify();
            Require(encoded.SequenceEqual(direct.Capture().Encode()) && encoded.SequenceEqual(recovery.Capture().Encode()) &&
                game.SaveState().SequenceEqual(recovered.SaveState()) && game.SaveState().SequenceEqual(replay.Fork(game.Tick).SaveState()),
                "Compact replay changed operations, RCM bytes or restored state");
            // Once expanded, a member still accepts its own replacement.
            var split=replay.Fork(game.Tick);
            using var individual=Scenario.Record(split,seed:68231);
            var peer=Actor(split,0,ids[1]);
            Require(split.Apply(0,new Directive(Maneuver.Stop,ids[0])) &&
                Actor(split,0,ids[0]).Orders.Length==0,"Individual stop refused after formation");
            var unchanged=Actor(split,0,ids[1]);
            Require(peer.State==unchanged.State && peer.TargetX==unchanged.TargetX && peer.TargetY==unchanged.TargetY &&
                peer.Orders.SequenceEqual(unchanged.Orders),"Individual stop disturbed another member");
            Require(history.InputCount*(RecordedMatch.InputBytes+DirectiveCodec.Size)==growth &&
                history.InputCount*DuelTransport.CommandBytes==wire,"Input or wire accounting drift");
            if (!staged) ArmySessions(start.Fork(tick),ids,a.X,a.Y);
            Console.WriteLine($"PASS army commands staged={staged} members={ids.Length} inputs={history.InputCount} "+
                $"individualBytes={wire} coalescedBytes={wire} gestureBytes={string.Join(',',packets.Select(p=>p.Length))} "+
                $"inputGrowth={growth} archiveBytes={encoded.Length} journalBytes={journal.Length} probes={work} pairs={pairs} displaced={repairs} "+
                $"acceptTicks=0 firstMotionTicks={movement} restored={replay.FinalFingerprint}");
        }
    }
}
