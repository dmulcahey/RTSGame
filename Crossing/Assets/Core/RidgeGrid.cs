#nullable enable
using System;
using System.Collections.Generic;

namespace Crossing
{
    public static class RidgeGrid
    {
        public const int Production = 0, Research = 1, Defence = 2;
        public const byte Power = 1, Compute = 2;
        public const byte Normal = 0, First = 1, Suspended = 2;
        public static bool Valid(int priority) => (uint)priority <= Defence;
        public static bool ValidMode(int mode) => (uint)mode <= Suspended;
        public static bool CanPrioritize(Hull kind) => kind == Hull.Tower || RidgeEconomy.Trainer(kind);
        public static int CaptureCost(int price, RidgeConfig config) =>
            checked((int)(((long)price * config.CapturePercent + 99) / 100));
    }

    public sealed partial class Duel
    {
        // Only shortages need a per-actor record. Jobs and their quoted terms
        // stay with the existing queue or study, including while suspended.
        private sealed class GridBudget
        {
            internal int PowerSupply, PowerDemand, PowerUsed;
            internal int ComputeSupply, ComputeDemand, ComputeUsed;
            internal readonly Dictionary<int, byte> Held = new Dictionary<int, byte>();

            internal void Reset()
            {
                PowerSupply = PowerDemand = PowerUsed = 0;
                ComputeSupply = ComputeDemand = ComputeUsed = 0;
                Held.Clear();
            }

            internal void Request(int id, int power, int compute)
            {
                PowerDemand += power;
                ComputeDemand += compute;
                byte shortage = 0;
                if (PowerUsed + power > PowerSupply) shortage |= RidgeGrid.Power;
                if (ComputeUsed + compute > ComputeSupply) shortage |= RidgeGrid.Compute;
                if (shortage != 0) Held.Add(id, shortage);
                else
                {
                    // A waiting job cannot reserve one resource and waste the other.
                    PowerUsed += power;
                    ComputeUsed += compute;
                }
            }
        }

        private readonly GridBudget[] grid;
        private readonly GridBudget gridPreview = new GridBudget();
        private readonly int[] gridPriority, salvaged;
        private readonly int[] renewal = new int[RidgeLayout.MaxSites];
        // A hull has one physical identity and one remaining material budget.
        // Each seat sees only the wrecks under its own observation.
        private readonly List<Wreck> wrecks = new List<Wreck>(RidgeEconomy.Capacity);
        private RidgeMap? wreckPassages;

        private bool GridOrder(int seat, Directive order)
        {
            if (order.Action != Maneuver.Grid ||
                !RidgeStanding.Valid(order.Action, order.Unit, order.X, order.Y)) return false;
            if (order.Unit != 0)
            {
                if (!layout.WorldScale || !RidgeGrid.ValidMode(order.X)) return false;
                var site = Find(order.Unit);
                if (site == null || site.Seat != seat || site.Health <= 0 || site.BuildTicks != 0 ||
                    !RidgeGrid.CanPrioritize(site.Kind)) return false;
                site.GridMode = (byte)order.X;
                return true;
            }
            gridPriority[seat] = order.X;
            return true;
        }

        private void GridStep()
        {
            // Replace extracted raw material, never issue stock or delivery
            // credit. A disabled seam cannot accrue renewal while hidden.
            // Submerged salvage is finite even with land renewal enabled.
            if (Config.RenewTicks > 0)
            {
                bool changed = false;
                for (int i = 0; i < layout.DrySites; ++i)
                {
                    if (mined[i] <= 0 || !layout.Active(Config, i)) continue;
                    // Split fields share the original renewal budget, with
                    // independent progress so a distant raid cannot be inferred.
                    if (++renewal[i] < (long)Config.RenewTicks*layout.Shares(i)) continue;
                    renewal[i] = 0;
                    mined[i]--;
                    changed = true;
                }
                if (changed) RefreshSeams();
            }
            GridAllocate();
        }

        // Resolve tower fire against the pre-volley grid. Rebuild the grid
        // after the simultaneous casualties before progressing paid work.
        private void GridAllocate()
        {
            if (wreckPassages != CurrentPassages)
            {
                // A collapsed deck also takes the equipment left on it.
                wreckPassages = CurrentPassages;
                for (int i = wrecks.Count - 1; i >= 0; --i)
                    if (wreckPassages.Blocked(wrecks[i].X, wrecks[i].Y)) wrecks.RemoveAt(i);
            }
            for (int seat = 0; seat < grid.Length; ++seat)
                GridBudgetFor(seat, grid[seat]);
        }

        private bool GridRuns(Unit u) => !grid[u.Seat].Held.ContainsKey(u.Id);

        private readonly struct GridLoad
        {
            internal readonly int Id, Categories;
            internal readonly byte Mode;
            internal GridLoad(Unit site,int categories)
            { Id=site.Id; Mode=site.GridMode; Categories=categories; }
        }

        // Rebuild for each observation. A paused order, a volley or a lost
        // operator can change the answer without a new clock tick. Retain no
        // budgets or power priorities across either allocation boundary.
        private void GridBudgetFor(int seat, GridBudget budget,SurveyCost? cost=null)
        {
            budget.Reset();
            bool preferred=false, clinics=false;
            int count=0, depotPower=0;
            // Ownership partitions retain global roster order. All budgets
            // together traverse the sites once, including a Watch cut.
            var owned=units.ForSeat(seat).Sites;
            using var sites = new RidgeCapacity.Scratch<GridLoad>(Math.Min(owned.Count,RidgeCapacity.Sites));
            var loads = sites.Items;
            if(cost!=null) cost.LoadSlots+=loads.Length;
            foreach (var u in owned)
            {
                if(cost!=null) cost.GridSites++;
                if (u.Health<=0 || u.BuildTicks!=0) continue;
                if (u.Kind==Hull.Base)
                {
                    budget.PowerSupply+=Config.BasePower;
                    budget.ComputeSupply+=Config.BaseCompute;
                }
                else if (u.Kind==Hull.Depot)
                {
                    depotPower+=Config.DepotPower;
                    budget.ComputeSupply+=Config.DepotCompute;
                }
                else if (u.Kind==Hull.Clinic) clinics=true;

                // A finished job holding its physical exit draws no power.
                int categories=u.Kind==Hull.Tower ? 1<<RidgeGrid.Defence : 0;
                if ((u.QueueTicks>0 || u.DeployTicks>0) && u.Training.Count!=0)
                    categories|=1<<RidgeGrid.Production;
                if (layout.WorldScale ? u.Lab.Id!=0 : study[seat].Id!=0 && study[seat].Site==u.Id)
                    categories|=1<<RidgeGrid.Research;
                if (categories==0) continue;
                if (count==loads.Length)
                {
                    // Unusual staged rosters can exceed the installed site
                    // envelope. Never truncate a valid load or grow the stack.
                    var expanded=new GridLoad[owned.Count];
                    if(cost!=null) cost.LoadSlots+=expanded.Length;
                    loads.CopyTo(expanded);
                    loads=expanded;
                }
                loads[count++]=new GridLoad(u,categories);
                preferred|=u.GridMode==RidgeGrid.First;
            }

            budget.PowerSupply+=depotPower;
            SupplyWorks(seat,budget,depotPower);
            // Mobile processions draw on their own service pass.
            if(units.ForSeat(seat).Landmarks.Count!=0) LandmarkBudget(seat,budget,cost);
            if(count!=0)
            {
                var active=loads.Slice(0,count);
                if(preferred) RequestGrid(seat,budget,active,true,cost);
                RequestGrid(seat,budget,active,false,cost);
            }
            CivicBudget(seat,budget,clinics,cost);
        }

        // Priority before category, then original roster order. Never reserve
        // compute for a disconnected site or split a joint request.
        private void RequestGrid(int seat,GridBudget budget,ReadOnlySpan<GridLoad> loads,bool first,SurveyCost? cost)
        {
            int priority=gridPriority[seat];
            RequestCategory(budget,loads,first,priority,cost);
            if(priority!=RidgeGrid.Production) RequestCategory(budget,loads,first,RidgeGrid.Production,cost);
            if(priority!=RidgeGrid.Defence) RequestCategory(budget,loads,first,RidgeGrid.Defence,cost);
            if(priority!=RidgeGrid.Research) RequestCategory(budget,loads,first,RidgeGrid.Research,cost);
        }

        private void RequestCategory(GridBudget budget,ReadOnlySpan<GridLoad> loads,bool first,int category,SurveyCost? cost)
        {
            if(cost!=null) cost.GridRequests+=loads.Length;
            foreach(var load in loads)
            {
                if ((load.Categories&(1<<category))==0 || (load.Mode==RidgeGrid.First)!=first) continue;
                if (load.Mode==RidgeGrid.Suspended) budget.Held.Add(load.Id,RidgeGrid.Power);
                else if(category==RidgeGrid.Production) budget.Request(load.Id,Config.TrainPower,Config.TrainCompute);
                else if(category==RidgeGrid.Research) budget.Request(load.Id,Config.StudyPower,Config.StudyCompute);
                else budget.Request(load.Id,Config.TowerPower,0);
            }
        }

        // Called only at the first lethal crossing in the simultaneous volley.
        // A sold, retrained or evacuated unit cannot create a payout. The basis
        // is the actual alloy quote, unaffected by subsequent price changes.
        private void GridSalvage(int attackerSeat, Unit target,MapSight eyes,ref int oldest)
        {
            bool original=CombatRules==RidgeCombatRules.Original;
            if ((original ? attackerSeat==target.Seat : !Hostile(attackerSeat,target.Seat)) ||
                (target.Kind != Hull.Patrol && target.Kind != Hull.Heavy)) return;
            if (wrecks.Count == RidgeEconomy.Capacity)
            {
                // An unseen kill must not retire a visible worksite. Recycle
                // only unobserved equipment, oldest first, or forgo this drop.
                // Ground observers, terrain and relay sight are fixed until
                // damage lands. A prefix visible to any active seat remains for
                // this volley. Test a replacement again at the same index.
                eyes.Grid?.VolleyOrigins(this);
                while(oldest<wrecks.Count)
                {
                    var w=wrecks[oldest];
                    // Original recordings used the first two seats even
                    // in larger deployments. Preserve that retirement order.
                    bool visible=false;
                    int count=original ? RidgeCapacity.PairedSeats : SeatCount;
                    for(int seat=0;seat<count;++seat)
                        if((original || InPlay(seat)) && SeesPoint(seat,w.X,w.Y,eyes))
                        { visible=true; break; }
                    if(!visible) break;
                    ++oldest;
                }
                if(oldest==wrecks.Count) return;
                wrecks.RemoveAt(oldest);
            }
            wrecks.Add(new Wreck
            {
                Id = target.Id, Kind = target.Kind, X = target.MapX, Y = target.MapY,
                Amount = target.SalvageBasis * Config.SalvagePercent / 100, Reusable = true
            });
        }

        private int VisibleWreck(int seat, int id)
        {
            for (int i = 0; i < wrecks.Count; ++i)
            {
                var w = wrecks[i];
                if (w.Id == id && RidgeVisible(seat, w.X, w.Y)) return i;
            }
            return -1;
        }

        // Leave the original centre free for an assembled walker. A strip
        // crew can work closer because it never places a second actor.
        private const int AssemblyStand = WalkerGap + 100;
        private bool AtWreck(Unit u, Wreck w, bool capture)
        {
            double d = Distance2(u, w.X, w.Y);
            int reach = capture ? AssemblyStand + 1 : RepairStand;
            return (!capture || d >= WalkerGap * WalkerGap) && d <= reach * reach &&
                CurrentPassages.Visible(u.MapX, u.MapY, w.X, w.Y);
        }

        private Standby CaptureCheck(Unit worker, Hull kind, RidgeConfig terms) =>
            Recruitment(worker.Seat).CheckCapture(kind, terms, worker.Escrow, worker.RareEscrow);

        private bool RecoverOrder(Unit worker, int id, bool capture = false)
        {
            if (worker.Kind != Hull.Worker || worker.Cargo != 0 || id <= 0) return false;
            int index = VisibleWreck(worker.Seat, id);
            if (index < 0) return false;
            if (worker.WreckId == id && worker.Capturing == capture) return true;
            var wreck = wrecks[index];
            if (capture ? !wreck.Reusable || CaptureCheck(worker, wreck.Kind, Config) != Standby.Ready :
                wreck.Amount <= 0) return false;
            foreach (var other in units)
                if (other != worker && other.Seat == worker.Seat && other.WreckId == id) return false;
            if (AtWreck(worker, wreck, capture)) RidgeStop(worker);
            else
            {
                // Use the repair stand-off and steering. Only known terrain
                // and friendly reservations may affect acceptance.
                double bearing = Math.Atan2(worker.Y - wreck.Y, worker.X - wreck.X);
                int stand = capture ? AssemblyStand : RepairStand - 1;
                bool routed = false;
                for (int i = 0; i < 16; ++i)
                {
                    double angle = bearing + (i % 2 == 0 ? i / 2 : -(i + 1) / 2) * Math.PI / 8;
                    int x = wreck.X + Round(stand * Math.Cos(angle));
                    int y = wreck.Y + Round(stand * Math.Sin(angle));
                    if (Assigned(worker, x, y) || !CurrentPassages.Visible(x, y, wreck.X, wreck.Y) ||
                        !RidgeRoute(worker, x, y)) continue;
                    routed = true;
                    break;
                }
                if (!routed) return false;
            }
            ReleaseTask(worker);
            worker.WreckId = id;
            worker.Capturing = capture;
            worker.State = Work.Salvage;
            return true;
        }

        // RidgeStep resolves completed work in stable simulation order. No
        // opponent reservation is queried when accepting a player's order.
        // Both workers can reach the hull, but only one finishes this claim.
        private void CloseClaim(Unit winner, int id)
        {
            foreach (var other in units)
            {
                if (other == winner || other.WreckId != id) continue;
                RidgeStop(other);
                ReleaseTask(other);
            }
        }

        private void Assemble(Unit worker, Wreck wreck, int index)
        {
            // Pin the price, duration and condition on contact. No deposit
            // or refund is involved. A new paid queue can still take the slot.
            var terms = worker.RepairTerms ?? Config;
            var check = CaptureCheck(worker, wreck.Kind, terms);
            if (check != Standby.Ready)
            {
                ReleaseTask(worker);
                worker.Standby = check;
                return;
            }
            if (worker.WorkTicks == 0)
            {
                worker.RepairTerms = terms;
                worker.WorkTicks = terms.CaptureTicks;
            }
            if (--worker.WorkTicks > 0) return;
            // RidgeOpen checks every other unit and the actual span state.
            // AtWreck separately checked this worker's own clearance.
            if (!RidgeOpen(worker, wreck.X, wreck.Y))
            {
                ReleaseTask(worker);
                worker.Standby = Standby.NoLane;
                return;
            }
            int seat = worker.Seat;
            int alloy = RidgeGrid.CaptureCost(terms.Price(wreck.Kind), terms);
            stock[seat] -= alloy;
            rare[seat] -= RidgeGrid.CaptureCost(terms.RareCost(wreck.Kind), terms);
            wrecks.RemoveAt(index);
            CloseClaim(worker, wreck.Id);
            var child = RidgeAdd(seat, wreck.Kind, (wreck.X, wreck.Y), QuoteStats(seat, wreck.Kind));
            child.SalvageBasis = alloy;
            child.Rounds = 0;
            child.Health = Math.Max(1, (child.Maximum * terms.RecommissionPercent + 50) / 100);
            CrewDamage(child);
            RidgeCredit(worker);
            ReleaseTask(worker);
        }

        private void RecoverStep(Unit worker)
        {
            int seat = worker.Seat, index = VisibleWreck(seat, worker.WreckId);
            if (index < 0 || worker.Stalled >= 3 * Rate)
            {
                RidgeStop(worker);
                ReleaseTask(worker);
                return;
            }
            if (worker.Path?.Count > 0) return;
            var wreck = wrecks[index];
            if (!AtWreck(worker, wreck, worker.Capturing) ||
                (worker.Capturing ? !wreck.Reusable : wreck.Amount <= 0))
            {
                ReleaseTask(worker);
                return;
            }
            if (worker.Capturing)
            {
                Assemble(worker, wreck, index);
                return;
            }
            if (worker.WorkTicks == 0)
            {
                worker.WorkTicks = Config.SalvageTicks;
                worker.GatherLoad = VeteranBonus(worker, Config.Load(false));
            }
            if (--worker.WorkTicks > 0) return;

            // Reserve an ordinary unloading face before lifting the load.
            // This node identifies a lane, never an ore extraction.
            int node = RidgeLayout.HomeNode(homePads[seat]);
            int slot = layout.FreePlacement ? -1 : RidgeLane(worker, node);
            // A fully staffed home pit may already hold all of its berths.
            // Try the other receiving face without reading hidden ore totals.
            for (int i = 0; !layout.FreePlacement && slot < 0 && i < layout.DrySites; ++i)
            {
                var site = layout.Site(i);
                if (site.Seat != seat || site.Type == 0 || RidgeLayout.IsRare(site.Type) ||
                    !layout.Active(Config, i)) continue;
                node = i;
                slot = RidgeLane(worker, node);
            }
            if (!layout.FreePlacement && slot < 0)
            {
                worker.Standby = Standby.NoLane;
                worker.WorkTicks = 1;
                return;
            }
            worker.Scrap = worker.Cargo = Math.Min(wreck.Amount, worker.GatherLoad);
            worker.CargoKind = worker.WreckId = worker.GatherLoad = 0;
            worker.LoadNode = worker.NodeId = node;
            worker.Slot = slot;
            worker.DropOnly=layout.FreePlacement;
            wreck.Amount -= worker.Scrap;
            wreck.Reusable = false;
            if (wreck.Amount == 0) wrecks.RemoveAt(index);
            else wrecks[index] = wreck;
            CloseClaim(worker, wreck.Id);
            RidgeReturn(worker);
        }

        // RidgeWork has verified a living receiver and the physical arrival
        // at its assigned face. Recovered fabrication stock bypasses refining
        // and never counts as newly extracted material for research.
        private void GridDeposit(Unit worker)
        {
            stock[worker.Seat] += worker.Scrap;
            salvaged[worker.Seat] += worker.Scrap;
            worker.Scrap = worker.Cargo = worker.CargoKind = 0;
            worker.LoadNode = -1;
            RidgeCredit(worker);
            ReleaseTask(worker);
        }

        private Wreck[] VisibleWrecks(int seat,bool all,MapSight eyes)
        {
            List<Wreck>? visible=null;
            foreach(var w in wrecks)
                if(all || SeesPoint(seat,w.X,w.Y,eyes)) (visible??=new List<Wreck>()).Add(w);
            return visible?.ToArray() ?? Array.Empty<Wreck>();
        }

        // Capture the administrative preview once per owner. Full and seat
        // zero share this budget but have different salvage visibility.
        private readonly struct GridForecast
        {
            private readonly int priority,salvaged,power,demand,used,compute,requested,assigned;
            private readonly Dictionary<int,byte>? held;
            private readonly Dictionary<int,int>? partners;
            private readonly Dictionary<int,(int Wreck,bool Capturing)>? recovery;

            internal GridForecast(Duel game,int seat,Dictionary<int,(int Wreck,bool Capturing)>? captured,bool staged,SurveyCost? cost=null)
            {
                var budget=game.gridPreview;
                game.GridBudgetFor(seat,budget,cost);
                priority=game.gridPriority[seat];
                salvaged=game.salvaged[seat];
                power=budget.PowerSupply; demand=budget.PowerDemand; used=budget.PowerUsed;
                compute=budget.ComputeSupply; requested=budget.ComputeDemand; assigned=budget.ComputeUsed;
                held=budget.Held.Count==0 ? null : new Dictionary<int,byte>(budget.Held);
                partners=game.ClinicPartners(seat,cost);
                recovery=captured;
                if(staged) return;
                foreach(var actor in game.units.ForSeat(seat).Actors)
                {
                    if(actor.State!=Work.Salvage) continue;
                    recovery??=new Dictionary<int,(int,bool)>();
                    recovery[actor.Id]=(actor.WreckId,actor.Capturing);
                }
            }

            private static bool Same<T>(Dictionary<int,T>? a,Dictionary<int,T>? b) where T:IEquatable<T>
            {
                if(a==b) return true;
                if(a==null || b==null || a.Count!=b.Count) return false;
                foreach(var p in a) if(!b.TryGetValue(p.Key,out var value) || !p.Value.Equals(value)) return false;
                return true;
            }

            internal bool Matches(in GridForecast other) =>
                Same(held,other.held) && Same(partners,other.partners) && Same(recovery,other.recovery);
            internal bool HasSalvage => recovery!=null;

            internal void Apply(DuelView v,bool shared)
            {
                v.GridPriority=priority; v.Salvaged=salvaged;
                v.PowerSupply=power; v.PowerDemand=demand; v.PowerUsed=used;
                v.ComputeSupply=compute; v.ComputeDemand=requested; v.ComputeUsed=assigned;
                if(held==null && partners==null && recovery==null) return;
                for(int i=0;i<v.Contacts.Length;i++)
                {
                    var c=v.Contacts[i];
                    if(c.Seat!=v.Seat) continue;
                    byte paused=0;
                    if((held==null || !held.TryGetValue(c.Id,out paused)) &&
                        c.Kind!=Hull.Clinic && c.State!=Work.Salvage) continue;
                    c=v.EditContact(i,shared);
                    c.GridHeld=paused;
                    if(c.Kind==Hull.Clinic && partners!=null && partners.TryGetValue(c.Id,out int partner))
                        ClinicStatus(c,paused,partner);
                    if(c.State!=Work.Salvage) continue;
                    var worker=recovery![c.Id];
                    SalvageStatus(c,worker.Wreck,worker.Capturing,v.Wrecks);
                }
            }

            internal static void ClinicStatus(Contact c,byte held,int partner)
            {
                var detail=c.Detail;
                detail.Offline=held!=0;
                detail.Partner=partner;
                c.Detail=detail;
            }

            internal static void SalvageStatus(Contact c,int id,bool capturing,ReportRows<Wreck> wrecks)
            {
                foreach(var w in wrecks)
                    if(w.Id==id)
                    {
                        c.WreckId=w.Id;
                        c.Capturing=capturing;
                        return;
                    }
                c.State=Work.Idle;
                c.WorkTicks=0;
                c.TargetX=c.X;
                c.TargetY=c.Y;
            }
        }
    }
}
