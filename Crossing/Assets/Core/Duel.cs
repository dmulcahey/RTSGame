#nullable enable
using System;
using System.Collections.Generic;

namespace Crossing
{
    // Route validation walks both transient plans and actor-owned turns in
    // travel order. This value enumerator never exposes the writable storage.
    internal struct RouteSteps : IEnumerator<(int X,int Y)>
    {
        private Stack<(int X,int Y)>.Enumerator planned;
        private readonly bool temporary;
        private readonly (int X,int Y) goal;
        private readonly (int X,int Y)[]? turns;
        private int remaining;

        public static implicit operator RouteSteps(Stack<(int X,int Y)> path) =>
            new RouteSteps(path.GetEnumerator());
        private RouteSteps(Stack<(int X,int Y)>.Enumerator source)
        {
            this=default;
            temporary=true;
            planned=source;
        }
        internal RouteSteps((int X,int Y) goal,(int X,int Y)[]? turns,int count)
        {
            this=default;
            this.goal=goal;
            this.turns=turns;
            remaining=count;
        }
        public RouteSteps GetEnumerator()=>this;
        public bool MoveNext()=>temporary ? planned.MoveNext() : --remaining>=0;
        public (int X,int Y) Current=>temporary ? planned.Current : remaining==0 ? goal : turns![remaining-1];
        object System.Collections.IEnumerator.Current=>Current;
        public void Dispose() { if(temporary) planned.Dispose(); }
        void System.Collections.IEnumerator.Reset()=>throw new NotSupportedException();
    }

    public sealed partial class Duel
    {
        public const int Rate = 30;
        private readonly Arena map;
        public Arena Map => map;
        private readonly Side[] sides;
        private readonly int[] plans, stock, nextId;
        private readonly ActorRoster units;
        // The checkpoint and the private seat report both encode this as Int32.
        // Only zero (pending) or one (committed) can arise from deployment.
        internal static bool ValidDeploymentCommitment(int value) => value is 0 or 1;

        // Only active participant seats vote. Human and AI commitments count equally.
        public bool AllActiveSeatsReady
        {
            get
            {
                for(int seat=0;seat<SeatCount;seat++)
                    if(InPlay(seat) && plans[seat]==0) return false;
                return true;
            }
        }
        public int Tick { get; private set; }
        public int Winner { get; private set; } = -1;

        private bool SafeTrip(Unit actor,Unit.Route? path) => path!=null && path.SafeTrip(this,actor);

        private sealed partial class Unit
        {
            internal readonly int Id, Seat;
            internal int Service, SpanFarY;
            internal readonly Hull Kind;
            internal int BasisHealth, BasisMax, LastScaledHealth, LastScaledMax;
            // Travel and the archive retain continuous millimetres. Every
            // integer query reads the same centre, including between moves.
            internal int MapX => Round(X);
            internal int MapY => Round(Y);
            internal int SalvageBasis;
            internal bool AimWorks;
            private bool Jamming;
            internal bool Emitting => Jamming;
            // Only deployment changes a scout's own sensor. Paths, orders
            // and emission still invalidate the broader disclosure index.
            internal void ScanChanged(bool deploymentChanged=false)
            {
                if(Kind!=Hull.Scout || Row<0 || columns==null) return;
                if(deploymentChanged) columns.DeploymentVersion++;
                columns.DirtyKnowledge(Row);
            }
            // Archive rows are restored before joining the active roster.
            internal int EngineTick;
            internal void TransferSignal(MatchStream stream,Duel game)
            {
                stream.Field(ref Jamming);
                bool shifted=stream.Flag(game.Tick>0 && EngineTick==game.Tick);
                MatchStream.Check(!shifted || game.Tick>0 && RidgeStats.Mobile(Kind) && !RidgeStats.Marine(Kind),"Invalid engine activity.");
                if(stream.Reading && shifted) game.RecordEngine(this);
            }
            internal void SetJamming(ActorRoster roster,bool on)
            {
                if(Jamming==on) return;
                Jamming=on;
                ReportChanged();
                ScanChanged();
                roster.SignalChanged(this);
            }
            internal int DeliveryX, DeliveryY;
            internal RidgeConfig? RepairTerms;
            internal bool Returning;
            internal int CheckAt, PostX, PostY;
            internal RidgeConfig? SiteTerms;
            internal int SpanSite, SpanLimit, SpanEnd=-1;

            // A live actor has a single cold row. The archive edits a value
            // copy before attachment. No writable field reference survives a
            // publication, even inside field-operation helpers.
            internal struct ReportValues
            {
                internal int Veteran, PlannedHeading;
                internal byte GridMode;
                internal RidgeStudy Lab;
                internal OrderFlags Flags;
                internal PendingOrders? Orders;
                internal FieldDetail Detail;
                internal Route? Path;
                internal int Pad, WreckId, Scrap, Rounds, AmmoPack, ResupplyId, AimSite;
                internal bool Capturing;
                internal Quarters? Room;
                internal int RallyX, RallyY, Escrow, RareEscrow, Foundation, ConstructionTicks, PlannedX, PlannedY;
                internal Hull PlannedKind;
                internal int RepairId;
                internal bool HasRally, DropOnly;
                internal FirePolicy Fire;
                internal Duty Duty;
                internal Standby Standby;
                internal Hull Product;
                internal int Maintain, RallyNode;
                internal RidgeConfig? Stats;
                internal bool RouteHeld;
                internal int Span, DeployTicks;
                internal CrewRecord? Crew;
            }
            private ReportValues report=new ReportValues
                {Pad=-1,AimSite=-1,Foundation=-1,RepairId=-1,RallyNode=-1,Span=-1};
            internal ReportValues ArchiveReport() => report;
            internal void RestoreReport(in ReportValues value)
            {
                if(!Detached) throw new InvalidOperationException("Cold restore requires a detached actor.");
                if(value.Path!=null && !value.Path.OwnedBy(this))
                    throw new InvalidOperationException("Foreign actor route.");
                CheckOrders(value.Orders);
                report=value;
            }
            private void ReportChanged() => columns?.DirtyReport(Row);
            private bool SetReport<T>(ref T field,T value)
            {
                if(EqualityComparer<T>.Default.Equals(field,value)) return false;
                field=value;
                ReportChanged();
                return true;
            }

            private void SetIntent<T>(ref T field,T value)
            {
                if(SetReport(ref field,value)) columns?.IntentChanged(this);
            }
            internal int Veteran { get => report.Veteran; set => SetReport(ref report.Veteran,value); }
            internal int PlannedHeading { get => report.PlannedHeading; set => SetReport(ref report.PlannedHeading,value); }
            internal byte GridMode { get => report.GridMode; set => SetReport(ref report.GridMode,value); }
            internal RidgeStudy Lab { get => report.Lab; set { report.Lab=value; ReportChanged(); } }
            internal OrderFlags Flags { get => report.Flags; set => SetIntent(ref report.Flags,value); }
            private void CheckOrders(PendingOrders? value)
            {
                if(value!=null && !value.OwnedBy(this))
                    throw new InvalidOperationException("Foreign actor orders.");
            }
            internal PendingOrders? Orders
            {
                get => report.Orders;
                set { CheckOrders(value); SetIntent(ref report.Orders,value); }
            }

            // A retained queue can change without replacing the property.
            // Only this actor can attach it. A detached edit is private
            // until the setter publishes that queue as the current one.
            internal sealed class PendingOrders
            {
                private readonly Unit actor;
                private readonly Queue<Directive> items=new();
                // A token proves that only removals from the head have
                // occurred. It carries no data and cannot pin a report.
                private Contact.InspectionRows<Directive>.Sequence? sequence;
                internal Contact.InspectionRows<Directive>.Sequence? Version => sequence;
                internal Contact.InspectionRows<Directive>.Sequence Mark() => sequence??=new();
                internal PendingOrders(Unit actor) => this.actor=actor;
                internal bool OwnedBy(Unit owner) => actor==owner;
                internal int Count => items.Count;
                internal Directive Peek() => items.Peek();
                public Queue<Directive>.Enumerator GetEnumerator() => items.GetEnumerator();
                internal Directive[] ToArray() => items.ToArray();

                private void Changed()
                {
                    if(actor.Orders!=this) return;
                    actor.ReportChanged();
                    actor.columns?.IntentChanged(actor);
                }
                internal void Enqueue(Directive order)
                {
                    items.Enqueue(order);
                    sequence=null;
                    Changed();
                }
                internal Directive Dequeue()
                {
                    var order=items.Dequeue();
                    if(items.Count==0) sequence=null;
                    Changed();
                    return order;
                }
                internal void Clear()
                {
                    if(items.Count==0) return;
                    items.Clear();
                    sequence=null;
                    Changed();
                }

                // The codec alone borrows the backing queue. Reading
                // creates a detached replacement before any validation.
                internal static void Transfer(MatchStream stream,Unit actor,ref ReportValues row)
                {
                    if(!stream.Flag(row.Orders!=null)) { row.Orders=null; return; }
                    var orders=stream.Reading ? new PendingOrders(actor) : row.Orders!;
                    TransferQueue(stream,actor,orders);
                    row.Orders=orders;
                }

                // Only a present queue needs a validation closure. Capturing
                // Transfer's parameters allocates even on its early return.
                private static void TransferQueue(MatchStream stream,Unit actor,PendingOrders orders)
                {
                    stream.Pending(orders.items,order=>
                    {
                        var d=stream.Order(order);
                        MatchStream.Check(DirectiveCodec.Queued(d,actor.Id),"Invalid pending actor order.");
                        return d;
                    },RidgeStats.Mobile(actor.Kind) ? DirectiveCodec.QueueLimit : 0);
                }
            }

            internal FieldDetail Detail
            {
                get => report.Detail;
                set
                {
                    bool deploymentChanged=report.Detail.Deployed!=value.Deployed;
                    report.Detail=value;
                    ReportChanged();
                    ScanChanged(deploymentChanged);
                }
            }
            // An empty route lets a stationary scout hide and detect
            // other scouts. Neither a retained plan nor the
            // archive's cold row can hand out a writable stack.
            internal Route? Path => report.Path;
            private void RouteChanged()
            {
                if(Kind!=Hull.Scout) return;
                ScanChanged();
                ReportChanged();
            }
            internal void SetPath(Stack<(int X,int Y)>? plan)
            {
                if(plan==null)
                {
                    report.Path=null;
                    RouteChanged();
                }
                else (report.Path??=new Route(this)).Replace(plan);
            }
            internal void SetPreparedPath(ReadOnlySpan<(int X,int Y)> plan) =>
                (report.Path??=new Route(this)).Replace(plan);

            // The destination is inline. Further waypoints are packed in
            // reverse travel order, so consuming a turn only decrements count.
            internal sealed class Route : IEnumerable<(int X,int Y)>
            {
                private readonly Unit actor;
                private (int X,int Y) goal;
                private (int X,int Y)[]? turns;
                private int count;
                internal Route(Unit actor) => this.actor=actor;

                internal static void Transfer(MatchStream stream,Unit actor,ref ReportValues row)
                {
                    var route=row.Path;
                    if(!stream.Flag(route!=null)) { row.Path=null; return; }
                    int n=stream.Count(route?.Count ?? 0);
                    if(stream.Reading)
                    {
                        route=new Route(actor);
                        route.Reserve(n);
                        for(int i=n-1;i>=0;i--) route.Put(i,stream.Point(default));
                        route.count=n;
                        row.Path=route;
                    }
                    else foreach(var point in route!) stream.Point(point);
                }

                internal bool OwnedBy(Unit owner) => actor==owner;
                private void Changed()
                {
                    if(actor.Path==this) actor.RouteChanged();
                }
                internal int Count => count;
                internal (int X,int Y) Peek() => count>1 ? turns![count-2] : count==1 ? goal :
                    throw new InvalidOperationException("Empty route.");
                public RouteSteps GetEnumerator() => new RouteSteps(goal,turns,count);
                IEnumerator<(int X,int Y)> IEnumerable<(int X,int Y)>.GetEnumerator() => GetEnumerator();
                System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
                internal (int X,int Y)[] ToArray()
                {
                    var result=new (int,int)[count];
                    int n=0;
                    foreach(var step in this) result[n++]=step;
                    return result;
                }
                internal bool SafeTrip(Duel game,Unit mover) =>
                    game.SafeTrip(mover,GetEnumerator(),mover.MapX,mover.MapY);
                internal bool SafeNorth(in FrontierCampus.Survey survey) =>
                    survey.Safe(actor.Speed,actor.X,actor.Y,GetEnumerator());

                private void Reserve(int length)
                {
                    if(length>1 && (turns==null || turns.Length<length-1))
                        turns=new (int,int)[length-1];
                }
                private void Put(int index,(int X,int Y) point)
                {
                    if(index==0) goal=point;
                    else turns![index-1]=point;
                }
                internal void Replace(Stack<(int X,int Y)> plan)
                {
                    Reserve(plan.Count);
                    int i=plan.Count;
                    foreach(var point in plan) Put(--i,point);
                    count=plan.Count;
                    Changed();
                }
                internal void Replace(ReadOnlySpan<(int X,int Y)> plan)
                {
                    Reserve(plan.Length);
                    for(int i=0;i<plan.Length;i++) Put(plan.Length-1-i,plan[i]);
                    count=plan.Length;
                    Changed();
                }
                internal void Push((int X,int Y) point)
                {
                    if(count>0 && (turns==null || turns.Length<count)) Array.Resize(ref turns,count);
                    Put(count++,point);
                    if(count==1) Changed();
                }
                internal void Pop()
                {
                    if(count==0) throw new InvalidOperationException("Empty route.");
                    if(--count==0) Changed();
                }
                internal void Clear()
                {
                    if(count==0) return;
                    count=0;
                    Changed();
                }
            }
            internal int Pad { get => report.Pad; set => SetReport(ref report.Pad,value); }
            internal int WreckId { get => report.WreckId; set => SetReport(ref report.WreckId,value); }
            internal int Scrap { get => report.Scrap; set => SetReport(ref report.Scrap,value); }
            internal int Rounds { get => report.Rounds; set => SetReport(ref report.Rounds,value); }
            internal int AmmoPack { get => report.AmmoPack; set => SetReport(ref report.AmmoPack,value); }
            private void SetServiceClaim(ref int field,int value)
            {
                if(field==value) return;
                field=value;
                ReportChanged();
                columns?.ClaimChanged(this);
            }
            internal int ResupplyId { get => report.ResupplyId; set => SetServiceClaim(ref report.ResupplyId,value); }
            internal int AimSite
            {
                get => report.AimSite;
                set
                {
                    bool changed=(report.AimSite<0)!=(value<0);
                    SetReport(ref report.AimSite,value);
                    if(changed) columns?.FieldChanged(this,spans:false);
                }
            }
            internal bool Capturing { get => report.Capturing; set => SetReport(ref report.Capturing,value); }
            internal Quarters? Room { get => report.Room; set => SetReport(ref report.Room,value); }
            internal int RallyX { get => report.RallyX; set => SetReport(ref report.RallyX,value); }
            internal int RallyY { get => report.RallyY; set => SetReport(ref report.RallyY,value); }
            internal int Escrow { get => report.Escrow; set => SetReport(ref report.Escrow,value); }
            internal int RareEscrow { get => report.RareEscrow; set => SetReport(ref report.RareEscrow,value); }
            internal int Foundation { get => report.Foundation; set => SetReport(ref report.Foundation,value); }
            internal int ConstructionTicks { get => report.ConstructionTicks; set => SetReport(ref report.ConstructionTicks,value); }
            internal int PlannedX { get => report.PlannedX; set => SetReport(ref report.PlannedX,value); }
            internal int PlannedY { get => report.PlannedY; set => SetReport(ref report.PlannedY,value); }
            internal Hull PlannedKind { get => report.PlannedKind; set => SetReport(ref report.PlannedKind,value); }
            internal int RepairId { get => report.RepairId; set => SetServiceClaim(ref report.RepairId,value); }
            internal bool HasRally { get => report.HasRally; set => SetReport(ref report.HasRally,value); }
            internal bool DropOnly { get => report.DropOnly; set => SetReport(ref report.DropOnly,value); }
            internal FirePolicy Fire { get => report.Fire; set => SetReport(ref report.Fire,value); }
            internal Duty Duty { get => report.Duty; set => SetReport(ref report.Duty,value); }
            internal Standby Standby { get => report.Standby; set => SetReport(ref report.Standby,value); }
            internal Hull Product { get => report.Product; set => SetReport(ref report.Product,value); }
            internal int Maintain { get => report.Maintain; set => SetReport(ref report.Maintain,value); }
            internal int RallyNode { get => report.RallyNode; set => SetReport(ref report.RallyNode,value); }
            internal RidgeConfig? Stats { get => report.Stats; set { if(report.Stats!=value) { report.Stats=value; ReportChanged(); } } }
            internal bool RouteHeld { get => report.RouteHeld; set => SetIntent(ref report.RouteHeld,value); }
            internal int Span
            {
                get => report.Span;
                set
                {
                    bool changed=(report.Span<0)!=(value<0);
                    SetReport(ref report.Span,value);
                    if(changed) columns?.FieldChanged(this,spans:true);
                }
            }
            internal int DeployTicks { get => report.DeployTicks; set => SetReport(ref report.DeployTicks,value); }
            internal CrewRecord? Crew { get => report.Crew; set => SetReport(ref report.Crew,value); }

            // Partial field operations must write through to the same
            // actor even when a nested operation replaces the entire detail.
            internal FieldOp FieldMode { get => report.Detail.Mode; set => SetReport(ref report.Detail.Mode,value); }
            internal int FieldTarget { get => report.Detail.Target; set => SetReport(ref report.Detail.Target,value); }
            internal int FieldLeft { get => report.Detail.Left; set => SetReport(ref report.Detail.Left,value); }
            internal int FieldTotal { get => report.Detail.Total; set => SetReport(ref report.Detail.Total,value); }
            internal int FieldCharge { get => report.Detail.Charge; set => SetReport(ref report.Detail.Charge,value); }
            internal int FieldPartner { get => report.Detail.Partner; set => SetReport(ref report.Detail.Partner,value); }
            internal int FieldLoad { get => report.Detail.Load; set => SetReport(ref report.Detail.Load,value); }
            internal int FieldOriginX { get => report.Detail.OriginX; set => SetReport(ref report.Detail.OriginX,value); }
            internal int FieldOriginY { get => report.Detail.OriginY; set => SetReport(ref report.Detail.OriginY,value); }
            internal int FieldDestination { get => report.Detail.Destination; set => SetReport(ref report.Detail.Destination,value); }
            internal int FieldHealth { get => report.Detail.Health; set => SetReport(ref report.Detail.Health,value); }
            internal int FieldMaximum { get => report.Detail.Maximum; set => SetReport(ref report.Detail.Maximum,value); }
            internal Hull FieldPayload { get => report.Detail.Payload; set => SetReport(ref report.Detail.Payload,value); }
            internal bool FieldDeployed
            {
                get => report.Detail.Deployed;
                set
                {
                    if(report.Detail.Deployed==value) return;
                    report.Detail.Deployed=value;
                    ReportChanged();
                    ScanChanged(deploymentChanged:true);
                }
            }
            internal bool FieldFitted { get => report.Detail.Fitted; set => SetReport(ref report.Detail.Fitted,value); }
            internal bool FieldOffline { get => report.Detail.Offline; set => SetReport(ref report.Detail.Offline,value); }
            internal bool FieldReturning { get => report.Detail.Returning; set => SetReport(ref report.Detail.Returning,value); }
            internal int FieldSurveyX { get => report.Detail.SurveyX; set => SetReport(ref report.Detail.SurveyX,value); }
            internal int FieldSurveyY { get => report.Detail.SurveyY; set => SetReport(ref report.Detail.SurveyY,value); }

            // Only active training tickets need rechecking for mutable
            // donor/return facts. An empty queue cannot be modified through
            // a retained queue reference without notifying the writer.
            private readonly Queue<TrainingOrder> training=new Queue<TrainingOrder>();
            internal Tickets Training => new Tickets(this);
            internal readonly struct Tickets
            {
                private readonly Unit actor;
                internal Tickets(Unit actor) => this.actor=actor;
                internal int Count => actor.training.Count;
                internal TrainingOrder Peek() => actor.training.Peek();
                public Queue<TrainingOrder>.Enumerator GetEnumerator() => actor.training.GetEnumerator();
                internal void Enqueue(TrainingOrder order)
                {
                    actor.training.Enqueue(order);
                    actor.ReportChanged();
                }
                internal TrainingOrder Dequeue()
                {
                    var order=actor.training.Dequeue();
                    actor.ReportChanged();
                    return order;
                }
                internal void Transfer(MatchStream stream,Func<TrainingOrder,TrainingOrder> ticket,int limit)
                {
                    if(stream.Reading && !actor.Detached) throw new InvalidOperationException("Live training restore.");
                    stream.Queue(actor.training,ticket,limit);
                }
            }

            internal Unit(int id, int seat, Hull kind, int x, int y, Side side, ParkedActor? seed=null)
            {
                parked=seed ?? new ParkedActor();
                parked.Values=default;
                FiringAt=AttackId=NodeId=LoadNode=Slot=Receiver=-1;
                Id = id;
                Seat = seat;
                Kind = kind;
                X = TargetX = x;
                Y = TargetY = y;
                Maximum = RidgeStats.Hits(kind);
                Range = RidgeStats.Range(kind);
                Damage = RidgeStats.Damage(kind);
                Period = RidgeStats.Period(kind);
                Speed = RidgeConfig.Standard.Speed(kind, side);
                Health = Maximum;
            }
        }

        private readonly RidgeMap layout;
        public RidgeScaleSnapshot Scale => layout.Scale;
        private bool deploymentConflict;
        private readonly int[] homePads, discovered;
        public RidgeDeployment? Deployment { get; }

        // Startup only. At 30 Hz the playtest envelope spans 2–8 metres
        // per tick in half-metre steps. Live Tune cannot change a flight.
        public static readonly RidgeSetting GuardProjectileSpeed = new RidgeSetting(
            "Combat","guardProjectileSpeed","Guard projectile speed",120000,60000,240000,15000," mm/s",live:false);
        public int GuardSpeedMmPerSecond { get; }
        internal int BoardVersion => RidgeMap.Version;

        internal static bool TransitMounts(RidgeScaleSnapshot scale) =>
            RidgeMountGeometry.TryPatrol(scale,Side.Custodians,out _) &&
            RidgeMountGeometry.TryPatrol(scale,Side.FarShore,out _);

        public Duel(RidgeDeployment deployment,int? guardProjectileSpeed=null)
            : this(Arena.Ridge,default,default,deployment?.Config,false,null,0,true,
                deployment ?? throw new ArgumentNullException(nameof(deployment)),guardProjectileSpeed) { }

        public Duel(Arena map, Side first, Side second, RidgeConfig? config = null, bool solo = false,
            RidgeMap? survey = null, int deployments = 0, bool freePlacement = true, int? guardProjectileSpeed = null)
            : this(map,first,second,config,solo,survey,deployments,freePlacement,null,guardProjectileSpeed) { }

        private Duel(Arena map,Side first,Side second,RidgeConfig? config,bool solo,
            RidgeMap? survey,int deployments,bool freePlacement,RidgeDeployment? deployment,int? guardProjectileSpeed,bool restoring=false)
        {
            if (map != Arena.Ridge) throw new ArgumentOutOfRangeException(nameof(map));
            this.map=map;
            if(deployment==null)
            {
                if((byte)second>1) throw new ArgumentOutOfRangeException(nameof(second));
                // Only the paired game assigns the complementary faction.
                Participants=RidgeRoster.Pair(first,RidgeSeats.OtherFaction(first),solo);
                layout=survey ?? (config!=null && config.CoverCount!=RidgeMap.Breaks ?
                    RidgeMap.Generate(0,false,config.CoverCount) : RidgeMap.Reference);
                if(!layout.AcceptsRoster(Participants.Count))
                    throw new ArgumentException("This survey requires a different roster.",nameof(survey));
                if((uint)deployments>=(uint)layout.PairedDrawCount)
                    throw new ArgumentOutOfRangeException(nameof(deployments));
                if(restoring)
                {
                    if(!layout.HasPrivateDeposits)
                        throw new ArgumentException("A restore requires the recorded private deposits.",nameof(survey));
                }
                else if(freePlacement)
                {
                    deployment=RidgeDeployment.CreatePair(Participants,layout,config??RidgeConfig.Standard,deployments);
                    layout=deployment.Map;
                }
                else if(layout.FreePlacement)
                    throw new ArgumentException("A dynamic layout requires an occupied deployment.",nameof(survey));
                else layout=layout.WithPrivateDeposits();
            }
            else
            {
                Participants=deployment.Roster;
                layout=deployment.Map;
            }
            Deployment=deployment;
            if(!TransitMounts(layout.Scale))
                throw new ArgumentException("Both Patrol mounts are required.",nameof(survey));
            GuardSpeedMmPerSecond=guardProjectileSpeed??GuardProjectileSpeed.Initial;
            if(!GuardProjectileSpeed.Accepts(GuardSpeedMmPerSecond))
                throw new ArgumentOutOfRangeException(nameof(guardProjectileSpeed));
            ActiveMask=Participants.All;
            units=new ActorRoster(SeatCount);
            sides=new Side[SeatCount];
            homePads=new int[SeatCount];
            discovered=new int[SeatCount];
            Array.Fill(discovered,-1);
            nextId=Participants.Paired ? new[] { 1, 2 } : new[] { 1 };
            plans=new int[SeatCount];
            stock=new int[SeatCount];
            witnessed=new int[SeatCount,RidgeFeature.Limit];
            rare=new int[SeatCount];
            alloyFraction=new int[SeatCount];
            rareFraction=new int[SeatCount];
            grid=new GridBudget[SeatCount];
            gridPriority=new int[SeatCount];
            salvaged=new int[SeatCount];
            study=new Study[SeatCount];
            lastJobId=new int[SeatCount];
            cancelledJobs=new Job[SeatCount];
            honourRoll=new Queue<CrewInfo>[SeatCount];
            opponents=new RidgeOpponent?[SeatCount];
            works=new CampusReport[SeatCount];
            worksVolley=new int[SeatCount];
            driveCarry=new int[SeatCount];
            worksSponsor=new int[SeatCount];
            reserveSpent=new int[SeatCount];
            basisHP=new int[SeatCount];
            basisMax=new int[SeatCount];
            lastHP=new int[SeatCount];
            previousWorks=new SitePhase[SeatCount];
            clinicFeeds=new List<ClinicFeed>[SeatCount];
            reports=new RidgeMap?[SeatCount];
            travelDeposits=new TravelDeposits?[SeatCount];
            sawBreak=new PassageSet[SeatCount];
            evacuated=new int[SeatCount];
            lostCrew=new int[SeatCount];
            keepAlloy=new int[SeatCount];
            keepRare=new int[SeatCount];
            freeCooling=new int[SeatCount];
            reserveSurveyorSpent=new bool[SeatCount];
            shopTrips=new ShopTrip?[SeatCount];
            recentShots=new BattleHistory[SeatCount];
            shotSerial=new long[SeatCount];
            retiredEffects=new long[SeatCount];
            for(int seat=0;seat<SeatCount;seat++)
            {
                sides[seat]=Participants[seat].Faction;
                homePads[seat]=deployment!=null ? deployment[seat].Pad : layout.PairedHome(deployments,seat);
                study[seat]=new Study();
                grid[seat]=new GridBudget();
                clinicFeeds[seat]=new List<ClinicFeed>();
                honourRoll[seat]=new Queue<CrewInfo>(CrewInfo.RollLimit);
                recentShots[seat]=new BattleHistory();
            }
            remaining=new int[layout.SiteTotal];
            seamHistory=new SeamReading[SeatCount,layout.SiteTotal];
            for(int seat=0;seat<SeatCount;seat++)
                for(int id=0;id<layout.SiteTotal;id++) seamHistory[seat,id]=new SeamReading(-1,-1);
            mined=new int[layout.SiteTotal];
            RidgeConfigure(config,solo);
            // A checkpoint owns the occupants and discovery state. MatchState
            // restores those rows before constructing a viewer's knowledge.
            if(!restoring)
            {
                RidgeSetup();
                PrepareKnowledge();
            }
        }

        // Paired recordings specify two interleaved creation streams. The
        // stream never answers an ownership query or changes on transfer.
        // All simultaneous deployments have one monotone sequence.
        private ActorId PendingId(SeatId creator,out int stream)
        {
            stream=Participants.Paired ? creator.Index : 0;
            if(!ActorId.TryCreate(nextId[stream],RidgeCapacity.LastId(nextId.Length),out var actor))
                throw new InvalidOperationException("Actor identity exhausted.");
            return actor;
        }

        private void CommitId(int stream,ActorId actor) =>
            nextId[stream]=checked(actor.Value+nextId.Length);

        // Deliberately reserved opening slots consume an ID without an actor.
        private int AllocateId(int creator)
        {
            var actor=PendingId(Participants.Seat(creator),out int stream);
            CommitId(stream,actor);
            return actor.Value;
        }

        internal int FoundingId(int seat) => RidgeHomestead.InitialHQ(seat,Participants.Paired);

        private static int Round(double n) => (int)Math.Round(n);

        public bool Apply(int seat, Directive order) => Submit(seat, order, InputOrigin.Player);

        public bool Apply(int seat, Directive order, out RidgeOrderResult result) =>
            Submit(seat, order, InputOrigin.Player, out result);

        private bool BotOrder(int seat, Directive order) => Submit(seat, order, InputOrigin.Controller);

        internal bool Submit(int seat, Directive order, InputOrigin origin) =>
            Submit(seat, order, origin, out _);

        private bool Submit(int seat, Directive order, InputOrigin origin, out RidgeOrderResult result)
        {
#if CROSSING_CHECKS
            Scenario.TimingAuthority(this);
#endif
            // Operation is the local dependency generation for accepted orders.
            // Refuse exhaustion before entering a writer or changing the journal.
            long nextOperation=checked(Operation+1);
            // A settled match refuses orders by itself.
            if(Winner<0) _=checked(Tick+AdmissionReach(order.Action));
            BeginTurn(origin==InputOrigin.Controller);
            try
            {
                EnterPhase(RidgePhase.Command);
                var decision = new OrderDecision();
                bool accepted = Execute(seat, order, ref decision);
                result = decision.Result(Tick, seat, order, accepted);
                if (accepted)
                {
#if CROSSING_DIAGNOSTICS || CROSSING_CHECKS
                    // Accepted directives count once, including player orders.
                    // Only physical displacement earns movement credit.
                    watchActivity?.Mark(decision.WatchTarget,Participation.Directed);
#endif
                    Operation=nextOperation;
                }
                bool sameOrigins=accepted && (decision.Queued || decision.LocalSight);
                FinishDependencies(order,accepted,ref decision);
                if(accepted) CommitKnowledge();
                recording?.Order(Tick, seat, order, origin, accepted);
                EnterPhase(RidgePhase.Idle,sameOrigins);
                writingTurn=false;
#if CROSSING_CHECKS
                Scenario.TimingOrder(this, accepted);
#endif
                return accepted;
            }
            catch
            {
                InterruptAuthority();
                throw;
            }
        }

        private bool Execute(Unit actor, Directive order)
        {
            var decision = new OrderDecision { Subject=actor.Key };
            bool accepted=Execute(actor.Seat,order,ref decision,resuming:true);
            FinishDependencies(order,accepted,ref decision);
            return accepted;
        }

        private bool Execute(int seat, Directive order, ref OrderDecision decision,bool resuming=false)
        {
            if (Winner >= 0 || !InPlay(seat)) return decision.Refuse(RidgeReason.Unavailable);
            if (order.Action is Maneuver.Tune or Maneuver.TuneActor or Maneuver.TuneFuture or Maneuver.Pause or Maneuver.Step)
                return RidgeAdmin(seat, order);
            // Delegation is limited to the disclosed actor and tactical
            // commands. Never allow the delegate to spend another stockpile.
            int acting=seat;
            if(RidgeActions.Delegable(order.Action) && order.Unit>0 &&
                OrderActor(order.Unit,ref decision) is Unit source && source.Seat!=seat)
            {
                if(!AllActiveSeatsReady || !Controls(seat,source.Seat) || !RidgeVisible(seat,source) ||
                    order.Action==Maneuver.Attack && (Find(order.X) is not Unit target ||
                        !Hostile(seat,target.Seat) || !RidgeVisible(seat,target)))
                    return decision.Refuse(RidgeReason.Unavailable);
                acting=source.Seat;
                decision.Delegated=true;
            }
            bool accepted=RidgeIntent(acting,order,ref decision,resuming);
            if(accepted && !decision.Queued && (RidgeSiting.IsPlacement(order.Action) || order.Action is Maneuver.Gather or Maneuver.Build or Maneuver.ResumeSite or Maneuver.SiteWorks or Maneuver.Repair or Maneuver.March or Maneuver.Land or Maneuver.Shelter or Maneuver.Recover or Maneuver.Engineer or Maneuver.SiteBridge or Maneuver.Breach or Maneuver.Escort or Maneuver.Resupply or Maneuver.ClearSite))
            {
                var u=OrderActor(order.Unit,ref decision);
                if(u!=null)
                {
                    // A valid destination can lack a route. Preserve the new
                    // order's paid work and the reason it is waiting.
                    bool suspended=u.RouteHeld && (
                        u.State is Work.Build or Work.Commission or Work.Engineer ||
                        order.Action==Maneuver.Gather && (u.Kind==Hull.Skimmer || NorthernJob(u)));
                    if(!suspended) u.RouteHeld=false;
                    if(u.Duty==Duty.ReturnOnContact && order.Action==Maneuver.March)
                    {
                        u.PostX=u.MapX;u.PostY=u.MapY;
                    }
                    else u.Duty=Duty.Off;
                    if(!suspended) u.Standby=Standby.Ready;
                }
            }
#if CROSSING_PROBE
            Probe.Order(Tick, seat, order, accepted);
#endif
            return accepted;
        }

        private static double Distance2(Unit u, double x, double y)
        {
            double dx = u.X - x, dy = u.Y - y;
            return dx * dx + dy * dy;
        }

        // The furthest tick a command can store: harvest, delivery and escort
        // waits are at most one second, and a turning ferry waits for its gate.
        private static int OrderReach => Math.Max(Rate,RidgeGangway.OpenTicks);

        // A step also stores traffic retries, evacuation notices, collapse
        // warnings and firing exposure. The last two are live settings.
        private int StepReach => Math.Max(Math.Max(OrderReach,LongestRetry),Math.Max(RidgeShelter.EvacuationTicks,
            Math.Max(Config.CollapseTicks,Config.ShotRevealTicks)));

        // Concession, pause and live tuning store no deadline. A paused step
        // must fit its tick and any plan due first, or it could never run.
        private int AdmissionReach(Maneuver action) => action switch
        {
            Maneuver.Concede or Maneuver.Pause or
                Maneuver.Tune or Maneuver.TuneActor or Maneuver.TuneFuture => 0,
            Maneuver.Step => Paused ? PausedStepReach() : 0,
            _ => OrderReach
        };

        public void Step()
        {
#if CROSSING_CHECKS
            Scenario.TimingAuthority(this);
#endif
            // A final tick can still be read. Never wrap into an opening or
            // spend a paused step before discovering clock exhaustion.
            int before=Tick;
            int next=Winner<0 && AllActiveSeatsReady && (!Paused || StepPending)
                ? checked(before+1) : before;
            if(next!=before) _=checked(next+StepReach);
            BeginTurn();
            try
            {
#if CROSSING_CHECKS
                int actorRows = units.Count;
#endif
                if(next!=before)
                {
                    if(Paused) RidgeWillStep=false;
                    RidgeStep(next);
                    EnterPhase(RidgePhase.Idle);
                    CommitKnowledge();
#if CROSSING_DIAGNOSTICS || CROSSING_CHECKS
                    watchActivity?.FinishStep();
#endif
                }
                // The periodic checkpoint writer reads settled state. No
                // command or observation callback runs during this append.
                writingTurn=false;
                recording?.AfterStep(before);
#if CROSSING_CHECKS
                Scenario.TimingStep(this, before, actorRows);
#endif
            }
            catch
            {
                InterruptAuthority();
                throw;
            }
        }

        private DuelView PublishedRidgeView(int seat,bool all=false,bool watch=false)
        {
            RequireAuthority();
            return BuildRidgeView(seat,all,watch);
        }

        private DuelView BuildRidgeView(int seat,bool all=false,bool watch=false)
        {
            if(!all) PrepareKnowledge();
            var report=RidgeView(seat,all,watch);
            if(!all) sightings![seat]!.Publish(report);
            return report;
        }

        public DuelView View(int seat)
        {
            if (!IsParticipantSeat(seat)) throw new ArgumentOutOfRangeException(nameof(seat));
            return PublishedRidgeView(seat);
        }

        // Only public geography and the same snapshot the human client can obtain.
        public void Think(int seat)
        {
            RequireAuthority();
            if (!InPlay(seat) || Winner >= 0 || (Paused && !RidgeWillStep)) return;
            if (Tick == 0)
            {
                // The host polls while humans deploy. A joint placement
                // conflict clears these plans and permits a fresh commitment.
                if (plans[seat] == 0) BotOrder(seat, new Directive(Maneuver.Commit, 1));
                return;
            }
            if (!Config.AIDue(Tick)) return;
            RequirePlanDeadline(seat);
            RidgeThink(ControllerView(seat));
        }
    }
}
