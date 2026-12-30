#nullable enable
using System;
using System.Collections.Generic;
using System.IO;

namespace Crossing
{
    // A land gesture consumes one contiguous decision sequence per member.
    // The connection owns the seat. No seat or authoritative state is encoded.
    public sealed class RidgeArmyGesture
    {
        // A negative format tag cannot be confused with a prior epoch or tick.
        // The session journal prices membership in IDs, framing in bytes.
        private const int Format=-2;
        private const int Header=6*sizeof(int)+sizeof(long)+3*sizeof(byte)+2*sizeof(ushort);
        public static int MaximumMembers => Math.Min(RidgeCapacity.Walkers,
            Math.Min(RidgeCapacity.Command.Orders,RidgeCapacity.Wire.Orders));

        public readonly long FirstSequence;
        public readonly int Epoch,Group,Revision,X,Y,Heading,Spacing,Turns;
        public readonly OrderFlags Flags;
        private readonly int[] ids;
        public IReadOnlyList<int> Members { get; }

        private RidgeArmyGesture(BinaryReader reader)
        {
            if (reader.ReadInt32()!=Format) throw new InvalidDataException("Unknown army gesture format.");
            Epoch=reader.ReadInt32();
            FirstSequence=reader.ReadInt64();
            Group=reader.ReadByte();
            Revision=reader.ReadInt32();
            X=reader.ReadInt32();
            Y=reader.ReadInt32();
            Heading=reader.ReadUInt16();
            Spacing=reader.ReadUInt16();
            Turns=reader.ReadByte();
            Flags=(OrderFlags)reader.ReadByte();
            int count=reader.ReadInt32();
            if ((uint)count>MaximumMembers || reader.BaseStream.Length!=FrameLength(count) ||
                Epoch<=0 || FirstSequence<=0 || Group>9 || Revision<=0 || Spacing==0 || Turns>3 ||
                (Flags&OrderFlags.Exact)!=0 ||
                !DirectiveCodec.RidgeFrame(new Directive(Maneuver.March,1,X,Y,Heading,Flags),false))
                throw new InvalidDataException("Invalid army gesture.");
            ids=new int[count];
            for (int i=0;i<count;i++)
            {
                ids[i]=reader.ReadInt32();
                if (ids[i]<=(i==0 ? 0 : ids[i-1])) throw new InvalidDataException("Unordered army membership.");
            }
            Members=Array.AsReadOnly(ids);
        }

        internal static int FrameLength(int count)
        {
            if ((uint)count>MaximumMembers) throw new InvalidDataException("Army frame exceeds the roster.");
            return checked(Header+count*sizeof(int));
        }

        public static byte[] Encode(int epoch,long firstSequence,int group,int revision,
            IReadOnlyList<int> ids,int x,int y,int heading=0,int spacing=RidgeFormation.DefaultPitch,
            int turns=0,OrderFlags flags=OrderFlags.None)
        {
            if (ids.Count>MaximumMembers || (uint)group>9 || (uint)heading>ushort.MaxValue ||
                (uint)spacing>ushort.MaxValue || (uint)turns>3)
                throw new ArgumentOutOfRangeException("Unrepresentable army gesture.");
            var members=new int[ids.Count];
            for (int i=0;i<members.Length;i++) members[i]=ids[i];
            Array.Sort(members);
            using var buffer=new MemoryStream(FrameLength(members.Length));
            using var writer=new BinaryWriter(buffer);
            writer.Write(Format);
            writer.Write(epoch);
            writer.Write(firstSequence);
            writer.Write((byte)group);
            writer.Write(revision);
            writer.Write(x);
            writer.Write(y);
            writer.Write((ushort)heading);
            writer.Write((ushort)spacing);
            writer.Write((byte)turns);
            writer.Write((byte)flags);
            writer.Write(members.Length);
            foreach (int id in members) writer.Write(id);
            var frame=buffer.ToArray();
            if (!TryDecode(frame,out _)) throw new ArgumentException("Invalid army gesture.");
            return frame;
        }

        public static bool TryDecode(byte[]? frame,out RidgeArmyGesture? command)
        {
            command=null;
            if (frame==null || frame.Length<Header || frame.Length>FrameLength(MaximumMembers)) return false;
            using var reader=new BinaryReader(new MemoryStream(frame,false));
            try { command=new RidgeArmyGesture(reader); return true; }
            catch (InvalidDataException) { return false; }
        }

        // Compact trial journal only. Ordinary RCM still records the actual
        // per-actor submissions, including individual authority refusals.
        public static void WriteJournal(BinaryWriter writer,int tick,byte[] frame)
        {
            if (tick<0 || !TryDecode(frame,out _)) throw new InvalidDataException("Invalid army journal entry.");
            writer.Write(Format);
            writer.Write(tick);
            writer.Write(frame.Length);
            writer.Write(frame);
        }

        public static (int Tick,byte[] Frame) ReadJournal(BinaryReader reader)
        {
            if (reader.ReadInt32()!=Format) throw new InvalidDataException("Unknown army journal format.");
            int tick=reader.ReadInt32(),length=reader.ReadInt32();
            if (tick<0 || length<Header || length>FrameLength(MaximumMembers) || (length-Header)%sizeof(int)!=0)
                throw new InvalidDataException("Invalid army journal length or tick.");
            byte[] frame=reader.ReadBytes(length);
            if (frame.Length!=length || !TryDecode(frame,out _)) throw new InvalidDataException();
            return (tick,frame);
        }

        public sealed class Receipt
        {
            public long FirstSequence { get; }
            public int Count { get; }
            public bool Complete => Outcomes.Count==Count;
            public IReadOnlyList<Directive> Orders { get; }
            public IReadOnlyList<RidgeOrderResult> Outcomes { get; }
            public RidgeFormation.Result Plan { get; }
            private readonly List<Directive> orders=new();
            private readonly List<RidgeOrderResult> outcomes=new();
            private readonly (int Id,Directive Order,RidgeReason Failure)[] steps;

            // Resolve once from the issuing seat. Later changes to the roster
            // must not reassign a remaining slot to a different member.
            internal Receipt(RidgeArmyGesture command,RidgeFormation.Result plan,int[] group)
            {
                FirstSequence=command.FirstSequence;
                Count=group.Length;
                Orders=orders.AsReadOnly();
                Outcomes=outcomes.AsReadOnly();
                steps=new (int,Directive,RidgeReason)[Count];
                Plan=plan;
                var missing=new HashSet<int>(Plan.Unassigned);
                int next=0;
                for (int i=0;i<group.Length;i++)
                {
                    int id=group[i];
                    if (next<Plan.Assigned.Count && Plan.Assigned[next].Id==id)
                    {
                        var slot=Plan.Assigned[next++];
                        steps[i]=(id,Plan.Route.Guide(new Directive(Maneuver.March,id,slot.X,slot.Y,command.Heading,command.Flags)),RidgeReason.None);
                    }
                    else steps[i]=(id,default,missing.Contains(id) ? RidgeReason.Position : RidgeReason.Unavailable);
                }
            }

            internal void Advance(Duel game,int seat,int budget,bool interrupt)
            {
                while (!Complete && budget-- > 0)
                {
                    var step=steps[outcomes.Count];
                    var reason=step.Failure;
                    if (interrupt && reason==RidgeReason.None) reason=RidgeReason.Unavailable;
                    if (reason!=RidgeReason.None)
                        outcomes.Add(new RidgeOrderResult(game.Tick,seat,step.Id,RidgeOrderStage.Refused,reason));
                    else
                    {
                        game.Apply(seat,step.Order,out var decision);
                        orders.Add(step.Order);
                        outcomes.Add(decision);
                    }
                }
            }
        }

        // Single owner, like the host's command loop. Group zero is the
        // current selection, with independent revisions for numbered groups.
        // A retry reads the decided prefix. Only Continue advances that prefix.
        public sealed class Session
        {
            private readonly Duel game;
            private readonly int seat,retryWindow;
            private readonly Dictionary<int,(int Revision,int[] Ids)> groups=new();
            private readonly Queue<(byte[] Frame,Receipt Result)> history=new();
            private Receipt? active;
            public int Epoch { get; private set; }
            public long Through { get; private set; }

            public Session(Duel game,int seat,int epoch,long through=0,int retryWindow=RidgeCapacity.Wire.Orders)
            {
                if (!game.IsParticipantSeat(seat) || epoch<=0 || through<0 || retryWindow<MaximumMembers)
                    throw new ArgumentOutOfRangeException();
                this.game=game; this.seat=seat; this.retryWindow=retryWindow;
                Epoch=epoch; Through=through;
            }

            public bool Resync(int epoch,long through=0)
            {
                if (active!=null || epoch<=0 || epoch==Epoch || through<0) return false;
                groups.Clear();
                history.Clear();
                Epoch=epoch;
                Through=through;
                return true;
            }

            public Receipt? Receive(byte[] frame,int budget=RidgeCapacity.Walkers)
            {
                if (budget<=0 || !TryDecode(frame,out var command) || command==null || command.Epoch!=Epoch) return null;
                if (command.FirstSequence<=Through)
                {
                    foreach (var old in history)
                        if (old.Result.FirstSequence==command.FirstSequence && frame.AsSpan().SequenceEqual(old.Frame))
                            return old.Result;
                    return null;
                }
                if (active!=null || command.FirstSequence!=Through+1) return null;
                groups.TryGetValue(command.Group,out var prior);
                bool full=command.ids.Length>0;
                if (full ? command.Revision!=prior.Revision+1 : command.Revision!=prior.Revision) return null;
                var members=full ? command.ids : prior.Ids;
                if (members==null || Through>long.MaxValue-members.Length) return null;
                if (game.Tick<=0 || game.Winner>=0 || game.Map!=Arena.Ridge) return null;
                var plan=game.ArmyPlan(seat,command,members);
                active=new Receipt(command,plan,members);
                if (full) groups[command.Group]=(command.Revision,members);
                history.Enqueue(((byte[])frame.Clone(),active));
                return Continue(budget);
            }

            public Receipt? Continue(int budget=RidgeCapacity.Walkers) => Drain(budget,false);
            public Receipt? Interrupt() => Drain(RidgeCapacity.Walkers,true);

            private Receipt? Drain(int budget,bool interrupt)
            {
                if (active==null || budget<=0) return null;
                var result=active;
                result.Advance(game,seat,budget,interrupt);
                Through=result.FirstSequence+(result.Outcomes.Count-1);
                if (result.Complete) active=null;
                while (history.Count>0 && history.Peek().Result.FirstSequence<=Through-retryWindow)
                    history.Dequeue();
                return result;
            }
        }
    }
}
