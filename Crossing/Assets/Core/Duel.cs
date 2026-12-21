#nullable enable
using System;
using System.Collections.Generic;

namespace Crossing
{
    public sealed partial class Duel
    {
        public const int Rate = 30;
        private readonly Arena map;
        public Arena Map => map;
        private readonly Side[] sides;
        private readonly int[] plans, stock, nextId;
        private readonly ActorRoster units;
        public bool BothReady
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

        private sealed class Unit
        {
            internal readonly int Id, Seat;
            internal int Service, Veteran;
            internal int Heading = 0, PlannedHeading = 0, SpanFarY = 0;
            internal byte GridMode = 0;
            internal RidgeStudy Lab = default;
            internal OrderFlags Flags = OrderFlags.None;
            internal Queue<Directive>? Orders = null;
            internal FieldDetail Detail;
            internal int Maximum, Damage, Speed, Range, Period;
            internal readonly Hull Kind;
            internal int BasisHealth, BasisMax, LastScaledHealth, LastScaledMax;
            internal int Health, Pending, Cooldown, TargetX, TargetY;
            internal int FiringAt = -1;
            // Travel and the archive retain continuous millimetres. Every
            // integer query reads the same centre, including between moves.
            internal double X, Y;
            internal int MapX => Round(X);
            internal int MapY => Round(Y);
            internal Stack<(int X, int Y)>? Path;

            // Keep movement and combat state with its owner, even after deaths
            // compact the roster. IDs are never offsets into the list.
            internal int Retry, Stalled, AvoidId, Turn, AttackId = -1, PursueAt;
            internal Work State;
            internal int Pad = -1, NodeId = -1, Cargo, CargoKind, BuildTicks, QueueTicks, WorkTicks;
            internal int SalvageBasis, WreckId, Scrap;
            internal int Rounds, AmmoPack, ResupplyId, FaceX, FaceY;
            internal int AimSite=-1;
            internal bool AimWorks;
            internal bool Capturing;
            private bool Jamming;
            internal bool Emitting => Jamming;
            // Archive rows are restored before joining the active roster.
            internal void TransferSignal(MatchStream stream) => stream.Field(ref Jamming);
            internal void SetJamming(ActorRoster roster,bool on)
            {
                if(Jamming==on) return;
                Jamming=on;
                roster.SignalChanged(this);
            }
            // Backlink to the same room kept in shelter order and the archive.
            internal Quarters? Room;
            internal int LoadNode = -1, Slot = -1, Receiver = -1, ServiceAt, GatherLoad, RallyX, RallyY;
            internal int Escrow, RareEscrow, Foundation = -1, ConstructionTicks;
            internal int PlannedX, PlannedY, DeliveryX, DeliveryY;
            internal Hull PlannedKind;
            internal int RepairId = -1;
            internal RidgeConfig? RepairTerms;
            internal bool Returning, HasRally, DropOnly;
            internal FirePolicy Fire;
            internal Duty Duty;
            internal Standby Standby;
            internal Hull Product;
            internal int Maintain, RallyNode=-1, CheckAt, PostX, PostY;
            internal int EscortId;
            internal RidgeConfig? Stats, SiteTerms;
            internal bool RouteHeld;
            internal int SpanSite, SpanLimit;
            internal int Span=-1,SpanBank=-1;
            internal int DeployTicks;
            internal CrewRecord? Crew;
            internal readonly Queue<TrainingOrder> Training = new Queue<TrainingOrder>();
            internal Unit(int id, int seat, Hull kind, int x, int y, Side side)
            {
                Id = id;
                Seat = seat;
                Kind = kind;
                X = TargetX = x;
                Y = TargetY = y;
                Maximum = RidgeStats.Hits(kind);
                Range = RidgeStats.Range(kind);
                Damage = RidgeStats.Damage(kind);
                Period = RidgeStats.Period(kind);
                Speed = RidgeConfig.Default.Speed(kind, side);
                Health = Maximum;
            }
        }

        private readonly RidgeMap layout;
        public RidgeScaleSnapshot Scale => layout.Scale;
        private bool deploymentConflict;
        private readonly int[] homePads, discovered;
        public RidgeDeployment? Deployment { get; }

        public Duel(RidgeDeployment deployment) : this(Arena.Ridge,default,default,
            deployment?.Config,false,null,0,true,true,deployment ?? throw new ArgumentNullException(nameof(deployment))) { }

        public Duel(Arena map, Side first, Side second, RidgeConfig? config = null, bool solo = false,
            RidgeMap? survey = null, int deployments = 0, bool freePlacement = true, bool worldScale = true)
            : this(map,first,second,config,solo,survey,deployments,freePlacement,worldScale,null) { }

        private Duel(Arena map,Side first,Side second,RidgeConfig? config,bool solo,
            RidgeMap? survey,int deployments,bool freePlacement,bool worldScale,RidgeDeployment? deployment)
        {
            if (map != Arena.Ridge) throw new ArgumentOutOfRangeException(nameof(map));
            this.map=map;
            Deployment=deployment;
            if(deployment==null)
            {
                if((byte)second>1) throw new ArgumentOutOfRangeException(nameof(second));
                // Only the paired game assigns the complementary faction.
                Participants=RidgeRoster.Pair(first,RidgeSeats.OtherFaction(first),solo);
                layout=survey ?? (config!=null && config.CoverCount!=RidgeMap.Breaks ?
                    RidgeMap.Generate(0,false,config.CoverCount) : RidgeMap.Reference);
                if(freePlacement) layout=layout.Survey.ForDeployment(worldScale);
                if((uint)deployments>=RidgeMap.StartsPerBank*RidgeMap.StartsPerBank)
                    throw new ArgumentOutOfRangeException(nameof(deployments));
            }
            else
            {
                Participants=deployment.Roster;
                layout=deployment.Map;
            }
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
            sawBreak=new int[SeatCount];
            evacuated=new int[SeatCount];
            lostCrew=new int[SeatCount];
            keepAlloy=new int[SeatCount];
            keepRare=new int[SeatCount];
            freeCooling=new int[SeatCount];
            reserveSurveyorSpent=new bool[SeatCount];
            shopTrips=new ShopTrip?[SeatCount];
            recentShots=new Queue<BattleEvent>[SeatCount];
            shotSerial=new int[SeatCount];
            retiredEffects=new int[SeatCount];
            for(int seat=0;seat<SeatCount;seat++)
            {
                sides[seat]=Participants[seat].Faction;
                int basin=deployment==null ? deployments%RidgeMap.StartsPerBank : deployment[seat].Basin;
                deployments/=RidgeMap.StartsPerBank;
                homePads[seat]=RidgeLayout.Candidate(BankOf(seat),basin);
                study[seat]=new Study();
                grid[seat]=new GridBudget();
                clinicFeeds[seat]=new List<ClinicFeed>();
                honourRoll[seat]=new Queue<CrewInfo>(CrewInfo.RollLimit);
                recentShots[seat]=new Queue<BattleEvent>(BattleEvent.Limit);
            }
            remaining=new int[layout.SiteTotal];
            mined=new int[layout.SiteTotal];
            RidgeConfigure(config,solo);
            RidgeSetup();
        }

        // Paired recordings specify two interleaved creation streams. The
        // stream never answers an ownership query or changes on transfer.
        // All simultaneous deployments have one monotone sequence.
        private ref int PendingId(int creator)
        {
            ref int id=ref nextId[Participants.Paired ? creator : 0];
            if(id<=0 || id>int.MaxValue-nextId.Length)
                throw new InvalidOperationException("Actor identity exhausted.");
            return ref id;
        }

        private int CommitId(ref int pending)
        {
            int id=pending;
            pending=id+nextId.Length;
            return id;
        }

        // Deliberately reserved opening slots consume an ID without an actor.
        private int AllocateId(int creator) => CommitId(ref PendingId(creator));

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
            bool sameOrigins=false;
            EnterPhase(RidgePhase.Command);
            try
            {
                var decision = new OrderDecision();
                bool accepted = Execute(seat, order, ref decision);
                result = decision.Result(Tick, seat, order, accepted);
                if (accepted)
                {
                    Operation++;
                    sameOrigins=decision.Queued || decision.LocalSight;
                    if (sightings!=null && sameOrigins)
                        foreach (var observer in sightings) observer?.Retain(this,decision.Scanner);
                }
                recording?.Order(Tick, seat, order, origin, accepted);
                return accepted;
            }
            finally
            {
                EnterPhase(RidgePhase.Idle,sameOrigins);
            }
        }

        private bool Execute(int seat, Directive order)
        {
            var decision = new OrderDecision();
            return Execute(seat, order, ref decision);
        }

        private bool Execute(int seat, Directive order, ref OrderDecision decision)
        {
            if (Winner >= 0 || !InPlay(seat)) return decision.Refuse(RidgeReason.Unavailable);
            if (order.Action is Maneuver.Tune or Maneuver.TuneActor or Maneuver.TuneFuture or Maneuver.Pause or Maneuver.Step)
                return RidgeAdmin(seat, order);
            // Delegation is limited to the disclosed actor and tactical
            // commands. Never allow the delegate to spend another stockpile.
            int acting=seat;
            if(RidgeActions.Delegable(order.Action) && order.Unit>0 &&
                Find(order.Unit) is Unit source && source.Seat!=seat)
            {
                if(!BothReady || !Controls(seat,source.Seat) || !RidgeVisible(seat,source) ||
                    order.Action==Maneuver.Attack && (Find(order.X) is not Unit target ||
                        !Hostile(seat,target.Seat) || !RidgeVisible(seat,target)))
                    return decision.Refuse(RidgeReason.Unavailable);
                acting=source.Seat;
                decision.Delegated=true;
            }
            bool accepted=RidgeIntent(acting,order,ref decision);
            if(accepted && !decision.Queued && (RidgeSiting.IsPlacement(order.Action) || order.Action is Maneuver.Gather or Maneuver.Build or Maneuver.ResumeSite or Maneuver.SiteWorks or Maneuver.Repair or Maneuver.March or Maneuver.Land or Maneuver.Shelter or Maneuver.Recover or Maneuver.Engineer or Maneuver.SiteBridge or Maneuver.Breach or Maneuver.Escort or Maneuver.Resupply or Maneuver.ClearSite))
            {
                var u=Find(order.Unit);
                if(u!=null)
                {
                    // A valid destination can lack a route. Preserve the new
                    // order's paid work and the reason it is waiting.
                    bool suspended=u.RouteHeld && (
                        layout.WorldScale && u.State is Work.Build or Work.Commission or Work.Engineer ||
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

        public void Step()
        {
            int before = Tick;
            AdvanceClock();
            recording?.AfterStep(before);
        }

        private void AdvanceClock()
        {
            if (Winner >= 0) return;
            if (BothReady && RidgeCanStep())
            {
                try { RidgeStep(); }
                finally { EnterPhase(RidgePhase.Idle); }
            }
        }

        private DuelView PublishedRidgeView(int seat,bool all=false,bool watch=false) =>
            PublishView(RidgeView(seat,all,watch));

        private DuelView PublishView(DuelView report)
        {
            int seat=report.Seat;
            if (!report.PublicAudience)
            {
                sightings ??= new Sightings?[SeatCount];
                (sightings[seat] ??= new Sightings(seat)).Publish(this,report);
            }
            return report;
        }

        public DuelView View(int seat)
        {
            if (!Player(seat)) throw new ArgumentOutOfRangeException(nameof(seat));
            return PublishedRidgeView(seat);
        }

        // Only public geography and the same snapshot the human client can obtain.
        public void Think(int seat)
        {
            if (!InPlay(seat) || Winner >= 0 || (Paused && !RidgeWillStep)) return;
            // The host admits only readiness or surrender at tick zero.
            // The AI's first economic orders use the same live tick.
            if (Tick == 0) BotOrder(seat, new Directive(Maneuver.Commit, 1));
            else if (Config.AIDue(Tick)) RidgeThink(ControllerView(seat));
        }
    }
}
