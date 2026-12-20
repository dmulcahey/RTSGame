#nullable enable
using System;
using System.Collections.Generic;

namespace Crossing
{
    public sealed partial class Duel
    {
        public const int Sight = 190, CaptureRadius = 45, Cap = 12, PatrolCost = 40, HeavyCost = 80;
        public const int Rate = 30;
        private readonly Arena map;
        public Arena Map => map;
        private readonly Side[] sides;
        private readonly int[] plans = new int[2], stock = { 100, 100 }, nextId = { 1, 2 };
        private readonly (int X, int Y)[] sites;
        private readonly int[] owners;
        private readonly ActorRoster units = new();
        public bool BothReady => plans[0] != 0 && plans[1] != 0;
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
            internal bool Approaching;
            internal double X, Y;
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
            internal bool Capturing, Jamming;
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
            internal Unit(int id, int seat, Hull kind, int x, int y, Side? ridge = null)
            {
                Id = id;
                Seat = seat;
                Kind = kind;
                X = TargetX = x;
                Y = TargetY = y;
                if (ridge.HasValue)
                {
                    Maximum = RidgeStats.Hits(kind);
                    Range = RidgeStats.Range(kind);
                    Damage = RidgeStats.Damage(kind);
                    Period = RidgeStats.Period(kind);
                    Speed = RidgeConfig.Default.Speed(kind, ridge.Value);
                    Health = Maximum;
                    return;
                }
                (Maximum, Range, Damage, Period, Speed) = kind switch
                {
                    Hull.Patrol => (100, 90, 12, 24, 60),
                    Hull.Heavy => (220, 125, 25, 36, 36),
                    _ => (1100, 110, 14, 30, 20)
                };
                Health = Maximum;
            }

            internal void Move()
            {
                if (Path == null || Path.Count == 0) return;
                var goal = Path.Peek();
                double dx = goal.X - X, dy = goal.Y - Y;
                double length = Math.Sqrt(dx * dx + dy * dy);
                double step = (double)Speed / Rate;
                if (length <= step)
                {
                    X = goal.X;
                    Y = goal.Y;
                    Path.Pop();
                }
                else
                {
                    X += dx * step / length;
                    Y += dy * step / length;
                }
            }
        }

        private readonly RidgeMap layout;
        public RidgeScaleSnapshot Scale => layout.Scale;
        private bool deploymentConflict;
        private readonly int[] homePads = new int[2], discovered = { -1, -1 };
        public Duel(Arena map, Side first, Side second, RidgeConfig? config = null, bool solo = false,
            RidgeMap? survey = null, int deployments = 0, bool freePlacement = true, bool worldScale = true)
        {
            if ((byte)first > 1) throw new ArgumentOutOfRangeException(nameof(first));
            if ((byte)second > 1) throw new ArgumentOutOfRangeException(nameof(second));
            this.map = map;
            layout = survey ?? (map==Arena.Ridge && config!=null && config.CoverCount!=RidgeMap.Breaks ?
                RidgeMap.Generate(0,false,config.CoverCount) : RidgeMap.Reference);
            if (map==Arena.Ridge && freePlacement) layout=layout.Survey.ForDeployment(worldScale);
            if ((uint)deployments >= RidgeMap.StartsPerBank*RidgeMap.StartsPerBank) throw new ArgumentOutOfRangeException(nameof(deployments));
            homePads[0] = RidgeLayout.Candidate(0, deployments % RidgeMap.StartsPerBank);
            homePads[1] = RidgeLayout.Candidate(1, deployments / RidgeMap.StartsPerBank);
            if (map == Arena.Ridge) second = RidgeSeats.OtherFaction(first);
            remaining=new int[layout.SiteTotal];
            mined=new int[layout.SiteTotal];
            sides = new[] { first, second };
            sites = Battlefield.Sites(map);
            owners = new int[sites.Length];
            for (int i = 0; i < sites.Length; i++) owners[i] = -1;
            if (map == Arena.Ridge)
            {
                RidgeConfigure(config, solo);
                RidgeSetup();
                return;
            }
            for (int seat = 0; seat < 2; seat++)
            {
                Add(seat, Hull.Base, Home(seat), 300);
                int x = seat == 0 ? 130 : 870;
                Add(seat, Hull.Patrol, x, 268);
                Add(seat, Hull.Patrol, x, 332);
            }
        }

        private static int Home(int seat) => seat == 0 ? 80 : 920;
        private static int Round(double n) => (int)Math.Round(n);

        private void Add(int seat, Hull kind, int x, int y)
        {
            // Independent ID sequences avoid revealing hidden enemy production.
            units.Add(new Unit(nextId[seat], seat, kind, x, y));
            nextId[seat] += 2;
        }

        public bool Apply(int seat, Directive order) => Submit(seat, order, InputOrigin.Player);

        public bool Apply(int seat, Directive order, out RidgeOrderResult result) =>
            Submit(seat, order, InputOrigin.Player, out result);

        private bool BotOrder(int seat, Directive order) => Submit(seat, order, InputOrigin.Controller);

        internal bool Submit(int seat, Directive order, InputOrigin origin) =>
            Submit(seat, order, origin, out _);

        private bool Submit(int seat, Directive order, InputOrigin origin, out RidgeOrderResult result)
        {
            if (map == Arena.Ridge) EnterPhase(RidgePhase.Command);
            try
            {
                var decision = new OrderDecision();
                bool accepted = Execute(seat, order, ref decision);
                result = decision.Result(Tick, seat, order, accepted);
                if (accepted) Operation++;
                recording?.Order(Tick, seat, order, origin, accepted);
                return accepted;
            }
            finally
            {
                if (map == Arena.Ridge) EnterPhase(RidgePhase.Idle);
            }
        }

        private bool Execute(int seat, Directive order)
        {
            var decision = new OrderDecision();
            return Execute(seat, order, ref decision);
        }

        private bool Execute(int seat, Directive order, ref OrderDecision decision)
        {
            if (Winner >= 0 || !RidgeSeats.Player(seat)) return decision.Refuse(RidgeReason.Unavailable);
            if (map == Arena.Ridge)
            {
                if (order.Action is Maneuver.Tune or Maneuver.TuneActor or Maneuver.TuneFuture or Maneuver.Pause or Maneuver.Step)
                    return RidgeAdmin(seat, order);
                bool accepted=RidgeIntent(seat,order,ref decision);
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
                            u.PostX=Round(u.X);u.PostY=Round(u.Y);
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
            switch (order.Action)
            {
                case Maneuver.Concede:
                    Winner = 1 - seat;
                    return true;
                case Maneuver.Commit:
                    if (plans[seat] != 0 || order.Unit < 1 || order.Unit > 2) return false;
                    plans[seat] = order.Unit;
                    return true;
                case Maneuver.Train:
                    if (plans[seat] == 0 || order.Unit < 1 || order.Unit > 2) return false;
                    return Train(seat, (Hull)order.Unit);
                case Maneuver.March:
                    if (Battlefield.Blocked(map, order.X, order.Y)) return false;
                    foreach (var u in units)
                    {
                        if (u.Id != order.Unit || u.Seat != seat) continue;
                        if (u.Kind == Hull.Base && !(sides[seat] == Side.FarShore && plans[seat] == 2))
                            return false;
                        var goal = Formation(u, order.X, order.Y);
                        var path = Battlefield.Route(map, u.X, u.Y, goal.X, goal.Y);
                        if (path == null) return false;
                        u.Approaching = u.Kind != Hull.Base;
                        u.Path = path;
                        u.TargetX = goal.X;
                        u.TargetY = goal.Y;
                        return true;
                    }
                    return false;
                default: return false;
            }
        }

        private (int X, int Y) Formation(Unit moving, int x, int y)
        {
            // Keep grouped arrivals selectable and within one capture circle.
            for (int slot = 0; slot <= 12; slot++)
            {
                double angle = slot * Math.PI / 6;
                int px = slot == 0 ? x : x + Round(40 * Math.Cos(angle));
                int py = slot == 0 ? y : y + Round(40 * Math.Sin(angle));
                if (Battlefield.Blocked(map, px, py) || !Battlefield.Clear(map, px, py, x, y)) continue;
                bool free = true;
                foreach (var u in units)
                {
                    if (u == moving || u.Seat != moving.Seat) continue;
                    int dx = u.TargetX - px, dy = u.TargetY - py;
                    if (dx * dx + dy * dy < 18 * 18) { free = false; break; }
                }
                if (free) return (px, py);
            }
            return (x, y);
        }

        private bool Train(int seat, Hull kind)
        {
            int cost = kind == Hull.Patrol ? PatrolCost : HeavyCost;
            if (stock[seat] < cost) return false;
            int count = 0;
            Unit? home = null;
            foreach (var u in units)
            {
                if (u.Seat != seat) continue;
                if (u.Kind == Hull.Base) home = u;
                else count++;
            }
            if (home == null || count >= Cap) return false;
            // Find an unoccupied bay on the same side of any wall as the foundry.
            for (int ring = 1; ring <= 4; ring++)
            for (int i = 0; i < 8 * ring; i++)
            {
                double angle = 2 * Math.PI * i / (8 * ring);
                int x = Round(home.X + (seat == 0 ? 1 : -1) * 44 * ring * Math.Cos(angle));
                int y = Round(home.Y + 25 * ring * Math.Sin(angle));
                if (Battlefield.Blocked(map, x, y) || !Battlefield.Clear(map, home.X, home.Y, x, y)) continue;
                if (units.Exists(u => u.Seat == seat && Distance2(u, x, y) < 29 * 29)) continue;
                Add(seat, kind, x, y);
                stock[seat] -= cost;
                return true;
            }
            return false;
        }

        private static double Distance2(Unit u, double x, double y)
        {
            double dx = u.X - x, dy = u.Y - y;
            return dx * dx + dy * dy;
        }

        // An order into a base footprint becomes an approach only when this
        // unit can see the target. Never route around a hidden base by inference.
        private void Siege(Unit unit)
        {
            foreach (var target in units)
            {
                if (target.Kind != Hull.Base || target.Seat == unit.Seat ||
                    Distance2(target,unit.TargetX,unit.TargetY) > 56*56 ||
                    Distance2(target,unit.X,unit.Y) > Sight*Sight ||
                    !Battlefield.Clear(map,unit.X,unit.Y,target.X,target.Y)) continue;

                unit.Approaching = false;
                double bearing = Math.Atan2(unit.Y-target.Y,unit.X-target.X);
                int radius = unit.Kind == Hull.Heavy ? 104 : 68;
                // Alternate left and right around the approach. A second ring
                // provides room against edges and on constrained approaches.
                for (int ring=0;ring<2;ring++)
                for (int i=0;i<12;i++)
                {
                    double angle = bearing + (i%2 == 0 ? i/2 : -(i+1)/2)*Math.PI/6;
                    int x = Round(target.X + Math.Cos(angle)*(radius-ring*22));
                    int y = Round(target.Y + Math.Sin(angle)*(radius-ring*22));
                    if (Battlefield.Blocked(map,x,y) || !Battlefield.Clear(map,x,y,target.X,target.Y) ||
                        !Battlefield.Clear(map,unit.X,unit.Y,x,y)) continue;
                    bool reserved = false;
                    foreach (var other in units)
                    {
                        if (other.Seat != unit.Seat || other == unit) continue;
                        int dx=other.TargetX-x, dy=other.TargetY-y;
                        if (dx*dx+dy*dy < 29*29) { reserved=true; break; }
                    }
                    if (reserved) continue;
                    unit.TargetX=x;
                    unit.TargetY=y;
                    unit.Path!.Clear();
                    unit.Path.Push((x,y));
                    return;
                }
                return;
            }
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
            if (map == Arena.Ridge)
            {
                if (BothReady && RidgeCanStep())
                {
                    try { RidgeStep(); }
                    finally { EnterPhase(RidgePhase.Idle); }
                }
                return;
            }
            Tick++;
            foreach (var u in units)
            {
                if (u.Approaching && u.Path != null && u.Path.Count > 0) Siege(u);
                u.Move();
            }

            // Everyone alive at the start of a volley gets a shot.
            foreach (var u in units)
            {
                u.FiringAt = -1;
                if (u.Cooldown > 0) u.Cooldown--;
                double nearest = u.Range * u.Range;
                Unit? target = null;
                foreach (var v in units)
                {
                    if (u.Seat == v.Seat) continue;
                    double d = Distance2(u, v.X, v.Y);
                    if (d > nearest || !Battlefield.Clear(map, u.X, u.Y, v.X, v.Y)) continue;
                    nearest = d;
                    target = v;
                }
                if (target == null) continue;
                u.FiringAt = target.Id;
                if (u.Cooldown != 0) continue;
                target.Pending += u.Damage;
                u.Cooldown = u.Period;
            }
            foreach (var u in units)
            {
                u.Health -= u.Pending;
                u.Pending = 0;
                if (u.Health <= 0 && u.Kind == Hull.Base)
                    Winner = Winner < 0 ? 1 - u.Seat : 2;
            }
            units.RemoveAll(u => u.Health <= 0);
            for (int i = 0; i < sites.Length; i++)
            {
                var p = sites[i];
                int mask = 0;
                foreach (var u in units)
                    if (Distance2(u, p.X, p.Y) <= CaptureRadius * CaptureRadius)
                        mask |= 1 << u.Seat;
                if (mask == 1 || mask == 2) owners[i] = mask - 1;
            }
            if (Tick % Rate != 0) return;
            for (int seat = 0; seat < 2; seat++)
            {
                bool district = sides[seat] == Side.Custodians && plans[seat] == 1;
                int income = 4;
                if (sides[seat] == Side.Custodians && plans[seat] == 2) income += 2;
                if (sides[seat] == Side.FarShore && plans[seat] == 1) income += 3;
                foreach (int owner in owners)
                    if (owner == seat) income += district ? 5 : 3;
                stock[seat] += income;
            }
        }

        private DuelView PublishedRidgeView(int seat,bool all=false)
        {
            var report=RidgeView(seat,all);
            report.Layout=report.Layout.DetachedSites();
            if (!all)
            {
                sightings ??= new Sightings?[RidgeMap.Players];
                (sightings[seat] ??= new Sightings(seat)).Publish(this,report);
            }
            return report;
        }

        public DuelView View(int seat)
        {
            if (!RidgeSeats.Player(seat)) throw new ArgumentOutOfRangeException(nameof(seat));
            if (map == Arena.Ridge) return PublishedRidgeView(seat);
            var visible = new List<Contact>(units.Count);
            foreach (var u in units)
            {
                bool own = u.Seat == seat;
                if (!own && !units.Exists(v => v.Seat == seat && Distance2(v, u.X, u.Y) <= Sight * Sight &&
                    Battlefield.Clear(map, v.X, v.Y, u.X, u.Y))) continue;
                visible.Add(new Contact
                {
                    Id = u.Id, Seat = u.Seat, Kind = u.Kind, X = Round(u.X), Y = Round(u.Y),
                    Health = u.Health, Maximum = u.Maximum,
                    TargetX = own ? u.TargetX : Round(u.X), TargetY = own ? u.TargetY : Round(u.Y),
                    FiringAt = u.FiringAt
                });
            }
            foreach (var c in visible)
                if (c.FiringAt >= 0 && !visible.Exists(v => v.Id == c.FiringAt)) c.FiringAt = -1;
            return new DuelView
            {
                Map = map, Seat = seat, Tick = Tick, Winner = Winner, Own = sides[seat], Rival = sides[1 - seat],
                Plan = plans[seat], Stock = stock[seat], Owners = (int[])owners.Clone(), Units = visible.ToArray()
            };
        }

        // Only public geography and the same snapshot the human client can obtain.
        public void Think(int seat)
        {
            if (map == Arena.Ridge)
            {
                if (Winner >= 0 || (Paused && !RidgeWillStep)) return;
                // The host admits only readiness or surrender at tick zero.
                // The AI's first economic orders use the same live tick.
                if (Tick == 0) BotOrder(seat, new Directive(Maneuver.Commit, 1));
                else if (Config.AIDue(Tick)) RidgeThink(View(seat));
                return;
            }
            if (Tick % (2 * Rate) != 0 || Winner >= 0) return;
            var view = View(seat);
            if (view.Plan == 0) BotOrder(seat, new Directive(Maneuver.Commit, 1));
            if (view.Stock >= HeavyCost) BotOrder(seat, new Directive(Maneuver.Train, 2));
            else if (view.Stock >= PatrolCost) BotOrder(seat, new Directive(Maneuver.Train, 1));

            var enemyBase = Array.Find(view.Units, c => c.Seat != seat && c.Kind == Hull.Base);
            int ownSite = seat == 0 ? 0 : sites.Length - 1;
            int squad = 0;
            foreach (var c in view.Units)
            {
                if (c.Seat != seat || c.Kind == Hull.Base) continue;
                int index = squad++;
                int x = Home(1 - seat), y = 300;
                if (enemyBase != null) (x, y) = (enemyBase.X, enemyBase.Y);
                else if (index == 0 && view.Owners[ownSite] != seat) (x, y) = sites[ownSite];
                else if (index == 1 && view.Owners[2] != seat) (x, y) = sites[2];
                else if (view.Tick >= 30 * Rate)
                {
                    // Search the flanks if the rival has moved away from its start.
                    int site = (view.Tick / (10 * Rate) + index) % (sites.Length + 5);
                    if (site < sites.Length) (x, y) = sites[site];
                    else if (site > sites.Length)
                    {
                        x = site <= sites.Length + 2 ? 120 : 880;
                        y = site % 2 == 0 ? 80 : 520;
                    }
                }
                if (c.FiringAt >= 0) continue;
                BotOrder(seat, new Directive(Maneuver.March, c.Id, x, y));
            }
        }
    }
}
