#nullable enable
using System;

namespace Crossing
{
    // Project 1 or 2 fits the first depot. Project 3 uses that doctrine for
    // siege production. An individual match never mutates a shared preset.
    public static class RidgeAdvance
    {
        public const int Optics=4, Tools=5, Network=6, LastProject=Network;

        // Only these three modifiers change a hull's sensor. A stationary
        // scout gains exactly one optics fitting, including its rounding.
        private const int Enhanced=RidgeConfig.RoleCount,Combined=Enhanced+1,Linked=Combined+1,
            Unknown=Linked+1,Variants=Unknown+1;
        internal const int SensorCount=Variants*RidgeTactics.Phases;
        private static int Variant(Side side,Hull kind,int fit,bool linked,bool deployed)
        {
            if(kind==Hull.Scout)
            {
                if(fit==Optics) return deployed ? Combined : Enhanced;
                if(deployed) return Enhanced;
            }
            if(kind==Hull.Depot && linked && side==Side.FarShore) return Linked;
            // Preserve the catalogue's fixed sight for an unknown hull.
            return (int)kind<RidgeConfig.RoleCount ? (int)kind : Unknown;
        }

        // A published sensor retains only values. It cannot keep a chain of
        // earlier rules alive. Position, grants, blockers and grade stay live.
        internal sealed class Sensor
        {
            internal readonly int Key;
            internal readonly RidgeTactics.SightRange Range;
            internal int Radius => Range.Radius;
            private static Hull Role(int variant) => variant switch
            {
                Enhanced or Combined => Hull.Scout, Linked => Hull.Depot, _ => (Hull)variant
            };
            private static int Gain(RidgeConfig rules,int variant) => variant switch
            {
                Enhanced => rules.OpticsPercent, Combined => 2*rules.OpticsPercent,
                Linked => rules.NetworkPercent, _ => 0
            };

            internal Sensor(RidgeConfig rules,int key)
            {
                Key=key;
                int variant=key%Variants;
                int fitted=(rules.Sight(Role(variant))*(100+Gain(rules,variant))+50)/100;
                int light=RidgeTactics.PhaseLight(rules,key/Variants);
                Range=new RidgeTactics.SightRange(rules,RidgeTactics.Lit(fitted,light));
            }

            internal bool Reusable(RidgeConfig before,RidgeConfig after,Hull? changedSight)
            {
                int variant=Key%Variants,phase=Key/Variants;
                return Role(variant)!=changedSight && Gain(before,variant)==Gain(after,variant) &&
                    RidgeTactics.PhaseLight(before,phase)==RidgeTactics.PhaseLight(after,phase);
            }
        }

        internal static Sensor Observe(RidgeConfig cfg,int tick,Side side,Hull kind,int fit,bool linked,bool deployed=false)
        {
            int key=cfg.SensorPhase(tick)*Variants+Variant(side,kind,fit,linked,deployed);
            return cfg.SensorAt(key);
        }
        public static int Sight(DuelView v,Hull kind) =>
            Observe(v.Config,v.Tick,v.Own,kind,v.Fit,v.NetworkActive).Radius;
        internal static Sensor? Observe(DuelView v,Contact observer) => observer.Seat!=v.Seat ? null :
            Observe(v.Config,v.Tick,v.Own,observer.Kind,v.Fit,v.NetworkActive,observer.Detail.Deployed);
        public static int Sight(DuelView v,Contact observer) => Observe(v,observer)?.Radius ?? 0;
        public static string Name(Side side, int project) => project switch
        {
            1 => side == Side.Custodians ? "Mutual aid" : "Light frames",
            2 => side == Side.Custodians ? "Local reserve" : "Deep footings",
            3 => "Siege works",
            Optics => "Optics", Tools => "Tools",
            Network => side==Side.FarShore ? "Watch link" : "Care link",
            _ => "Field works"
        };
        public static string Benefit(Side side, int project) => project switch
        {
            1 => side == Side.Custodians ? "Faster repairs · shared power" : "Faster workers and packing",
            2 => side == Side.Custodians ? "Guards train faster · battery" : "Tougher HQ · guns · longer runs",
            3 => "Unlock heavy training",
            Optics => "Scout sight", Tools => "Faster gathering",
            Network => side==Side.FarShore ? "Linked depot sight" : "Faster field repairs",
            _ => ""
        };
        internal static bool Train(RidgeConfig c, bool siege, Hull producer, Hull kind) =>
            c.CanTrain(producer,kind) && (kind != Hull.Heavy || siege || !c.Progression);
        public static bool CanTrain(DuelView v,Hull producer,Hull kind) =>
            Train(v.Config, v.Siege, producer, kind);

        // Report exclusions before starting. A live match can still have
        // grandfathered orders, so the actual order uses its current sites.
        public static string SetupExclusions(RidgeConfig config)
        {
            string text = "";
            void Add(string name) => text += (text.Length == 0 ? "" : " · ") + name;
            if (!config.Progression) Add("Research");
            else if (config.BuildingLimit(Hull.Depot) < 2) Add("Depot links");
            var support = new RidgeDesigns.Support();
            foreach (var design in RidgeDesigns.All)
                for (int i = 0; i < config.BuildingLimit(design.Kind); i++)
                    support.Add(design.Kind, true);
            foreach (var design in RidgeDesigns.All)
                if (RidgeDesigns.Landmark(design.Kind) && support.Reason(design.Kind, default, true) != "")
                    Add(design.Name);
            return text;
        }

        public static RidgeStudy StudyAt(DuelView v, Contact site)
        {
            if (site.Seat != v.Seat || site.Kind != Hull.Depot) return default;
            if (v.Layout.WorldScale) return site.Lab;
            return v.ResearchSite != site.Id ? default : new RidgeStudy
            {
                Id = v.Research, Left = v.ResearchTicks, Total = v.ResearchTotal,
                Paid = v.StudyPaidAlloy, PaidRare = v.StudyPaidRare
            };
        }

        // Doctrine and equipment each make a single choice. Different
        // facilities can work on unrelated subjects after doctrine.
        public static bool SameSubject(int left, int right) => left == right ||
            left is 1 or 2 && right is 1 or 2 ||
            left is Optics or Tools && right is Optics or Tools;

        // Lowering a live limit preserves paid dispatches and foundations.
        // Their owners can still complete a second depot under the new cap.
        public static string NetworkRequirement(DuelView v) => NetworkRequirement(new RuleQuery(v));
        private static string NetworkRequirement(RuleQuery v)
        {
            if (v.NetworkReady) return "";
            int cap=v.Config.BuildingLimit(Hull.Depot);
            if (v.Layout.FreePlacement && cap<2 && RidgeSiting.Count(v,Hull.Depot)<2)
                return $"Needs 2 depots · limit {cap}";
            return "Complete two depots";
        }
        public static bool CanStudy(DuelView v,Contact site,int project) => Need(v,site,project).Length == 0;
        public static string Need(DuelView v,Contact site,int project) =>
            Need(new RuleQuery(v),site,project,v.Doctrine,v.Stock,v.Rare);

        // Victory may reserve a prospective recruit and doctrine. Only this
        // quote sees those balances. Never mutate the host or a private view.
        internal static string Need(RuleQuery v,Contact site,int project,int doctrine,int alloy,int rare)
        {
            RidgeConfig c=v.Config;
            if (!c.Progression || project < 1 || project > LastProject) return "Research disabled";
            var producer = new RidgeProducer(v.Seat, site);
            if (!producer.CanStudy) return "Complete a depot";
            if ((project==3 && v.Siege) || (project<=2 && doctrine!=0) ||
                project==v.Fit || (project==Network && v.NetworkBuilt)) return "Already fitted";
            if (!v.Layout.WorldScale && v.Research!=0) return "Study in progress";
            if (v.Layout.WorldScale)
            {
                if (site.Lab.Id != 0) return "Depot already studying";
                if (v.Studying(project)) return "Subject already in progress";
            }
            if (project>=3 && doctrine==0) return "Choose a doctrine";
            if (project==Network && !v.NetworkReady) return NetworkRequirement(v);
            if (producer.HasJobs) return "Finish recruitment";
            if (v.Delivered<c.RequiredAlloy(project) || v.DeliveredRare<c.RequiredRare(project))
                return $"Deliver {c.RequiredAlloy(project)} alloy and {c.RequiredRare(project)} rare";
            if (alloy<c.ProjectAlloy(project) || rare<c.ProjectRare(project))
                return "More stock needed";
            return "";
        }
    }

    internal readonly partial struct RuleQuery
    {
        internal bool Siege => game!=null ? game.StudyStatus(Seat).Siege : view!.Siege;
        internal bool NetworkReady => game!=null ? game.LinkedSites(Seat) : view!.NetworkReady;
        internal bool NetworkBuilt => game!=null ? game.StudyStatus(Seat).Linked : view!.NetworkBuilt;
        internal int Research => game!=null ? game.StudyStatus(Seat).Id : view!.Research;
        internal int Fit => game!=null ? game.StudyStatus(Seat).Fit : view!.Fit;
        internal int Delivered => game!=null ? game.StudyStatus(Seat).Delivered : view!.Delivered;
        internal int DeliveredRare => game!=null ? game.StudyStatus(Seat).Rare : view!.DeliveredRare;

        internal bool Studying(int project)
        {
            if(game!=null) return game.Studying(Seat,project);
            foreach(var c in view!.Contacts)
                if(c.Seat==Seat && c.Lab.Id!=0 && RidgeAdvance.SameSubject(c.Lab.Id,project)) return true;
            return false;
        }
    }

    public sealed partial class Duel
    {
        internal (bool Siege,bool Linked,int Id,int Fit,int Delivered,int Rare) StudyStatus(int seat)
        {
            var s=study[seat];
            return (s.Siege,s.Linked,s.Id,s.Fit,s.Delivered,s.Rare);
        }

        internal bool Studying(int seat,int project)
        {
            foreach(var depot in units.ForSeat(seat).Depots)
                if(depot.Health>0 && depot.Lab.Id!=0 && RidgeAdvance.SameSubject(depot.Lab.Id,project)) return true;
            return false;
        }

        private sealed class Study
        {
            internal int Paid, PaidRare;
            internal int Id, Site=-1, Left, Total, Branch, Delivered, Rare;
            internal bool Siege, Linked;
            internal int Fit;
            internal void Clear() { Paid=PaidRare=Id=Left=Total=0; Site=-1; }
        }
        private readonly Study[] study;
        // Count distinct completed depots. On freely sited maps a rebuilt
        // depot can rejoin a link, but cannot inherit a dead lab's study.
        internal bool LinkedSites(int seat) => LinkedSites(seat,null);
        private bool LinkedSites(int seat,SurveyCost? cost)
        {
            cost??=RefreshCost;
            int bit=1<<seat;
            if(cost!=null && (cost.CheckedLinks&bit)!=0) return (cost.ReadyLinks&bit)!=0;
            if(cost!=null) CountQuery(ref cost.Queries.LinkChecks);
            int first=-1;
            bool ready=false;
            foreach(var u in units.ForSeat(seat,cost).Depots)
            {
                if(cost!=null) cost.Queries.LinkRows++;
                if(u.Health<=0 || u.BuildTicks!=0) continue;
                int key=layout.FreePlacement ? u.Id : u.Pad;
                if(key<0) continue;
                if(first>=0 && key!=first) { ready=true; break; }
                first=key;
            }
            if(cost!=null)
            {
                cost.CheckedLinks|=bit;
                if(ready) cost.ReadyLinks|=bit;
            }
            return ready;
        }

        private bool NetworkOn(int seat,SurveyCost? cost=null) => study[seat].Linked && LinkedSites(seat,cost);

        private int FieldStatus(Unit site,SurveyCost? cost=null)
        {
            if(site.Kind!=Hull.Depot || site.BuildTicks!=0) return 0;
            if(cost!=null && cost.DepotStage>=0) return cost.DepotStage;
            int stage=NetworkStage(site.Seat,cost);
            if(cost!=null)
            {
                CountQuery(ref cost.Queries.Stages);
                cost.DepotStage=stage;
            }
            return stage;
        }

        // Every finished depot of the same owner reports the same network.
        private int NetworkStage(int seat,SurveyCost? cost)
        {
            var s=study[seat];
            if(s.Linked) return NetworkOn(seat,cost) ? 3 : 4;
            if(layout.WorldScale && s.Id!=0)
            {
                foreach(var other in units.ForSeat(seat,cost).Depots)
                {
                    if(cost!=null) CountQuery(ref cost.Queries.LabRows);
                    if(other.Lab.Id==RidgeAdvance.Network)
                        return LinkedSites(seat,cost) && GridRuns(other) ? 1 : 2;
                }
                return 0;
            }
            if(s.Id!=RidgeAdvance.Network) return 0;
            var lab=units.Lookup(s.Site,cost);
            return lab!=null && LinkedSites(seat,cost) && GridRuns(lab) ? 1 : 2;
        }

        private RidgeAdvance.Sensor FieldSensor(Unit observer,bool fullDay=false,SurveyCost? cost=null) =>
            RidgeAdvance.Observe(Config,fullDay?0:Tick,sides[observer.Seat],observer.Kind,study[observer.Seat].Fit,
                observer.Kind==Hull.Depot && NetworkOn(observer.Seat,cost),observer.Detail.Deployed);
        private int FieldSight(Unit observer,bool fullDay=false,SurveyCost? cost=null) =>
            FieldSensor(observer,fullDay,cost).Radius;

        private static int FasterCycle(int ticks,int percent) =>
            Math.Max(1,(ticks*100+(100+percent)/2)/(100+percent));

        private bool StartStudy(Unit site,int project)
        {
            if (site.Kind!=Hull.Depot || project<1 || project>RidgeAdvance.LastProject) return false;
            int seat=site.Seat;
            var v=new RuleQuery(this,seat);
            var owner=v.Contact(site.Id);
            if (owner==null || RidgeAdvance.Need(v,owner,project,v.Doctrine,v.Stock,v.Rare)!="") return false;
            int duration=Config.ProjectTicks(project);
            var ticket = new RidgeStudy { Id = project, Left = duration, Total = duration,
                Paid = Config.ProjectAlloy(project), PaidRare = Config.ProjectRare(project) };
            stock[seat]-=ticket.Paid;
            rare[seat]-=ticket.PaidRare;
            if (layout.WorldScale)
            {
                site.Lab = ticket;
                RefreshStudy(seat);
            }
            else DescribeStudy(study[seat], site.Id, ticket);
            return true;
        }

        private static void DescribeStudy(Study summary, int site, RidgeStudy ticket)
        {
            summary.Id=ticket.Id;
            summary.Site=site;
            summary.Left=ticket.Left;
            summary.Total=ticket.Total;
            summary.Paid=ticket.Paid;
            summary.PaidRare=ticket.PaidRare;
        }

        // Older UI and AI read the first active project. New matches always
        // progress and refund the original ticket on the individual depot.
        private void RefreshStudy(int seat)
        {
            foreach (var u in units.ForSeat(seat).Depots)
                if (u.Health > 0 && u.Lab.Id != 0)
                {
                    DescribeStudy(study[seat], u.Id, u.Lab);
                    return;
                }
            study[seat].Clear();
        }

        private bool CancelStudy(Unit site)
        {
            if (layout.WorldScale)
            {
                if (site.Lab.Id == 0) return false;
                stock[site.Seat] += site.Lab.Paid;
                rare[site.Seat] += site.Lab.PaidRare;
                site.Lab = default;
                RefreshStudy(site.Seat);
                return true;
            }
            var current=study[site.Seat];
            if (current.Site!=site.Id || current.Id==0) return false;
            // Refund exactly the original fee even after live tuning.
            stock[site.Seat]+=current.Paid;
            rare[site.Seat]+=current.PaidRare;
            current.Clear();
            return true;
        }
        private void AdvanceStudy(int seat)
        {
            var current=study[seat];
            if (current.Id==0) return;
            if (layout.WorldScale)
            {
                foreach (var lab in units.ForSeat(seat).Depots)
                {
                    if (lab.Lab.Id == 0 || lab.Health <= 0 || !GridRuns(lab) ||
                        lab.Lab.Id == RidgeAdvance.Network && !LinkedSites(seat)) continue;
                    var ticket=lab.Lab;
                    ticket.Left--;
                    lab.Lab=ticket;
                    if (ticket.Left > 0) continue;
                    CompleteStudy(seat, lab.Lab.Id);
                    lab.Lab = default;
                }
                RefreshStudy(seat);
                return;
            }
            var site=Find(current.Site);
            if (site==null) { current.Clear(); return; }
            if (!GridRuns(site) || (current.Id==RidgeAdvance.Network && !LinkedSites(seat))) return;
            if (--current.Left>0) return;
            CompleteStudy(seat, current.Id);
            current.Clear();
        }
        private void CompleteStudy(int seat, int project)
        {
            var current = study[seat];
            if (project==3) current.Siege=true;
            else if (project==RidgeAdvance.Network) current.Linked=true;
            else if (project==RidgeAdvance.Optics || project==RidgeAdvance.Tools) current.Fit=project;
            else
            {
                current.Branch=project;
                foreach (var u in units) if (u.Seat==seat) RidgeApplyStats(u);
                ShelterRetune();
            }
        }
        private static int Boost(int value,int percent) => (value*(100+percent)+50)/100;
        private int Faster(int seat,Side side,int branch,int ticks) =>
            sides[seat]==side && study[seat].Branch==branch ?
            FasterCycle(ticks,Config.DoctrinePercent) : ticks;
        private void RidgeCredit(Unit u)
        {
            if(Config.Progression) CrewCredit(u);
        }
        private int VeteranBonus(Unit u,int amount) => Boost(amount,Config.VeteranPercent*u.Veteran);
    }
}
