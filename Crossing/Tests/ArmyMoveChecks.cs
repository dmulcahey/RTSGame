#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Private experiment. One authenticated connection, one formation and
        // one outstanding retry. No live peer or recorded match reads this data.
        private sealed class ArmyTrial
        {
            internal const int Epoch=5;
            private static readonly int Header=Gesture(0,0,Array.Empty<int>(),0,0).Length;
            private int[] members=Array.Empty<int>();
            private int revision;
            private long sequence;
            private byte[]? previous;
            private Receipt? last;

            internal sealed class Receipt
            {
                internal readonly List<Directive> Orders=new();
                internal readonly List<RidgeOrderResult> Outcomes=new();
                internal RidgeFormation.Result Plan=new();
            }

            // A new revision sends the sorted membership. A zero count reuses
            // the connection's current revision. Facing is independent of the
            // footprint policy, here a rotation in quarter turns.
            internal static byte[] Gesture(long number,int revision,int[] ids,int x,int y,
                int bearing=900,int spacing=1800,byte turns=0,OrderFlags flags=OrderFlags.Direct)
            {
                using var bytes=new MemoryStream();
                using var writer=new BinaryWriter(bytes);
                writer.Write(Epoch);
                writer.Write(number);
                writer.Write(revision);
                writer.Write(x);
                writer.Write(y);
                writer.Write(checked((ushort)bearing));
                writer.Write(checked((ushort)spacing));
                writer.Write(turns);
                writer.Write((byte)flags);
                writer.Write(checked((ushort)ids.Length));
                foreach (int id in ids.OrderBy(id=>id)) writer.Write(id);
                return bytes.ToArray();
            }

            internal Receipt? Receive(Duel game,byte[] frame)
            {
                if (previous!=null && previous.SequenceEqual(frame)) return last;
                using var reader=new BinaryReader(new MemoryStream(frame,false));
                if (frame.Length<Header ||
                    reader.ReadInt32()!=Epoch || reader.ReadInt64()!=sequence+1) return null;
                int next=reader.ReadInt32(),x=reader.ReadInt32(),y=reader.ReadInt32();
                int bearing=reader.ReadUInt16(),spacing=reader.ReadUInt16(),turns=reader.ReadByte();
                var flags=(OrderFlags)reader.ReadByte();
                int count=reader.ReadUInt16();
                if (count>RidgeCapacity.Mobile || reader.BaseStream.Position+count*sizeof(int)!=frame.Length ||
                    turns>3 || spacing==0 || (flags & OrderFlags.Exact)!=0 ||
                    !DirectiveCodec.RidgeFrame(new Directive(Maneuver.March,1,x,y,bearing,flags),false,true)) return null;
                var group=members;
                if (count==0)
                {
                    if (next!=revision || members.Length==0) return null;
                }
                else
                {
                    if (next!=revision+1) return null;
                    group=new int[count];
                    for (int i=0;i<count;i++)
                    {
                        group[i]=reader.ReadInt32();
                        if (group[i] <= (i==0 ? 0 : group[i-1])) return null;
                    }
                }

                // The connection supplies seat zero. Only the filtered public
                // report enters assignment, never opponent state or topology.
                var report=game.View(0);
                if (report.Tick<=0 || report.Winner>=0 || report.Layout.Blocked(x,y)) return null;
                var wanted=new HashSet<int>(group);
                var eligible=report.Units.Where(c=>wanted.Contains(c.Id) && c.Seat==report.Seat &&
                    c.Health>0 && c.BuildTicks==0 && RidgeStats.Mobile(c.Kind) && !RidgeStats.Marine(c.Kind) &&
                    RidgeActions.MarchNeed(report,c).Length==0).ToArray();
                var result=new Receipt();
                if (eligible.Length!=0)
                    result.Plan=RidgeFormation.Prepare(report,eligible,x,y,spacing,turns);
                var assigned=result.Plan.Assigned.ToDictionary(slot=>slot.Id);
                var missing=new HashSet<int>(result.Plan.Unassigned);
                foreach (int id in group)
                {
                    if (!assigned.TryGetValue(id,out var slot))
                    {
                        result.Outcomes.Add(new RidgeOrderResult(report.Tick,report.Seat,id,RidgeOrderStage.Refused,
                            missing.Contains(id) ? RidgeReason.Position : RidgeReason.Unavailable));
                        continue;
                    }
                    var directive=new Directive(Maneuver.March,id,slot.X,slot.Y,bearing,flags);
                    result.Orders.Add(directive);
                    game.Apply(report.Seat,directive,out var settled);
                    result.Outcomes.Add(settled);
                }
                members=group;
                revision=next;
                sequence++;
                previous=(byte[])frame.Clone();
                return last=result;
            }
        }

        internal static void ArmyMoveChecks()
        {
            ArmyOrders(false);
            ArmyOrders(true);
        }

        private static int[] ArmyLine(Duel game)
        {
            using var edit=new Scenario.Edit(game);
            game.StageScaleDuel();
            var map=game.View(0).Layout;
            int gap=Math.Max(1950,map.Scale.Gap(Hull.Worker,Hull.Worker));
            for (int y=map.Bottom-18000;y>map.Top+10000;y-=8000)
            for (int x=RidgeLayout.OriginX-map.Margin+13000;x<RidgeLayout.OriginX-55000;x+=8000)
            {
                if (!Enumerable.Range(0,6).All(i=>RidgeConvoy.Clear(map,Hull.Worker,
                    x-7000,y+i*gap,x+7*gap+7000,y+i*gap))) continue;
                return Enumerable.Range(0,48).Select(i=>game.StageScaleActor(0,Hull.Worker,
                    (x+i%8*gap,y+i/8*gap))).ToArray();
            }
            throw new InvalidOperationException("No legal staged formation");
        }

        private static void ArmyOrders(bool staged)
        {
            var opening=CapacityGame(solo:false);
            using var setup=Scenario.Record(opening,seed:68231);
            CapacityStart(opening);
            var ids=staged ? ArmyLine(opening) :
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
            var session=new ArmyTrial();
            var blind=new ArmyTrial();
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
                ArmyTrial.Gesture(1,1,ids,a.X,a.Y),
                ArmyTrial.Gesture(2,1,Array.Empty<int>(),b.X,b.Y,2700,3000,2,OrderFlags.Direct|OrderFlags.Append),
                ArmyTrial.Gesture(3,2,reduced,c.X,c.Y)
            };
            Require(packets[0].SequenceEqual(ArmyTrial.Gesture(1,1,ids.Reverse().ToArray(),a.X,a.Y)),
                "Membership enumeration changed bytes");
            using var journal=new MemoryStream();
            using var save=new BinaryWriter(journal);
            long wire=0,work=0,pairs=0;
            int repairs=0,growth=0,tick=game.Tick,movement=-1;
            for (int n=0;n<packets.Length;n++)
            {
                byte[] frame=packets[n];
                int startBytes=history.CapturedBytes;
                var receipt=session.Receive(game,frame) ?? throw new InvalidOperationException("Gesture refused");
                var other=blind.Receive(opening,frame);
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
                var state=game.SaveState();
                int inputs=history.InputCount;
                Require(session.Receive(game,frame)==receipt && session.Receive(game,frame.SkipLast(1).ToArray())==null &&
                    session.Receive(game,packets[(n+2)%3])==null,"Duplicate, old, future or short sequence");
                if (n==0)
                {
                    var stale=ArmyTrial.Gesture(2,1,reduced,b.X,b.Y);
                    var duplicate=ArmyTrial.Gesture(2,2,new[]{ids[0],ids[0]},b.X,b.Y);
                    var wrongEpoch=(byte[])packets[1].Clone(); wrongEpoch[0]++;
                    Require(session.Receive(game,stale)==null && session.Receive(game,duplicate)==null &&
                        session.Receive(game,wrongEpoch)==null &&
                        session.Receive(game,ArmyTrial.Gesture(1,1,ids,b.X,b.Y))==null,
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
                    DuelTransport.WriteCommand(writer,ArmyTrial.Epoch,
                        direct.InputCount+burst.Position/DuelTransport.CommandBytes+1,order);
                }
                Require(burst.Length==receipt.Orders.Count*DuelTransport.CommandBytes,"Batch changed payload size");
                burst.Position=0;
                using var decoder=new BinaryReader(burst);
                foreach (var order in receipt.Orders)
                {
                    var received=DuelTransport.ReadCommand(decoder);
                    Require(received.Epoch==ArmyTrial.Epoch && received.Sequence==direct.InputCount+1 &&
                        received.Order.Equals(order),"Ordinary frame lost order or sequence");
                    ordinary.Apply(0,received.Order);
                }
                wire+=burst.Length;
                Require(state.SequenceEqual(ordinary.SaveState()),"Direct operations diverged");
                save.Write(game.Tick);
                save.Write((ushort)frame.Length);
                save.Write(frame);
                game.Step(); ordinary.Step(); opening.Step();
                if (movement<0 && game.View(0).Units.Any(m=>origin.Any(p=>p.Id==m.Id && (p.X!=m.X || p.Y!=m.Y))))
                    movement=game.Tick-tick;
            }
            Require(movement>0 && (!staged || repairs>0) && game.SaveState().SequenceEqual(ordinary.SaveState()),
                $"No progress, displacement or direct parity for {ids.Length} members, movement {movement}, repairs {repairs}");
            var recovered=start.Fork(tick);
            using var recovery=Scenario.Record(recovered,seed:68231);
            var retry=new ArmyTrial();
            journal.Position=0;
            using var reader=new BinaryReader(journal);
            while (journal.Position<journal.Length)
            {
                int at=reader.ReadInt32();
                Advance(recovered,at-recovered.Tick);
                var command=reader.ReadBytes(reader.ReadUInt16());
                Require(recovered.Tick==at && retry.Receive(recovered,command)!=null,"Compact replay lost a gesture");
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
            Console.WriteLine($"PASS army commands staged={staged} members={ids.Length} inputs={history.InputCount} "+
                $"individualBytes={wire} coalescedBytes={wire} gestureBytes={string.Join(',',packets.Select(p=>p.Length))} "+
                $"inputGrowth={growth} archiveBytes={encoded.Length} journalBytes={journal.Length} probes={work} pairs={pairs} displaced={repairs} "+
                $"acceptTicks=0 firstMotionTicks={movement} restored={replay.FinalFingerprint}");
        }
    }
}
