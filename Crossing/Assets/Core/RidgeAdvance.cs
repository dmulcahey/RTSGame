#nullable enable
using System;

namespace Crossing
{
    // Project 1 or 2 fits the first depot. Project 3 uses that doctrine for
    // siege production. An individual match never mutates a shared preset.
    public static class RidgeAdvance
    {
        public const int Optics=4, Tools=5, Network=6, LastProject=Network;

        // A fitting changes future work or legal sight. It never changes the
        // branch, resets earned qualifications, or re-quotes work in flight.
        internal static int Sight(RidgeConfig cfg, Side side, Hull kind, int fit, bool linked, bool deployed=false)
        {
            int pct=kind==Hull.Scout && fit==Optics ? cfg.OpticsPercent :
                linked && kind==Hull.Depot && side==Side.FarShore ? cfg.NetworkPercent : 0;
            // A stationary field report adds the same configured gain as
            // fitted optics. Apply both to base sight before light and grade.
            if(kind==Hull.Scout && deployed) pct+=cfg.OpticsPercent;
            return (cfg.Sight(kind)*(100+pct)+50)/100;
        }
        public static int Sight(DuelView v,Hull kind) => RidgeTactics.Ambient(v.Config,v.Tick,Sight(v.Config,v.Own,kind,v.Fit,v.NetworkActive));
        public static int Sight(DuelView v,Contact observer) => observer.Seat!=v.Seat ? 0 :
            RidgeTactics.Ambient(v.Config,v.Tick,Sight(v.Config,v.Own,observer.Kind,v.Fit,
                v.NetworkActive,observer.Detail.Deployed));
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
        public static string NetworkRequirement(DuelView v)
        {
            if (v.NetworkReady) return "";
            int cap=v.Config.BuildingLimit(Hull.Depot);
            if (v.Layout.FreePlacement && cap<2 && RidgeSiting.Count(v,Hull.Depot)<2)
                return $"Needs 2 depots · limit {cap}";
            return "Complete two depots";
        }
        public static bool CanStudy(DuelView v,Contact site,int project) => Need(v,site,project).Length == 0;
        public static string Need(DuelView v,Contact site,int project)
        {
            RidgeConfig c=v.Config;
            if (!c.Progression || project < 1 || project > LastProject) return "Research disabled";
            var producer = new RidgeProducer(v.Seat, site);
            if (!producer.CanStudy) return "Complete a depot";
            if ((project==3 && v.Siege) || (project<=2 && v.Doctrine!=0) ||
                project==v.Fit || (project==Network && v.NetworkBuilt)) return "Already fitted";
            if (!v.Layout.WorldScale && v.Research!=0) return "Study in progress";
            if (v.Layout.WorldScale)
            {
                if (site.Lab.Id != 0) return "Depot already studying";
                foreach (var other in v.Units)
                    if (other.Seat == v.Seat && other.Lab.Id != 0 && SameSubject(other.Lab.Id, project))
                        return "Subject already in progress";
            }
            if (project>=3 && v.Doctrine==0) return "Choose a doctrine";
            if (project==Network && !v.NetworkReady) return NetworkRequirement(v);
            if (producer.HasJobs) return "Finish recruitment";
            if (v.Delivered<c.RequiredAlloy(project) || v.DeliveredRare<c.RequiredRare(project))
                return $"Deliver {c.RequiredAlloy(project)} alloy and {c.RequiredRare(project)} rare";
            if (v.Stock<c.ProjectAlloy(project) || v.Rare<c.ProjectRare(project))
                return "More stock needed";
            return "";
        }
    }

    public sealed partial class Duel
    {
        private sealed class Study
        {
            internal int Paid, PaidRare;
            internal int Id, Site=-1, Left, Total, Branch, Delivered, Rare;
            internal bool Siege, Linked;
            internal int Fit;
            internal void Clear() { Paid=PaidRare=Id=Left=Total=0; Site=-1; }
        }
        private readonly Study[] study = { new Study(),new Study() };
        // Count distinct completed depots. On freely sited maps a rebuilt
        // depot can rejoin a link, but cannot inherit a dead lab's study.
        private bool LinkedSites(int seat)
        {
            int first=-1;
            foreach(var u in units)
            {
                if(u.Seat!=seat || u.Kind!=Hull.Depot || u.Health<=0 || u.BuildTicks!=0) continue;
                int key=layout.FreePlacement ? u.Id : u.Pad;
                if(key<0) continue;
                if(first>=0 && key!=first) return true;
                first=key;
            }
            return false;
        }

        private bool NetworkOn(int seat) => study[seat].Linked && LinkedSites(seat);
        private int FieldStatus(Unit site)
        {
            if(site.Kind!=Hull.Depot || site.BuildTicks!=0) return 0;
            var s=study[site.Seat];
            if(s.Linked) return NetworkOn(site.Seat) ? 3 : 4;
            if(layout.WorldScale && s.Id!=0)
            {
                foreach(var other in units)
                    if(other.Seat==site.Seat && other.Lab.Id==RidgeAdvance.Network)
                        return LinkedSites(site.Seat) && GridRuns(other) ? 1 : 2;
                return 0;
            }
            if(s.Id!=RidgeAdvance.Network) return 0;
            var lab=Find(s.Site);
            return lab!=null && LinkedSites(site.Seat) && GridRuns(lab) ? 1 : 2;
        }

        private int FieldSight(Unit observer,bool fullDay=false) =>
            RidgeTactics.Ambient(Config,fullDay?0:Tick,
            RidgeAdvance.Sight(Config,sides[observer.Seat],observer.Kind,study[observer.Seat].Fit,
                observer.Kind==Hull.Depot && NetworkOn(observer.Seat),observer.Detail.Deployed));

        private static int FasterCycle(int ticks,int percent) =>
            Math.Max(1,(ticks*100+(100+percent)/2)/(100+percent));

        private bool StartStudy(Unit site,int project)
        {
            if (site.Kind!=Hull.Depot || project<1 || project>RidgeAdvance.LastProject) return false;
            int seat=site.Seat;
            var v=RidgeView(seat);
            var owner=Array.Find(v.Units, c => c.Id==site.Id);
            if (owner==null || !RidgeAdvance.CanStudy(v,owner,project)) return false;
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
            foreach (var u in units)
                if (u.Seat == seat && u.Health > 0 && u.Lab.Id != 0)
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
                foreach (var lab in units)
                {
                    if (lab.Seat != seat || lab.Lab.Id == 0 || lab.Health <= 0 || !GridRuns(lab) ||
                        lab.Lab.Id == RidgeAdvance.Network && !LinkedSites(seat)) continue;
                    if (--lab.Lab.Left > 0) continue;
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
