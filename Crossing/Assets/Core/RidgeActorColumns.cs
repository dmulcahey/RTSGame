#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Crossing
{
    // The host supplies storage only. The same simulation owns every write
    // and hands out read-only, phase-scoped spans to its consumers.
    public interface IActorColumn<T> : IDisposable where T : unmanaged
    {
        Span<T> Span { get; }
    }

    // A single writer appends within its reserved bound. Readers only
    // borrow the initialized prefix, after the writer has finished.
    public interface IActorList<T> : IDisposable where T:unmanaged
    {
        int Capacity { get; }
        int Count { get; }
        void Clear();
        void Add(T value);
        ReadOnlySpan<T> Rows { get; }
    }

    public interface IActorAllocator
    {
        IActorList<T> AllocateList<T>(int capacity) where T:unmanaged;
        IActorColumn<T> Allocate<T>(int length,bool bits=false) where T : unmanaged;
    }

    public sealed partial class RidgeWatch
    {
        public Duel.ActorLease OwnActorColumns(IActorAllocator allocator)
        {
            if(advancing!=null) throw new InvalidOperationException("A Watch producer owns the columns.");
            var lease=new Duel.ActorLease(game,allocator,this);
            if(playback!=null) playback.Columns=lease;
            return lease;
        }

#if UNITY_EDITOR
        // The Editor supplies the actual native allocator. Keep keys private
        // to Core while the production cursor replaces the leased world.
        public void VerifyEditorActorKeysAfterRewind(int tick) =>
            Duel.VerifyEditorActorKeys(game,() => { Seek(tick); return game; });
#endif

        internal void DetachColumns()
        {
            if(playback!=null) playback.Columns=null;
        }
    }

    public sealed partial class Duel
    {
        // One lease covers one live match or a sequence of cursor worlds.
        // Only the owner may retire it, after joined work and frozen reports.
        public sealed class ActorLease : IDisposable
        {
            private readonly IActorAllocator allocator;
            private readonly RidgeWatch? watch;
            private ActorColumns? current;
            private ulong positions,vitals;
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR || CROSSING_CHECKS
            public ColumnUse AttachedColumns { get; private set; }
            public ColumnUse WrittenLists { get; private set; }
            public long PhaseCopyBytes { get; private set; }
#endif
            public int Worlds { get; private set; }
            public int Rows { get; private set; }
            public ulong PositionWrites { get; private set; }
            public ulong VitalWrites { get; private set; }

            internal ActorLease(Duel game,IActorAllocator allocator,RidgeWatch? watch)
            {
                this.allocator=allocator ?? throw new ArgumentNullException(nameof(allocator));
                this.watch=watch;
                Replace(game);
            }

            internal void Replace(Duel game)
            {
                if(game.Phase!=RidgePhase.Idle) throw new InvalidOperationException("Simulation owns the columns.");
                var next=game.units.Hot;
                next.Bind(allocator);
                Release();
                current=next;
                positions=next.PositionVersion;
                vitals=next.VitalVersion;
                Worlds++;
            }

            private void Release()
            {
                var old=current;
                if(old==null) return;
                current=null;
                Rows=old.Count;
                PositionWrites+=old.PositionVersion-positions;
                VitalWrites+=old.VitalVersion-vitals;
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR || CROSSING_CHECKS
                AttachedColumns|=old.AttachedColumns;
                WrittenLists|=old.WrittenLists;
                PhaseCopyBytes+=old.PhaseCopyBytes;
#endif
                old.Close();
            }

            public void Dispose()
            {
                if(current==null) return;
                try { watch?.DrainLive(); }
                finally
                {
                    watch?.DetachColumns();
                    Release();
                }
            }
        }

        public ActorLease OwnActorColumns(IActorAllocator allocator) => new ActorLease(this,allocator,null);

#if UNITY_EDITOR
        internal static void VerifyEditorActorKeys(Duel previous,Func<Duel> rewind)
        {
            var old=previous.units.Hot;
            var actor=previous.units[previous.units.Count-1];
            var key=actor.Key;
            int id=actor.Id;
            if(old.Resolve(key)!=actor || previous.Find(id)!=actor ||
                old.Resolve(new ActorKey(old,key.Slot,0))!=null)
                throw new InvalidOperationException("The native lease did not distinguish a live key from a stale generation.");

            var replacement=rewind();
            var current=replacement.units.Hot;
            var fresh=replacement.Find(id);
            if(fresh==null || fresh==actor || current==old || current.Resolve(fresh.Key)!=fresh)
                throw new InvalidOperationException("The restored native world lost the persistent actor identity.");
            var foreign=new ActorKey(old,fresh.Key.Slot,fresh.Key.Generation);
            if(old.Resolve(key)!=null || old.Resolve(fresh.Key)!=null ||
                current.Resolve(key)!=null || current.Resolve(foreign)!=null ||
                current.Resolve(new ActorKey(current,fresh.Key.Slot,0))!=null)
                throw new InvalidOperationException("A closed owner, foreign owner or stale generation resolved after rewind.");
        }
#endif

        // Keys survive dense compaction. A newly attached actor always has a
        // fresh generation, even on re-entry with the same external ID. Keys
        // are local to one world and never enter saves, reports or commands.
        private readonly struct ActorKey
        {
            internal readonly ActorColumns Owner;
            internal readonly int Slot;
            internal readonly ulong Generation;
            internal ActorKey(ActorColumns owner,int slot,ulong generation)
            {
                Owner=owner; Slot=slot; Generation=generation;
            }
        }

        // Staging, shelter, refit and embarkation each own the complete row
        // only while detached. A live actor keeps no shadow copy of its state.
        private sealed class ParkedActor
        {
            internal readonly object? Origin;
            internal ValuesRow Values;
            internal ParkedActor(object? origin=null) => Origin=origin;
        }

        private struct ValuesRow
        {
            internal double X, Y;
            internal int Heading, Maximum, Damage, Speed, Range, Period, Health, Pending;
            internal int Cooldown, TargetX, TargetY, FiringAt, Retry, Stalled, AvoidId, Turn;
            internal int AttackId, PursueAt, NodeId, Cargo, CargoKind, BuildTicks, QueueTicks, WorkTicks;
            internal int LoadNode, Slot, Receiver, ServiceAt, GatherLoad, FaceX, FaceY, EscortId;
            internal Work State;

        }

        private sealed partial class Unit
        {
            private ParkedActor? parked;
            // A final hit may be inspected after the casualty pass by a
            // shelter or a retained impact reader. No slot remains writable.
            private (double X,double Y,int Health) last;
            private ParkedActor Parked => parked ?? throw new InvalidOperationException("Retired actor.");
            private ActorColumns? columns;
            internal ActorKey Key { get; private set; }
            internal ulong Generation => Key.Generation;
            internal int Row { get; private set; } = -1;
            internal bool Detached => parked!=null && !retired;
            internal object? ParkedOrigin => parked?.Origin;
            private bool retired;

            // Value properties prevent a borrowed mutable ref from surviving
            // a relocation. Bulk readers may borrow only read-only spans.
            internal double X
            {
                get => columns==null ? parked?.Values.X ?? last.X : columns.X[Row];
                set { if(columns==null) Parked.Values.X=value; else columns.SetX(this,value); }
            }
            internal double Y
            {
                get => columns==null ? parked?.Values.Y ?? last.Y : columns.Y[Row];
                set { if(columns==null) Parked.Values.Y=value; else columns.SetY(this,value); }
            }
            internal int Heading
            {
                get => columns==null ? Parked.Values.Heading : columns.Heading[Row];
                set { if(columns==null) Parked.Values.Heading=value; else columns.SetHeading(this,value); }
            }
            internal int Maximum
            {
                get => columns==null ? Parked.Values.Maximum : columns.Maximum[Row];
                set { if(columns==null) Parked.Values.Maximum=value; else columns.SetMaximum(this,value); }
            }
            internal int Damage
            {
                get => columns==null ? Parked.Values.Damage : columns.Damage[Row];
                set { if(columns==null) Parked.Values.Damage=value; else columns.SetDamage(this,value); }
            }
            internal int Speed
            {
                get => columns==null ? Parked.Values.Speed : columns.Speed[Row];
                set { if(columns==null) Parked.Values.Speed=value; else columns.SetSpeed(this,value); }
            }
            internal int Range
            {
                get => columns==null ? Parked.Values.Range : columns.Range[Row];
                set { if(columns==null) Parked.Values.Range=value; else columns.SetRange(this,value); }
            }
            internal int Period
            {
                get => columns==null ? Parked.Values.Period : columns.Period[Row];
                set { if(columns==null) Parked.Values.Period=value; else columns.SetPeriod(this,value); }
            }
            internal int Health
            {
                get => columns==null ? parked?.Values.Health ?? last.Health : columns.Health[Row];
                set { if(columns==null) Parked.Values.Health=value; else columns.SetHealth(this,value); }
            }
            internal int Pending
            {
                get => columns==null ? Parked.Values.Pending : columns.Pending[Row];
                set { if(columns==null) Parked.Values.Pending=value; else columns.SetPending(this,value); }
            }
            internal int Cooldown
            {
                get => columns==null ? Parked.Values.Cooldown : columns.Cooldown[Row];
                set { if(columns==null) Parked.Values.Cooldown=value; else columns.SetCooldown(this,value); }
            }
            internal int TargetX
            {
                get => columns==null ? Parked.Values.TargetX : columns.TargetX[Row];
                set { if(columns==null) Parked.Values.TargetX=value; else columns.SetTargetX(this,value); }
            }
            internal int TargetY
            {
                get => columns==null ? Parked.Values.TargetY : columns.TargetY[Row];
                set { if(columns==null) Parked.Values.TargetY=value; else columns.SetTargetY(this,value); }
            }
            internal int FiringAt
            {
                get => columns==null ? Parked.Values.FiringAt : columns.FiringAt[Row];
                set { if(columns==null) Parked.Values.FiringAt=value; else columns.SetFiringAt(this,value); }
            }
            internal int Retry
            {
                get => columns==null ? Parked.Values.Retry : columns.Retry[Row];
                set { if(columns==null) Parked.Values.Retry=value; else columns.SetRetry(this,value); }
            }
            internal int Stalled
            {
                get => columns==null ? Parked.Values.Stalled : columns.Stalled[Row];
                set { if(columns==null) Parked.Values.Stalled=value; else columns.SetStalled(this,value); }
            }
            internal int AvoidId
            {
                get => columns==null ? Parked.Values.AvoidId : columns.AvoidId[Row];
                set { if(columns==null) Parked.Values.AvoidId=value; else columns.SetAvoidId(this,value); }
            }
            internal int Turn
            {
                get => columns==null ? Parked.Values.Turn : columns.Turn[Row];
                set { if(columns==null) Parked.Values.Turn=value; else columns.SetTurn(this,value); }
            }
            internal int AttackId
            {
                get => columns==null ? Parked.Values.AttackId : columns.AttackId[Row];
                set { if(columns==null) Parked.Values.AttackId=value; else columns.SetAttackId(this,value); }
            }
            internal int PursueAt
            {
                get => columns==null ? Parked.Values.PursueAt : columns.PursueAt[Row];
                set { if(columns==null) Parked.Values.PursueAt=value; else columns.SetPursueAt(this,value); }
            }
            internal int NodeId
            {
                get => columns==null ? Parked.Values.NodeId : columns.NodeId[Row];
                set { if(columns==null) Parked.Values.NodeId=value; else columns.SetNodeId(this,value); }
            }
            internal int Cargo
            {
                get => columns==null ? Parked.Values.Cargo : columns.Cargo[Row];
                set { if(columns==null) Parked.Values.Cargo=value; else columns.SetCargo(this,value); }
            }
            internal int CargoKind
            {
                get => columns==null ? Parked.Values.CargoKind : columns.CargoKind[Row];
                set { if(columns==null) Parked.Values.CargoKind=value; else columns.SetCargoKind(this,value); }
            }
            internal int BuildTicks
            {
                get => columns==null ? Parked.Values.BuildTicks : columns.BuildTicks[Row];
                set { if(columns==null) Parked.Values.BuildTicks=value; else columns.SetBuildTicks(this,value); }
            }
            internal int QueueTicks
            {
                get => columns==null ? Parked.Values.QueueTicks : columns.QueueTicks[Row];
                set { if(columns==null) Parked.Values.QueueTicks=value; else columns.SetQueueTicks(this,value); }
            }
            internal int WorkTicks
            {
                get => columns==null ? Parked.Values.WorkTicks : columns.WorkTicks[Row];
                set { if(columns==null) Parked.Values.WorkTicks=value; else columns.SetWorkTicks(this,value); }
            }
            internal int LoadNode
            {
                get => columns==null ? Parked.Values.LoadNode : columns.LoadNode[Row];
                set { if(columns==null) Parked.Values.LoadNode=value; else columns.SetLoadNode(this,value); }
            }
            internal int Slot
            {
                get => columns==null ? Parked.Values.Slot : columns.Slot[Row];
                set { if(columns==null) Parked.Values.Slot=value; else columns.SetSlot(this,value); }
            }
            internal int Receiver
            {
                get => columns==null ? Parked.Values.Receiver : columns.Receiver[Row];
                set { if(columns==null) Parked.Values.Receiver=value; else columns.SetReceiver(this,value); }
            }
            internal int ServiceAt
            {
                get => columns==null ? Parked.Values.ServiceAt : columns.ServiceAt[Row];
                set { if(columns==null) Parked.Values.ServiceAt=value; else columns.SetServiceAt(this,value); }
            }
            internal int GatherLoad
            {
                get => columns==null ? Parked.Values.GatherLoad : columns.GatherLoad[Row];
                set { if(columns==null) Parked.Values.GatherLoad=value; else columns.SetGatherLoad(this,value); }
            }
            internal int FaceX
            {
                get => columns==null ? Parked.Values.FaceX : columns.FaceX[Row];
                set { if(columns==null) Parked.Values.FaceX=value; else columns.SetFaceX(this,value); }
            }
            internal int FaceY
            {
                get => columns==null ? Parked.Values.FaceY : columns.FaceY[Row];
                set { if(columns==null) Parked.Values.FaceY=value; else columns.SetFaceY(this,value); }
            }
            internal int EscortId
            {
                get => columns==null ? Parked.Values.EscortId : columns.EscortId[Row];
                set { if(columns==null) Parked.Values.EscortId=value; else columns.SetEscortId(this,value); }
            }
            internal Work State
            {
                get => columns==null ? Parked.Values.State : columns.State[Row];
                set { if(columns==null) Parked.Values.State=value; else columns.SetState(this,value); }
            }

            internal void CompleteStride(double x,double y)
            {
                if(columns!=null) { columns.CompleteStride(this,x,y); return; }
                X=x; Y=y;
                Stalled=Turn=AvoidId=0;
            }

            internal void SetFacing(int x,int y)
            {
                if(columns!=null) { columns.SetFacing(this,x,y); return; }
                FaceX=x; FaceY=y;
            }

            internal ValuesRow ArchiveRow()
            {
                if(columns==null) return Parked.Values;
                columns.Read(Row,out var row);
                return row;
            }

            internal void RestoreRow(in ValuesRow values) => Parked.Values=values;

            internal void RestoreRetired() => retired=true;

            internal void Attach(ActorKey key,int row)
            {
                key.Owner.Store(row,in Parked.Values);
                parked=null;
                columns=key.Owner;
                Key=key;
                Row=row;
            }

            internal void MoveLast(int row)
            {
                columns!.Move(Row,row);
                Row=row;
            }

            internal void Leave(bool retain)
            {
                // House lifts can reverse after the truck dies. The clinic
                // plan and rooms also retain a site until their next cut.
                // Revoke the field key even when another owner needs the row.
                retired=!retain;
                if(retain || Kind is Hull.Mover or Hull.Clinic || Detail.Mode==FieldOp.Pack || Room!=null)
                {
                    var source=columns!;
                    parked=new ParkedActor(source.ReportIdentity);
                    source.Read(Row,out parked.Values);
                }
                else last=(X,Y,Health);
                Row=-1;
                Key=default;
                columns=null;
            }
        }

        // Packed rows are the sole live authority. The stable slot directory
        // handles references, while gameplay retains its explicit roster order.
        private sealed class ActorColumns
        {
            private readonly ActorRoster owner;
            internal ActorColumns(ActorRoster owner) => this.owner=owner;
#if CROSSING_DIAGNOSTICS || CROSSING_CHECKS
            internal ActivityWindow? Activity;
#endif

            private Unit?[] slots=Array.Empty<Unit?>(), packed=Array.Empty<Unit?>();
            private int[] free=Array.Empty<int>();
            // Before the first hole both directions are identity. Skip native
            // span acquisition there without caching a pointer across a grow.
            private int firstFree=-1, count, identityPrefix;
            private ulong issued;
            internal ulong PositionVersion, VitalVersion, DeploymentVersion;
            internal int Count => count;
            internal Unit At(int row) => packed[row]!;
            // Bound the map by live rows. Before
            // the first hole, roster rank already equals packed row.
            internal ReadOnlySpan<int> RosterRows(out int prefix)
            {
                prefix=identityPrefix;
                return prefix==count ? default : data.Order.Span.Slice(0,count);
            }

            internal int RosterRow(int index) => (uint)index<(uint)identityPrefix ? index :
                (uint)index<(uint)count ? data.Order.Span[index] : throw new ArgumentOutOfRangeException(nameof(index));
            internal int Rank(int physicalRow) => (uint)physicalRow<(uint)identityPrefix ? physicalRow :
                (uint)physicalRow<(uint)count ? data.Rank.Span[physicalRow] : throw new ArgumentOutOfRangeException(nameof(physicalRow));

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private int Live(Unit actor)
            {
                if(actor.Key.Owner!=this) throw new InvalidOperationException("Wrong actor owner.");
                return actor.Row;
            }

            // Exactly one backing store per column. Neither the host nor the
            // player converts the roster on a simulation or publication tick.
            private readonly struct Column<T> where T : unmanaged
            {
                private readonly T[]? managed;
                private readonly IActorColumn<T>? owned;
                internal Column(T[] values) { managed=values; owned=null; }
                internal Column(IActorColumn<T> values) { owned=values; managed=null; }
                internal Span<T> Span => owned!=null ? owned.Span : managed.AsSpan();
            }

            // A failed grow or initial attachment must leave the old directory,
            // row payloads and generations intact. Publish after the full copy.
            private sealed class Storage : IDisposable
            {
                private readonly List<IDisposable>? owned;
                // Order maps gameplay rank to a packed row. Rank maps back.
                // Both describe the same live prefix, including after a swap.
                internal readonly Column<int> Order, Rank;
                internal readonly Column<double> X, Y;
                internal readonly Column<int> Heading, Maximum, Damage;
                internal readonly Column<int> Speed, Range, Period;
                internal readonly Column<int> Health, Pending, Cooldown;
                internal readonly Column<int> TargetX, TargetY, FiringAt;
                internal readonly Column<int> Retry, Stalled, AvoidId;
                internal readonly Column<int> Turn, AttackId, PursueAt;
                internal readonly Column<int> NodeId, Cargo, CargoKind;
                internal readonly Column<int> BuildTicks, QueueTicks, WorkTicks;
                internal readonly Column<int> LoadNode, Slot, Receiver;
                internal readonly Column<int> ServiceAt, GatherLoad, FaceX;
                internal readonly Column<int> FaceY, EscortId;
                internal readonly Column<Work> State;

                internal readonly Column<uint> Knowledge, Report, OwnerWrites, Building, Escort, Intent;

                internal Storage(int size,int count,Storage? old,IActorAllocator? allocator)
                {
                    if(allocator!=null) owned=new List<IDisposable>();
                    Column<T> Create<T>(Column<T> source,int length,int used,bool bits=false) where T : unmanaged
                    {
                        if(length==0) return new Column<T>(Array.Empty<T>());
                        Column<T> next;
                        if(allocator==null) next=new Column<T>(new T[length]);
                        else
                        {
                            var block=allocator.Allocate<T>(length,bits);
                            try { owned!.Add(block); }
                            catch { block.Dispose(); throw; }
                            next=new Column<T>(block);
                            if(next.Span.Length!=length)
                                throw new InvalidOperationException("Invalid actor column capacity.");
                        }
                        if(used!=0) source.Span.Slice(0,used).CopyTo(next.Span);
                        return next;
                    }
                    try
                    {
                        Order=Create<int>(old?.Order ?? default,size,count);
                        Rank=Create<int>(old?.Rank ?? default,size,count);
                        X=Create<double>(old?.X ?? default,size,count);
                        Y=Create<double>(old?.Y ?? default,size,count);
                        Heading=Create<int>(old?.Heading ?? default,size,count);
                        Maximum=Create<int>(old?.Maximum ?? default,size,count);
                        Damage=Create<int>(old?.Damage ?? default,size,count);
                        Speed=Create<int>(old?.Speed ?? default,size,count);
                        Range=Create<int>(old?.Range ?? default,size,count);
                        Period=Create<int>(old?.Period ?? default,size,count);
                        Health=Create<int>(old?.Health ?? default,size,count);
                        Pending=Create<int>(old?.Pending ?? default,size,count);
                        Cooldown=Create<int>(old?.Cooldown ?? default,size,count);
                        TargetX=Create<int>(old?.TargetX ?? default,size,count);
                        TargetY=Create<int>(old?.TargetY ?? default,size,count);
                        FiringAt=Create<int>(old?.FiringAt ?? default,size,count);
                        Retry=Create<int>(old?.Retry ?? default,size,count);
                        Stalled=Create<int>(old?.Stalled ?? default,size,count);
                        AvoidId=Create<int>(old?.AvoidId ?? default,size,count);
                        Turn=Create<int>(old?.Turn ?? default,size,count);
                        AttackId=Create<int>(old?.AttackId ?? default,size,count);
                        PursueAt=Create<int>(old?.PursueAt ?? default,size,count);
                        NodeId=Create<int>(old?.NodeId ?? default,size,count);
                        Cargo=Create<int>(old?.Cargo ?? default,size,count);
                        CargoKind=Create<int>(old?.CargoKind ?? default,size,count);
                        BuildTicks=Create<int>(old?.BuildTicks ?? default,size,count);
                        QueueTicks=Create<int>(old?.QueueTicks ?? default,size,count);
                        WorkTicks=Create<int>(old?.WorkTicks ?? default,size,count);
                        LoadNode=Create<int>(old?.LoadNode ?? default,size,count);
                        Slot=Create<int>(old?.Slot ?? default,size,count);
                        Receiver=Create<int>(old?.Receiver ?? default,size,count);
                        ServiceAt=Create<int>(old?.ServiceAt ?? default,size,count);
                        GatherLoad=Create<int>(old?.GatherLoad ?? default,size,count);
                        FaceX=Create<int>(old?.FaceX ?? default,size,count);
                        FaceY=Create<int>(old?.FaceY ?? default,size,count);
                        EscortId=Create<int>(old?.EscortId ?? default,size,count);
                        State=Create<Work>(old?.State ?? default,size,count);
                        Knowledge=Create<uint>(old?.Knowledge ?? default,CandidateWords(size),CandidateWords(count),true);
                        Knowledge.Span.Slice(CandidateWords(count)).Clear();
                        Report=Create<uint>(old?.Report ?? default,CandidateWords(size),CandidateWords(count),true);
                        Report.Span.Slice(CandidateWords(count)).Clear();
                        OwnerWrites=Create<uint>(old?.OwnerWrites ?? default,CandidateWords(size),CandidateWords(count),true);
                        OwnerWrites.Span.Slice(CandidateWords(count)).Clear();
                        Building=Create<uint>(old?.Building ?? default,CandidateWords(size),CandidateWords(count),true);
                        Building.Span.Slice(CandidateWords(count)).Clear();
                        Escort=Create<uint>(old?.Escort ?? default,CandidateWords(size),CandidateWords(count),true);
                        Escort.Span.Slice(CandidateWords(count)).Clear();
                        Intent=Create<uint>(old?.Intent ?? default,CandidateWords(size),CandidateWords(count),true);
                        Intent.Span.Slice(CandidateWords(count)).Clear();
                    }
                    catch { Dispose(); throw; }
                }

                public void Dispose()
                {
                    if(owned==null) return;
                    foreach(var block in owned) block.Dispose();
                    owned.Clear();
                }
            }

            private static readonly Storage empty=new Storage(0,0,null,null);
            private Storage data=empty;
            internal object StorageIdentity => !closed ? data : throw new ObjectDisposedException(nameof(ActorColumns));
            private IActorAllocator? allocator;
            private bool closed;
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR || CROSSING_CHECKS
            internal ColumnUse AttachedColumns,WrittenLists;
            internal long PhaseCopyBytes;
#endif
            private List<IDisposable>? phases;
            internal IActorAllocator? Allocator => !closed ? allocator : throw new ObjectDisposedException(nameof(ActorColumns));
            internal void Retain(IDisposable phase) => (phases??=new List<IDisposable>()).Add(phase);
            // A bit covers one dirty word until the field needs more than
            // 32 words. Fold adjacent groups on growth so the index always
            // fits one register, independent of installed roster capacity.
            // Removals may leave an empty group marked until the cut. They
            // always erase the actual bit immediately, including on reuse.
            private struct DirtyGroups
            {
                private uint groups;
                private int shift;

                internal void Touch(int word)
                {
                    while((word>>shift)>=sizeof(uint)*8)
                    {
                        uint old=groups;
                        groups=0;
                        while(old!=0) groups|=1u<<(RidgeBits.TakeBit(ref old)>>1);
                        shift++;
                    }
                    uint bit=1u<<(word>>shift);
                    if((groups&bit)==0) groups|=bit;
                }

                internal DirtyCursor Read(ActorColumns owner,int length) => new(owner,groups,shift,length);

                internal void Clear(ActorColumns owner,Span<uint> words,Span<uint> paired=default)
                {
                    var cursor=Read(owner,words.Length);
                    while(cursor.Range(out int start,out int end))
                    {
                        words.Slice(start,end-start).Clear();
                        if(!paired.IsEmpty) paired.Slice(start,end-start).Clear();
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR || CROSSING_CHECKS
                        owner.DirtyBytesCleared+=(end-start)*sizeof(uint)*(paired.IsEmpty ? 1 : 2);
#endif
                    }
                    groups=0;
                }
            }

            // Iteration preserves the physical order used by both readers.
            // Coalesce consecutive groups into one span, including the dense
            // case. An empty selection never opens a data word.
            internal struct DirtyCursor
            {
                private uint remaining;
                private readonly int shift,length;
                private int current,limit;
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR || CROSSING_CHECKS
                private readonly ActorColumns owner;
#endif
                internal DirtyCursor(ActorColumns owner,uint groups,int shift,int length)
                {
                    remaining=groups;
                    this.shift=shift;
                    this.length=length;
                    current=-1;
                    limit=0;
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR || CROSSING_CHECKS
                    this.owner=owner;
#endif
                }
                internal bool Range(out int start,out int end)
                {
                    if(remaining==0) { start=end=0; return false; }
                    int first=RidgeBits.TakeBit(ref remaining),after=first+1;
                    while(remaining!=0 && (remaining&(1u<<after))!=0)
                    {
                        remaining&=remaining-1;
                        after++;
                    }
                    start=first<<shift;
                    end=Math.Min(length,after<<shift);
                    return start<end;
                }
                public DirtyCursor GetEnumerator() => this;
                public int Current => current;
                public bool MoveNext()
                {
                    if(++current<limit) return true;
                    if(!Range(out current,out limit)) return false;
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR || CROSSING_CHECKS
                    owner.DirtyBytesVisited+=(limit-current)*sizeof(uint);
#endif
                    return true;
                }
            }
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR || CROSSING_CHECKS
            internal long DirtyBytesVisited,DirtyBytesCleared;
#endif
            private DirtyGroups knowledgeGroups,reportGroups;
            internal DirtyCursor KnowledgeWords => knowledgeGroups.Read(this,CandidateWords(count));
            internal DirtyCursor ReportWords => reportGroups.Read(this,CandidateWords(count));
            private Span<uint> Knowledge => data.Knowledge.Span;
            internal ulong KnowledgeVersion { get; private set; }
            internal ReadOnlySpan<uint> KnowledgeDirty => Knowledge.Slice(0,CandidateWords(count));
            internal void ClearKnowledgeDirty() => knowledgeGroups.Clear(this,Knowledge.Slice(0,CandidateWords(count)));
            internal void DirtyKnowledge(int row)
            {
                if((uint)row>=(uint)count) throw new ArgumentOutOfRangeException(nameof(row));
                ref uint word=ref Knowledge[row>>5];
                if(word==0) knowledgeGroups.Touch(row>>5);
                word|=1u<<(row&31);
                KnowledgeVersion++;
            }

            // This token identifies the world without retaining its storage.
            // Report readers also keep their own change cursors.
            internal readonly object ReportIdentity=new object();
            internal ulong ReportVersion { get; private set; }
            internal ulong ClearedReportVersion { get; private set; }
            internal ReadOnlySpan<uint> ReportDirty => data.Report.Span.Slice(0,CandidateWords(count));
            // A subset of Report. A general write wins over any number of
            // presentation writes until a successful publication clears both.
            internal ReadOnlySpan<uint> OwnerWrites => data.OwnerWrites.Span.Slice(0,CandidateWords(count));
#if CROSSING_CHECKS
            internal int OwnerMaskBytes => checked(data.OwnerWrites.Span.Length*sizeof(uint));
#endif
            internal void ClearReportDirty()
            {
                reportGroups.Clear(this,data.Report.Span.Slice(0,CandidateWords(count)),data.OwnerWrites.Span);
                ClearedReportVersion=ReportVersion;
            }
            internal void DirtyReport(int row) => DirtyReport(row,presentationOnly:false);

            private void DirtyReport(int row,bool presentationOnly)
            {
                if((uint)row>=(uint)count) throw new ArgumentOutOfRangeException(nameof(row));
                ref uint word=ref data.Report.Span[row>>5];
                if(word==0) reportGroups.Touch(row>>5);
                uint bit=1u<<(row&31);
                word|=bit;
                if(!presentationOnly) data.OwnerWrites.Span[row>>5]|=bit;
                ReportVersion++;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            // Leave the general owner invalidation in place for every new
            // column. Only public fields and writer-only bookkeeping opt out.
            private bool Write(Unit actor,Span<int> column,int value,bool presentationOnly=false)
            {
                int row=Live(actor);
                if(column[row]==value) return false;
                column[row]=value;
                DirtyReport(row,presentationOnly);
                return true;
            }

            internal void Bind(IActorAllocator source)
            {
                if(closed) throw new ObjectDisposedException(nameof(ActorColumns));
                if(allocator!=null) throw new InvalidOperationException("Actor columns already owned.");
                data=new Storage(packed.Length,count,data,source);
                allocator=source;
            }

            internal void Close()
            {
                closed=true;
                identityPrefix=0;
                if(phases!=null)
                {
                    foreach(var buffer in phases) buffer.Dispose();
                    phases.Clear();
                }
                var old=data;
                data=empty;
                allocator=null;
                old.Dispose();
            }

            // Each group is one synchronous publication on a live row.
            // Set the mask on the first actual change, at the original
            // write site. Further changes still advance every version.
            // No lease or dirty state survives a call or crosses a pop.
            private struct PoseWrites
            {
                private bool reported,known;

                internal void Report(ActorColumns columns,int row)
                {
                    if(reported) columns.ReportVersion++;
                    else { columns.DirtyReport(row,presentationOnly:true); reported=true; }
                }

                internal void Observe(ActorColumns columns,int row)
                {
                    if(known) columns.KnowledgeVersion++;
                    else { columns.DirtyKnowledge(row); known=true; }
                }
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private void Coordinate(Unit actor,int row,ref double current,double value,ref PoseWrites marks)
            {
                if(current!=value)
                {
                    marks.Report(this,row);
                    PositionVersion++;
                    if(Round(current)!=Round(value)) marks.Observe(this,row);
                    if(actor.Emitting) owner.SignalMoved(actor);
                }
                current=value;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private void PoseField(int row,ref int current,int value,bool visible,ref PoseWrites marks)
            {
                if(current==value) return;
                current=value;
                if(visible) marks.Observe(this,row);
                marks.Report(this,row);
            }

            internal ReadOnlySpan<double> X => data.X.Span.Slice(0,count);
            internal void SetX(Unit actor,double value)
            {
                var xs=data.X.Span;
                int row=Live(actor);
                PoseWrites marks=default;
                Coordinate(actor,row,ref xs[row],value,ref marks);
            }
            internal ReadOnlySpan<double> Y => data.Y.Span.Slice(0,count);
            internal void SetY(Unit actor,double value)
            {
                var ys=data.Y.Span;
                int row=Live(actor);
                PoseWrites marks=default;
                Coordinate(actor,row,ref ys[row],value,ref marks);
            }

            // Match the setter order of X, Y and Stalled = Turn = AvoidId = 0.
            // Earlier ranks and both visibility cursors see the whole stride
            // before a path pop, heading, observer or other actor can run.
            internal void CompleteStride(Unit actor,double x,double y)
            {
                var xs=data.X.Span;
                int row=Live(actor);
                PoseWrites marks=default;
                Coordinate(actor,row,ref xs[row],x,ref marks);
                Coordinate(actor,row,ref data.Y.Span[row],y,ref marks);
                PoseField(row,ref data.AvoidId.Span[row],0,false,ref marks);
                PoseField(row,ref data.Turn.Span[row],0,false,ref marks);
                PoseField(row,ref data.Stalled.Span[row],0,false,ref marks);
            }

            internal ReadOnlySpan<int> Heading => data.Heading.Span.Slice(0,count);
            internal void SetHeading(Unit actor,int value)
            {
                int row=Live(actor);
                ref var current=ref data.Heading.Span[row];
                if(current==value) return;
                current=value;
                DirtyKnowledge(row);
                DirtyReport(row,presentationOnly:true);
            }
            internal ReadOnlySpan<int> Maximum => data.Maximum.Span.Slice(0,count);
            internal void SetMaximum(Unit actor,int value) => Write(actor,data.Maximum.Span,value,presentationOnly:true);
            internal ReadOnlySpan<int> Damage => data.Damage.Span.Slice(0,count);
            internal void SetDamage(Unit actor,int value) => Write(actor,data.Damage.Span,value);
            internal ReadOnlySpan<int> Speed => data.Speed.Span.Slice(0,count);
            internal void SetSpeed(Unit actor,int value) => Write(actor,data.Speed.Span,value);
            internal ReadOnlySpan<int> Range => data.Range.Span.Slice(0,count);
            internal void SetRange(Unit actor,int value) => Write(actor,data.Range.Span,value);
            internal ReadOnlySpan<int> Period => data.Period.Span.Slice(0,count);
            internal void SetPeriod(Unit actor,int value) => Write(actor,data.Period.Span,value);
            internal ReadOnlySpan<int> Health => data.Health.Span.Slice(0,count);
            internal void SetHealth(Unit actor,int value)
            {
                ref var current=ref data.Health.Span[Live(actor)];
                if((current<=0)!=(value<=0)) DirtyKnowledge(actor.Row);
                if(current!=value) { DirtyReport(actor.Row,presentationOnly:true); VitalVersion++; }
                current=value;
            }
            internal ReadOnlySpan<int> Pending => data.Pending.Span.Slice(0,count);
            internal void SetPending(Unit actor,int value) => Write(actor,data.Pending.Span,value,presentationOnly:true);
            internal ReadOnlySpan<int> Cooldown => data.Cooldown.Span.Slice(0,count);
            internal void SetCooldown(Unit actor,int value) => Write(actor,data.Cooldown.Span,value,presentationOnly:true);
            internal ReadOnlySpan<int> TargetX => data.TargetX.Span.Slice(0,count);
            internal void SetTargetX(Unit actor,int value)
            {
                if(Write(actor,data.TargetX.Span,value)) owner.Reservations?.Changed(this,actor);
            }
            internal ReadOnlySpan<int> TargetY => data.TargetY.Span.Slice(0,count);
            internal void SetTargetY(Unit actor,int value)
            {
                if(Write(actor,data.TargetY.Span,value)) owner.Reservations?.Changed(this,actor);
            }
            internal ReadOnlySpan<int> FiringAt => data.FiringAt.Span.Slice(0,count);
            internal void SetFiringAt(Unit actor,int value) => Write(actor,data.FiringAt.Span,value,presentationOnly:true);
            internal ReadOnlySpan<int> Retry => data.Retry.Span.Slice(0,count);
            internal void SetRetry(Unit actor,int value) => Write(actor,data.Retry.Span,value,presentationOnly:true);
            internal ReadOnlySpan<int> Stalled => data.Stalled.Span.Slice(0,count);
            internal void SetStalled(Unit actor,int value) => Write(actor,data.Stalled.Span,value,presentationOnly:true);
            internal ReadOnlySpan<int> AvoidId => data.AvoidId.Span.Slice(0,count);
            internal void SetAvoidId(Unit actor,int value) => Write(actor,data.AvoidId.Span,value,presentationOnly:true);
            internal ReadOnlySpan<int> Turn => data.Turn.Span.Slice(0,count);
            internal void SetTurn(Unit actor,int value) => Write(actor,data.Turn.Span,value,presentationOnly:true);
            internal ReadOnlySpan<int> AttackId => data.AttackId.Span.Slice(0,count);
            internal void SetAttackId(Unit actor,int value) => Write(actor,data.AttackId.Span,value);
            internal ReadOnlySpan<int> PursueAt => data.PursueAt.Span.Slice(0,count);
            internal void SetPursueAt(Unit actor,int value) => Write(actor,data.PursueAt.Span,value,presentationOnly:true);
            internal ReadOnlySpan<int> NodeId => data.NodeId.Span.Slice(0,count);
            internal void SetNodeId(Unit actor,int value)
            {
                if(Write(actor,data.NodeId.Span,value)) owner.Reservations?.Changed(this,actor);
            }
            internal ReadOnlySpan<int> Cargo => data.Cargo.Span.Slice(0,count);
            internal void SetCargo(Unit actor,int value) => Write(actor,data.Cargo.Span,value);
            internal ReadOnlySpan<int> CargoKind => data.CargoKind.Span.Slice(0,count);
            internal void SetCargoKind(Unit actor,int value) => Write(actor,data.CargoKind.Span,value);
            internal ReadOnlySpan<int> BuildTicks => data.BuildTicks.Span.Slice(0,count);
            internal void SetBuildTicks(Unit actor,int value)
            {
                ref var current=ref data.BuildTicks.Span[Live(actor)];
                if((current==0)!=(value==0)) DirtyKnowledge(actor.Row);
                if(current!=value) { DirtyReport(actor.Row); VitalVersion++; }
                current=value;
            }
            internal ReadOnlySpan<int> QueueTicks => data.QueueTicks.Span.Slice(0,count);
            internal void SetQueueTicks(Unit actor,int value) => Write(actor,data.QueueTicks.Span,value);
            internal ReadOnlySpan<int> WorkTicks => data.WorkTicks.Span.Slice(0,count);
            internal void SetWorkTicks(Unit actor,int value) => Write(actor,data.WorkTicks.Span,value);
            internal ReadOnlySpan<int> LoadNode => data.LoadNode.Span.Slice(0,count);
            internal void SetLoadNode(Unit actor,int value) => Write(actor,data.LoadNode.Span,value);
            internal ReadOnlySpan<int> Slot => data.Slot.Span.Slice(0,count);
            internal void SetSlot(Unit actor,int value)
            {
                if(Write(actor,data.Slot.Span,value)) owner.Reservations?.Changed(this,actor);
            }
            internal ReadOnlySpan<int> Receiver => data.Receiver.Span.Slice(0,count);
            internal void ClaimChanged(Unit actor)
            {
                owner.Services?.Changed(this,actor);
                owner.DestinationChanged(actor);
            }
            internal void SetReceiver(Unit actor,int value)
            {
                if(!Write(actor,data.Receiver.Span,value)) return;
                if(RidgeStats.Marine(actor.Kind)) owner.Reservations?.Changed(this,actor);
                if(actor.ResupplyId>0) ClaimChanged(actor);
            }
            internal ReadOnlySpan<int> ServiceAt => data.ServiceAt.Span.Slice(0,count);
            internal void SetServiceAt(Unit actor,int value) => Write(actor,data.ServiceAt.Span,value,presentationOnly:true);
            internal ReadOnlySpan<int> GatherLoad => data.GatherLoad.Span.Slice(0,count);
            internal void SetGatherLoad(Unit actor,int value) => Write(actor,data.GatherLoad.Span,value,presentationOnly:true);
            internal ReadOnlySpan<int> FaceX => data.FaceX.Span.Slice(0,count);
            internal void SetFaceX(Unit actor,int value)
            {
                int row=Live(actor);
                PoseWrites marks=default;
                PoseField(row,ref data.FaceX.Span[row],value,true,ref marks);
            }
            internal ReadOnlySpan<int> FaceY => data.FaceY.Span.Slice(0,count);
            internal void SetFaceY(Unit actor,int value)
            {
                int row=Live(actor);
                PoseWrites marks=default;
                PoseField(row,ref data.FaceY.Span[row],value,true,ref marks);
            }
            internal void SetFacing(Unit actor,int x,int y)
            {
                int row=Live(actor);
                PoseWrites marks=default;
                PoseField(row,ref data.FaceX.Span[row],x,true,ref marks);
                PoseField(row,ref data.FaceY.Span[row],y,true,ref marks);
            }
            internal ReadOnlySpan<int> EscortId => data.EscortId.Span.Slice(0,count);
            internal void SetEscortId(Unit actor,int value)
            {
                if(Write(actor,data.EscortId.Span,value)) Mark(data.Escort.Span,Rank(actor.Row),value!=0);
            }
            internal ReadOnlySpan<Work> State => data.State.Span.Slice(0,count);
            internal void FieldChanged(Unit actor,bool spans) => owner.FieldChanged(actor,spans);

            internal void SetState(Unit actor,Work value)
            {
                int row=Live(actor);
                ref var current=ref data.State.Span[row];
                if(current==value) return;
                if(current==Work.Build || value==Work.Build) MarkBuilding(row,value);
                if(current==Work.Engineer || value==Work.Engineer) owner.EngineeringChanged(actor,value);
                bool salvage=current==Work.Salvage || value==Work.Salvage;
                bool cutting=current==Work.Fell || value==Work.Fell;
                bool intent=current is Work.Idle or Work.Blocked || value is Work.Idle or Work.Blocked;
                current=value;
                if(intent && (actor.RouteHeld || actor.Orders!=null || actor.Flags!=OrderFlags.None))
                    IntentChanged(actor);
                if(cutting && actor.AimSite<0) FieldChanged(actor,spans:false);
                if(salvage) owner.DestinationChanged(actor);
                DirtyKnowledge(row);
                DirtyReport(row);
            }

            // Intent activation is ordered by gameplay rank. The active leg,
            // target, actual path and retry clock still belong to the live
            // decision. Include an idle actor even with a path so the last
            // route pop needs no queue notification.
            internal ReadOnlySpan<uint> IntentRanks => data.Intent.Span.Slice(0,CandidateWords(count));
            internal void IntentChanged(Unit actor)
            {
                int row=Live(actor);
                bool ready=data.State.Span[row] switch
                {
                    Work.Blocked => actor.RouteHeld,
                    Work.Idle => !actor.RouteHeld && (actor.Flags!=OrderFlags.None || actor.Orders?.Count>0),
                    _ => false
                };
                Mark(data.Intent.Span,Rank(row),ready && RidgeStats.Mobile(actor.Kind));
            }

            // Physical membership is suitable for counts and overlap checks.
            // No ordered assignment may use this instead of roster order.
            private void MarkBuilding(int row,Work state) => Mark(data.Building.Span,row,state==Work.Build);

            private static void Mark(Span<uint> words,int row,bool active)
            {
                ref var word=ref words[row>>5];
                uint bit=1u<<(row&31);
                if(active) word|=bit;
                else word&=~bit;
            }

            internal Unit? NextBuilding(ref int row) => NextMarked(data.Building.Span,ref row);
            private Unit? NextMarked(ReadOnlySpan<uint> words,ref int row)
            {
                row=NextIndex(words,row);
                return row<count ? At(row++) : null;
            }

            // Guard decisions share movement state. Follow logical ranks even
            // when physical compaction has exchanged the first and last rows.
            internal ReadOnlySpan<uint> EscortRanks => data.Escort.Span.Slice(0,CandidateWords(count));
            internal int NextEscort(int rank) => NextIndex(EscortRanks,rank);
            internal int NextIntent(int rank) => NextIndex(IntentRanks,rank);
            private int NextIndex(ReadOnlySpan<uint> words,int row)
            {
                while(row<count)
                {
                    int page=row>>5;
                    uint bits=words[page] & (uint.MaxValue<<(row&31));
                    if(bits!=0) return (page<<5)+RidgeBits.TakeBit(ref bits);
                    row=(page+1)<<5;
                }
                return count;
            }

            internal void Reserve(int size)
            {
                if(closed) throw new ObjectDisposedException(nameof(ActorColumns));
                if(size<=packed.Length) return;
                int n=Math.Max(size,packed.Length==0 ? ActorRoster.IndexFrom : checked(2*packed.Length));
                // packed.Length commits the capacity. A failure growing a
                // directory array can leave spare capacity, never live rows.
                Array.Resize(ref slots,n);
                Array.Resize(ref free,n);
                var replacement=new Storage(n,count,data,allocator);
                try { Array.Resize(ref packed,n); }
                catch { replacement.Dispose(); throw; }
                var previous=data;
                data=replacement;
                previous.Dispose();
            }

            internal void Add(Unit actor)
            {
                if(!actor.Detached) throw new InvalidOperationException("Actor already placed or retired.");
                if(actor.ParkedOrigin is object origin && origin!=ReportIdentity)
                    throw new InvalidOperationException("Wrong actor origin.");
                Reserve(count+1);
                int slot=count;
                if(firstFree>=0)
                {
                    slot=firstFree;
                    firstFree=free[slot];
                }
                var key=new ActorKey(this,slot,checked(++issued));
                actor.Attach(key,count);
                data.Rank.Span[count]=data.Order.Span[count]=count;
                if(identityPrefix==count) identityPrefix++;
                slots[slot]=packed[count++]=actor;
#if CROSSING_DIAGNOSTICS || CROSSING_CHECKS
                Activity?.Enter(actor);
#endif
                // Both a decoded queue and a released guest re-enter here.
                IntentChanged(actor);
                DirtyReport(count-1);
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            internal Unit? Resolve(in ActorKey key)
            {
                if(closed || key.Owner!=this || (uint)key.Slot>=(uint)slots.Length) return null;
                var actor=slots[key.Slot];
                return actor!=null && actor.Generation==key.Generation ? actor : null;
            }

            // Physical swaps leave ordered membership alone. Shift it only
            // when the corresponding logical rank closes a gap. Copy in
            // ascending order so a future source bit cannot be overwritten.
            private static void ShiftRank(Span<uint> words,int from,int to) =>
                Mark(words,to,(words[from>>5]&(1u<<(from&31)))!=0);

            private void TrimRanks(Span<uint> words,int previous)
            {
                int live=CandidateWords(count);
                if((count&31)!=0) words[live-1]&=(1u<<(count&31))-1;
                words.Slice(live,CandidateWords(previous)-live).Clear();
            }

            internal void Remove(Unit actor)
            {
                var intents=data.Intent.Span;
                var escorts=data.Escort.Span;
                var order=data.Order.Span.Slice(0,count);
                var rank=data.Rank.Span.Slice(0,count);
                int index=rank[Live(actor)];
                Release(actor,true,order,rank);
                for(int i=index;i<count;++i)
                {
                    int row=order[i+1];
                    order[i]=row;
                    rank[row]=i;
                    ShiftRank(intents,i+1,i);
                    ShiftRank(escorts,i+1,i);
                }
                Mark(intents,count,false);
                Mark(escorts,count,false);
            }

            internal int Compact(Predicate<Unit>? match)
            {
                int original=count,kept=0;
                var intents=data.Intent.Span;
                var escorts=data.Escort.Span;
                var order=data.Order.Span.Slice(0,original);
                var rank=data.Rank.Span.Slice(0,original);
                var health=match==null ? Health : default;
                for(int i=0;i<original;++i)
                {
                    int row=order[i];
                    var actor=packed[row]!;
                    if(match==null ? health[row]<=0 : match(actor))
                    {
                        Release(actor,match!=null,order,rank);
                        continue;
                    }
                    if(i!=kept)
                    {
                        order[kept]=row;
                        rank[row]=kept;
                        ShiftRank(intents,i,kept);
                        ShiftRank(escorts,i,kept);
                    }
                    kept++;
                }
                if(kept!=original)
                {
                    TrimRanks(intents,original);
                    TrimRanks(escorts,original);
                }
                return original-kept;
            }

            internal void Clear()
            {
                var order=data.Order.Span.Slice(0,count);
                var rank=data.Rank.Span.Slice(0,count);
                while(count>0) Release(packed[count-1]!,true,order,rank);
                TrimRanks(data.Intent.Span,order.Length);
                TrimRanks(data.Escort.Span,order.Length);
            }

            private void Release(Unit actor,bool retain,Span<int> order,Span<int> rank)
            {
                var key=actor.Key;
                int row=actor.Row;
                if(Resolve(key)!=actor || packed[row]!=actor)
                    throw new InvalidOperationException("Stale actor removal.");
                owner.Reservations?.Changed(this,actor);
                owner.Services?.Changed(this,actor);
#if CROSSING_DIAGNOSTICS || CROSSING_CHECKS
                Activity?.Leave(actor);
#endif
                actor.Leave(retain);
                slots[key.Slot]=null;
                free[key.Slot]=firstFree;
                firstFree=key.Slot;
                identityPrefix=Math.Min(identityPrefix,row);
                int last=--count;
                if(last!=row)
                {
                    var moved=packed[last]!;
                    rank[row]=rank[last];
                    order[rank[row]]=row;
                    moved.MoveLast(row);
                    packed[row]=moved;
                    DirtyReport(row);
                }
                else ReportVersion++;
                data.Report.Span[last>>5]&=~(1u<<(last&31));
                data.OwnerWrites.Span[last>>5]&=~(1u<<(last&31));
                Knowledge[last>>5]&=~(1u<<(last&31));
                Mark(data.Building.Span,last,false);
                packed[last]=null;
            }

            internal void Store(int i,in ValuesRow seed)
            {
                Knowledge[i>>5]&=~(1u<<(i&31));
                data.X.Span[i]=seed.X; data.Y.Span[i]=seed.Y; data.Heading.Span[i]=seed.Heading; data.Maximum.Span[i]=seed.Maximum;
                data.Damage.Span[i]=seed.Damage; data.Speed.Span[i]=seed.Speed; data.Range.Span[i]=seed.Range;
                data.Period.Span[i]=seed.Period; data.Health.Span[i]=seed.Health; data.Pending.Span[i]=seed.Pending;
                data.Cooldown.Span[i]=seed.Cooldown; data.TargetX.Span[i]=seed.TargetX; data.TargetY.Span[i]=seed.TargetY;
                data.FiringAt.Span[i]=seed.FiringAt; data.Retry.Span[i]=seed.Retry; data.Stalled.Span[i]=seed.Stalled;
                data.AvoidId.Span[i]=seed.AvoidId; data.Turn.Span[i]=seed.Turn; data.AttackId.Span[i]=seed.AttackId;
                data.PursueAt.Span[i]=seed.PursueAt; data.NodeId.Span[i]=seed.NodeId; data.Cargo.Span[i]=seed.Cargo;
                data.CargoKind.Span[i]=seed.CargoKind; data.BuildTicks.Span[i]=seed.BuildTicks;
                data.QueueTicks.Span[i]=seed.QueueTicks; data.WorkTicks.Span[i]=seed.WorkTicks;
                data.LoadNode.Span[i]=seed.LoadNode; data.Slot.Span[i]=seed.Slot; data.Receiver.Span[i]=seed.Receiver;
                data.ServiceAt.Span[i]=seed.ServiceAt; data.GatherLoad.Span[i]=seed.GatherLoad; data.FaceX.Span[i]=seed.FaceX;
                data.FaceY.Span[i]=seed.FaceY; data.EscortId.Span[i]=seed.EscortId; data.State.Span[i]=seed.State;
                MarkBuilding(i,seed.State);
                // Appends always enter at the last rank, including reattachment.
                Mark(data.Escort.Span,i,seed.EscortId!=0);
            }

            internal void Read(int i,out ValuesRow seed)
            {
                seed.X=data.X.Span[i]; seed.Y=data.Y.Span[i]; seed.Heading=data.Heading.Span[i]; seed.Maximum=data.Maximum.Span[i];
                seed.Damage=data.Damage.Span[i]; seed.Speed=data.Speed.Span[i]; seed.Range=data.Range.Span[i];
                seed.Period=data.Period.Span[i]; seed.Health=data.Health.Span[i]; seed.Pending=data.Pending.Span[i];
                seed.Cooldown=data.Cooldown.Span[i]; seed.TargetX=data.TargetX.Span[i]; seed.TargetY=data.TargetY.Span[i];
                seed.FiringAt=data.FiringAt.Span[i]; seed.Retry=data.Retry.Span[i]; seed.Stalled=data.Stalled.Span[i];
                seed.AvoidId=data.AvoidId.Span[i]; seed.Turn=data.Turn.Span[i]; seed.AttackId=data.AttackId.Span[i];
                seed.PursueAt=data.PursueAt.Span[i]; seed.NodeId=data.NodeId.Span[i]; seed.Cargo=data.Cargo.Span[i];
                seed.CargoKind=data.CargoKind.Span[i]; seed.BuildTicks=data.BuildTicks.Span[i];
                seed.QueueTicks=data.QueueTicks.Span[i]; seed.WorkTicks=data.WorkTicks.Span[i];
                seed.LoadNode=data.LoadNode.Span[i]; seed.Slot=data.Slot.Span[i]; seed.Receiver=data.Receiver.Span[i];
                seed.ServiceAt=data.ServiceAt.Span[i]; seed.GatherLoad=data.GatherLoad.Span[i]; seed.FaceX=data.FaceX.Span[i];
                seed.FaceY=data.FaceY.Span[i]; seed.EscortId=data.EscortId.Span[i]; seed.State=data.State.Span[i];
            }

            internal void Move(int from,int to)
            {
                uint dirty=(Knowledge[from>>5]>>(from&31))&1u;
                ref uint word=ref Knowledge[to>>5];
                if(dirty!=0 && word==0) knowledgeGroups.Touch(to>>5);
                word=(word&~(1u<<(to&31)))|(dirty<<(to&31));
                data.X.Span[to]=data.X.Span[from]; data.Y.Span[to]=data.Y.Span[from]; data.Heading.Span[to]=data.Heading.Span[from];
                data.Maximum.Span[to]=data.Maximum.Span[from]; data.Damage.Span[to]=data.Damage.Span[from]; data.Speed.Span[to]=data.Speed.Span[from];
                data.Range.Span[to]=data.Range.Span[from]; data.Period.Span[to]=data.Period.Span[from]; data.Health.Span[to]=data.Health.Span[from];
                data.Pending.Span[to]=data.Pending.Span[from]; data.Cooldown.Span[to]=data.Cooldown.Span[from]; data.TargetX.Span[to]=data.TargetX.Span[from];
                data.TargetY.Span[to]=data.TargetY.Span[from]; data.FiringAt.Span[to]=data.FiringAt.Span[from]; data.Retry.Span[to]=data.Retry.Span[from];
                data.Stalled.Span[to]=data.Stalled.Span[from]; data.AvoidId.Span[to]=data.AvoidId.Span[from]; data.Turn.Span[to]=data.Turn.Span[from];
                data.AttackId.Span[to]=data.AttackId.Span[from]; data.PursueAt.Span[to]=data.PursueAt.Span[from]; data.NodeId.Span[to]=data.NodeId.Span[from];
                data.Cargo.Span[to]=data.Cargo.Span[from]; data.CargoKind.Span[to]=data.CargoKind.Span[from];
                data.BuildTicks.Span[to]=data.BuildTicks.Span[from]; data.QueueTicks.Span[to]=data.QueueTicks.Span[from];
                data.WorkTicks.Span[to]=data.WorkTicks.Span[from]; data.LoadNode.Span[to]=data.LoadNode.Span[from]; data.Slot.Span[to]=data.Slot.Span[from];
                data.Receiver.Span[to]=data.Receiver.Span[from]; data.ServiceAt.Span[to]=data.ServiceAt.Span[from];
                data.GatherLoad.Span[to]=data.GatherLoad.Span[from]; data.FaceX.Span[to]=data.FaceX.Span[from]; data.FaceY.Span[to]=data.FaceY.Span[from];
                data.EscortId.Span[to]=data.EscortId.Span[from]; data.State.Span[to]=data.State.Span[from];
                MarkBuilding(to,data.State.Span[to]);
            }
        }
    }
}
