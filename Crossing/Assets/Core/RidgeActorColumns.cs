#nullable enable
using System;
using System.Runtime.CompilerServices;

namespace Crossing
{
    public sealed partial class Duel
    {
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
            internal ValuesRow Values;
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

            internal ValuesRow ArchiveRow()
            {
                if(columns==null) return Parked.Values;
                columns.Read(Row,out var row);
                return row;
            }

            internal void RestoreRow(in ValuesRow values) => Parked.Values=values;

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
                    parked=new ParkedActor();
                    columns!.Read(Row,out parked.Values);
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

            private Unit?[] slots=Array.Empty<Unit?>(), packed=Array.Empty<Unit?>();
            private int[] free=Array.Empty<int>();
            // order maps gameplay rank to packed storage. rank maps back,
            // so filling a hole only changes one other actor's row.
            private int[] order=Array.Empty<int>(), rank=Array.Empty<int>();
            private int firstFree=-1, count;
            private ulong issued;
            internal ulong PositionVersion, VitalVersion;
            internal int Count => count;
            internal Unit At(int row) => packed[row]!;
            internal int RosterRow(int index) => (uint)index<(uint)count ? order[index] :
                throw new ArgumentOutOfRangeException(nameof(index));

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private int Live(Unit actor)
            {
                if(actor.Key.Owner!=this) throw new InvalidOperationException("Wrong actor owner.");
                return actor.Row;
            }

            private double[] _X=Array.Empty<double>(), _Y=Array.Empty<double>();
            private int[] _Heading=Array.Empty<int>(), _Maximum=Array.Empty<int>(), _Damage=Array.Empty<int>();
            private int[] _Speed=Array.Empty<int>(), _Range=Array.Empty<int>(), _Period=Array.Empty<int>();
            private int[] _Health=Array.Empty<int>(), _Pending=Array.Empty<int>(), _Cooldown=Array.Empty<int>();
            private int[] _TargetX=Array.Empty<int>(), _TargetY=Array.Empty<int>(), _FiringAt=Array.Empty<int>();
            private int[] _Retry=Array.Empty<int>(), _Stalled=Array.Empty<int>(), _AvoidId=Array.Empty<int>();
            private int[] _Turn=Array.Empty<int>(), _AttackId=Array.Empty<int>(), _PursueAt=Array.Empty<int>();
            private int[] _NodeId=Array.Empty<int>(), _Cargo=Array.Empty<int>(), _CargoKind=Array.Empty<int>();
            private int[] _BuildTicks=Array.Empty<int>(), _QueueTicks=Array.Empty<int>(), _WorkTicks=Array.Empty<int>();
            private int[] _LoadNode=Array.Empty<int>(), _Slot=Array.Empty<int>(), _Receiver=Array.Empty<int>();
            private int[] _ServiceAt=Array.Empty<int>(), _GatherLoad=Array.Empty<int>(), _FaceX=Array.Empty<int>();
            private int[] _FaceY=Array.Empty<int>(), _EscortId=Array.Empty<int>();
            private Work[] _State=Array.Empty<Work>();

            internal ReadOnlySpan<double> X => _X.AsSpan(0,count);
            internal void SetX(Unit actor,double value)
            {
                ref var current=ref _X[Live(actor)];
                if(current!=value)
                {
                    PositionVersion++;
                    if(actor.Emitting) owner.SignalMoved(actor);
                }
                current=value;
            }
            internal ReadOnlySpan<double> Y => _Y.AsSpan(0,count);
            internal void SetY(Unit actor,double value)
            {
                ref var current=ref _Y[Live(actor)];
                if(current!=value)
                {
                    PositionVersion++;
                    if(actor.Emitting) owner.SignalMoved(actor);
                }
                current=value;
            }
            internal ReadOnlySpan<int> Heading => _Heading.AsSpan(0,count);
            internal void SetHeading(Unit actor,int value) => _Heading[Live(actor)]=value;
            internal ReadOnlySpan<int> Maximum => _Maximum.AsSpan(0,count);
            internal void SetMaximum(Unit actor,int value) => _Maximum[Live(actor)]=value;
            internal ReadOnlySpan<int> Damage => _Damage.AsSpan(0,count);
            internal void SetDamage(Unit actor,int value) => _Damage[Live(actor)]=value;
            internal ReadOnlySpan<int> Speed => _Speed.AsSpan(0,count);
            internal void SetSpeed(Unit actor,int value) => _Speed[Live(actor)]=value;
            internal ReadOnlySpan<int> Range => _Range.AsSpan(0,count);
            internal void SetRange(Unit actor,int value) => _Range[Live(actor)]=value;
            internal ReadOnlySpan<int> Period => _Period.AsSpan(0,count);
            internal void SetPeriod(Unit actor,int value) => _Period[Live(actor)]=value;
            internal ReadOnlySpan<int> Health => _Health.AsSpan(0,count);
            internal void SetHealth(Unit actor,int value)
            {
                ref var current=ref _Health[Live(actor)];
                if(current!=value) VitalVersion++;
                current=value;
            }
            internal ReadOnlySpan<int> Pending => _Pending.AsSpan(0,count);
            internal void SetPending(Unit actor,int value) => _Pending[Live(actor)]=value;
            internal ReadOnlySpan<int> Cooldown => _Cooldown.AsSpan(0,count);
            internal void SetCooldown(Unit actor,int value) => _Cooldown[Live(actor)]=value;
            internal ReadOnlySpan<int> TargetX => _TargetX.AsSpan(0,count);
            internal void SetTargetX(Unit actor,int value) => _TargetX[Live(actor)]=value;
            internal ReadOnlySpan<int> TargetY => _TargetY.AsSpan(0,count);
            internal void SetTargetY(Unit actor,int value) => _TargetY[Live(actor)]=value;
            internal ReadOnlySpan<int> FiringAt => _FiringAt.AsSpan(0,count);
            internal void SetFiringAt(Unit actor,int value) => _FiringAt[Live(actor)]=value;
            internal ReadOnlySpan<int> Retry => _Retry.AsSpan(0,count);
            internal void SetRetry(Unit actor,int value) => _Retry[Live(actor)]=value;
            internal ReadOnlySpan<int> Stalled => _Stalled.AsSpan(0,count);
            internal void SetStalled(Unit actor,int value) => _Stalled[Live(actor)]=value;
            internal ReadOnlySpan<int> AvoidId => _AvoidId.AsSpan(0,count);
            internal void SetAvoidId(Unit actor,int value) => _AvoidId[Live(actor)]=value;
            internal ReadOnlySpan<int> Turn => _Turn.AsSpan(0,count);
            internal void SetTurn(Unit actor,int value) => _Turn[Live(actor)]=value;
            internal ReadOnlySpan<int> AttackId => _AttackId.AsSpan(0,count);
            internal void SetAttackId(Unit actor,int value) => _AttackId[Live(actor)]=value;
            internal ReadOnlySpan<int> PursueAt => _PursueAt.AsSpan(0,count);
            internal void SetPursueAt(Unit actor,int value) => _PursueAt[Live(actor)]=value;
            internal ReadOnlySpan<int> NodeId => _NodeId.AsSpan(0,count);
            internal void SetNodeId(Unit actor,int value) => _NodeId[Live(actor)]=value;
            internal ReadOnlySpan<int> Cargo => _Cargo.AsSpan(0,count);
            internal void SetCargo(Unit actor,int value) => _Cargo[Live(actor)]=value;
            internal ReadOnlySpan<int> CargoKind => _CargoKind.AsSpan(0,count);
            internal void SetCargoKind(Unit actor,int value) => _CargoKind[Live(actor)]=value;
            internal ReadOnlySpan<int> BuildTicks => _BuildTicks.AsSpan(0,count);
            internal void SetBuildTicks(Unit actor,int value)
            {
                ref var current=ref _BuildTicks[Live(actor)];
                if(current!=value) VitalVersion++;
                current=value;
            }
            internal ReadOnlySpan<int> QueueTicks => _QueueTicks.AsSpan(0,count);
            internal void SetQueueTicks(Unit actor,int value) => _QueueTicks[Live(actor)]=value;
            internal ReadOnlySpan<int> WorkTicks => _WorkTicks.AsSpan(0,count);
            internal void SetWorkTicks(Unit actor,int value) => _WorkTicks[Live(actor)]=value;
            internal ReadOnlySpan<int> LoadNode => _LoadNode.AsSpan(0,count);
            internal void SetLoadNode(Unit actor,int value) => _LoadNode[Live(actor)]=value;
            internal ReadOnlySpan<int> Slot => _Slot.AsSpan(0,count);
            internal void SetSlot(Unit actor,int value) => _Slot[Live(actor)]=value;
            internal ReadOnlySpan<int> Receiver => _Receiver.AsSpan(0,count);
            internal void SetReceiver(Unit actor,int value) => _Receiver[Live(actor)]=value;
            internal ReadOnlySpan<int> ServiceAt => _ServiceAt.AsSpan(0,count);
            internal void SetServiceAt(Unit actor,int value) => _ServiceAt[Live(actor)]=value;
            internal ReadOnlySpan<int> GatherLoad => _GatherLoad.AsSpan(0,count);
            internal void SetGatherLoad(Unit actor,int value) => _GatherLoad[Live(actor)]=value;
            internal ReadOnlySpan<int> FaceX => _FaceX.AsSpan(0,count);
            internal void SetFaceX(Unit actor,int value) => _FaceX[Live(actor)]=value;
            internal ReadOnlySpan<int> FaceY => _FaceY.AsSpan(0,count);
            internal void SetFaceY(Unit actor,int value) => _FaceY[Live(actor)]=value;
            internal ReadOnlySpan<int> EscortId => _EscortId.AsSpan(0,count);
            internal void SetEscortId(Unit actor,int value) => _EscortId[Live(actor)]=value;
            internal ReadOnlySpan<Work> State => _State.AsSpan(0,count);
            internal void SetState(Unit actor,Work value) => _State[Live(actor)]=value;

            internal void Reserve(int size)
            {
                if(size<=packed.Length) return;
                int n=Math.Max(size,packed.Length==0 ? ActorRoster.IndexFrom : checked(2*packed.Length));
                Array.Resize(ref packed,n);
                Array.Resize(ref slots,n);
                Array.Resize(ref free,n);
                Array.Resize(ref order,n);
                Array.Resize(ref rank,n);
                Array.Resize(ref _X,n);
                Array.Resize(ref _Y,n);
                Array.Resize(ref _Heading,n);
                Array.Resize(ref _Maximum,n);
                Array.Resize(ref _Damage,n);
                Array.Resize(ref _Speed,n);
                Array.Resize(ref _Range,n);
                Array.Resize(ref _Period,n);
                Array.Resize(ref _Health,n);
                Array.Resize(ref _Pending,n);
                Array.Resize(ref _Cooldown,n);
                Array.Resize(ref _TargetX,n);
                Array.Resize(ref _TargetY,n);
                Array.Resize(ref _FiringAt,n);
                Array.Resize(ref _Retry,n);
                Array.Resize(ref _Stalled,n);
                Array.Resize(ref _AvoidId,n);
                Array.Resize(ref _Turn,n);
                Array.Resize(ref _AttackId,n);
                Array.Resize(ref _PursueAt,n);
                Array.Resize(ref _NodeId,n);
                Array.Resize(ref _Cargo,n);
                Array.Resize(ref _CargoKind,n);
                Array.Resize(ref _BuildTicks,n);
                Array.Resize(ref _QueueTicks,n);
                Array.Resize(ref _WorkTicks,n);
                Array.Resize(ref _LoadNode,n);
                Array.Resize(ref _Slot,n);
                Array.Resize(ref _Receiver,n);
                Array.Resize(ref _ServiceAt,n);
                Array.Resize(ref _GatherLoad,n);
                Array.Resize(ref _FaceX,n);
                Array.Resize(ref _FaceY,n);
                Array.Resize(ref _EscortId,n);
                Array.Resize(ref _State,n);
            }

            internal void Add(Unit actor)
            {
                if(!actor.Detached) throw new InvalidOperationException("Actor already placed or retired.");
                Reserve(count+1);
                int slot=count;
                if(firstFree>=0)
                {
                    slot=firstFree;
                    firstFree=free[slot];
                }
                var key=new ActorKey(this,slot,checked(++issued));
                actor.Attach(key,count);
                rank[count]=order[count]=count;
                slots[slot]=packed[count++]=actor;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            internal Unit? Resolve(in ActorKey key)
            {
                if(key.Owner!=this || (uint)key.Slot>=(uint)slots.Length) return null;
                var actor=slots[key.Slot];
                return actor!=null && actor.Generation==key.Generation ? actor : null;
            }

            internal void Remove(Unit actor)
            {
                int index=rank[Live(actor)];
                Release(actor,true);
                for(int i=index;i<count;++i)
                {
                    int row=order[i+1];
                    order[i]=row;
                    rank[row]=i;
                }
            }

            internal int Compact(Predicate<Unit>? match)
            {
                int original=count,kept=0;
                for(int i=0;i<original;++i)
                {
                    int row=order[i];
                    var actor=packed[row]!;
                    if(match==null ? _Health[row]<=0 : match(actor))
                    {
                        Release(actor,match!=null);
                        continue;
                    }
                    if(i!=kept)
                    {
                        order[kept]=row;
                        rank[row]=kept;
                    }
                    kept++;
                }
                return original-kept;
            }

            internal void Clear()
            {
                while(count>0) Release(packed[count-1]!,true);
            }

            private void Release(Unit actor,bool retain)
            {
                var key=actor.Key;
                int row=actor.Row;
                if(Resolve(key)!=actor || packed[row]!=actor)
                    throw new InvalidOperationException("Stale actor removal.");
                actor.Leave(retain);
                slots[key.Slot]=null;
                free[key.Slot]=firstFree;
                firstFree=key.Slot;
                int last=--count;
                if(last!=row)
                {
                    var moved=packed[last]!;
                    rank[row]=rank[last];
                    order[rank[row]]=row;
                    moved.MoveLast(row);
                    packed[row]=moved;
                }
                packed[last]=null;
            }

            internal void Store(int i,in ValuesRow seed)
            {
                _X[i]=seed.X; _Y[i]=seed.Y; _Heading[i]=seed.Heading; _Maximum[i]=seed.Maximum;
                _Damage[i]=seed.Damage; _Speed[i]=seed.Speed; _Range[i]=seed.Range;
                _Period[i]=seed.Period; _Health[i]=seed.Health; _Pending[i]=seed.Pending;
                _Cooldown[i]=seed.Cooldown; _TargetX[i]=seed.TargetX; _TargetY[i]=seed.TargetY;
                _FiringAt[i]=seed.FiringAt; _Retry[i]=seed.Retry; _Stalled[i]=seed.Stalled;
                _AvoidId[i]=seed.AvoidId; _Turn[i]=seed.Turn; _AttackId[i]=seed.AttackId;
                _PursueAt[i]=seed.PursueAt; _NodeId[i]=seed.NodeId; _Cargo[i]=seed.Cargo;
                _CargoKind[i]=seed.CargoKind; _BuildTicks[i]=seed.BuildTicks;
                _QueueTicks[i]=seed.QueueTicks; _WorkTicks[i]=seed.WorkTicks;
                _LoadNode[i]=seed.LoadNode; _Slot[i]=seed.Slot; _Receiver[i]=seed.Receiver;
                _ServiceAt[i]=seed.ServiceAt; _GatherLoad[i]=seed.GatherLoad; _FaceX[i]=seed.FaceX;
                _FaceY[i]=seed.FaceY; _EscortId[i]=seed.EscortId; _State[i]=seed.State;
            }

            internal void Read(int i,out ValuesRow seed)
            {
                seed.X=_X[i]; seed.Y=_Y[i]; seed.Heading=_Heading[i]; seed.Maximum=_Maximum[i];
                seed.Damage=_Damage[i]; seed.Speed=_Speed[i]; seed.Range=_Range[i];
                seed.Period=_Period[i]; seed.Health=_Health[i]; seed.Pending=_Pending[i];
                seed.Cooldown=_Cooldown[i]; seed.TargetX=_TargetX[i]; seed.TargetY=_TargetY[i];
                seed.FiringAt=_FiringAt[i]; seed.Retry=_Retry[i]; seed.Stalled=_Stalled[i];
                seed.AvoidId=_AvoidId[i]; seed.Turn=_Turn[i]; seed.AttackId=_AttackId[i];
                seed.PursueAt=_PursueAt[i]; seed.NodeId=_NodeId[i]; seed.Cargo=_Cargo[i];
                seed.CargoKind=_CargoKind[i]; seed.BuildTicks=_BuildTicks[i];
                seed.QueueTicks=_QueueTicks[i]; seed.WorkTicks=_WorkTicks[i];
                seed.LoadNode=_LoadNode[i]; seed.Slot=_Slot[i]; seed.Receiver=_Receiver[i];
                seed.ServiceAt=_ServiceAt[i]; seed.GatherLoad=_GatherLoad[i]; seed.FaceX=_FaceX[i];
                seed.FaceY=_FaceY[i]; seed.EscortId=_EscortId[i]; seed.State=_State[i];
            }

            internal void Move(int from,int to)
            {
                _X[to]=_X[from]; _Y[to]=_Y[from]; _Heading[to]=_Heading[from];
                _Maximum[to]=_Maximum[from]; _Damage[to]=_Damage[from]; _Speed[to]=_Speed[from];
                _Range[to]=_Range[from]; _Period[to]=_Period[from]; _Health[to]=_Health[from];
                _Pending[to]=_Pending[from]; _Cooldown[to]=_Cooldown[from]; _TargetX[to]=_TargetX[from];
                _TargetY[to]=_TargetY[from]; _FiringAt[to]=_FiringAt[from]; _Retry[to]=_Retry[from];
                _Stalled[to]=_Stalled[from]; _AvoidId[to]=_AvoidId[from]; _Turn[to]=_Turn[from];
                _AttackId[to]=_AttackId[from]; _PursueAt[to]=_PursueAt[from]; _NodeId[to]=_NodeId[from];
                _Cargo[to]=_Cargo[from]; _CargoKind[to]=_CargoKind[from];
                _BuildTicks[to]=_BuildTicks[from]; _QueueTicks[to]=_QueueTicks[from];
                _WorkTicks[to]=_WorkTicks[from]; _LoadNode[to]=_LoadNode[from]; _Slot[to]=_Slot[from];
                _Receiver[to]=_Receiver[from]; _ServiceAt[to]=_ServiceAt[from];
                _GatherLoad[to]=_GatherLoad[from]; _FaceX[to]=_FaceX[from]; _FaceY[to]=_FaceY[from];
                _EscortId[to]=_EscortId[from]; _State[to]=_State[from];
            }
        }
    }
}
