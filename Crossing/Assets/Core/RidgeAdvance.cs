#nullable enable
using System;

namespace Crossing
{
    // Public on a visible depot. The research ticket, payer and elapsed
    // progress never travel in this byte. These are frozen wire values.
    public enum DepotState : byte
    {
        None=0, Linking=1, LinkHeld=2, Linked=3, Offline=4
    }

    // Project 1 or 2 fits the first depot. Project 3 uses that doctrine for
    // siege production. An individual match never mutates a shared preset.
    public static class RidgeAdvance
    {
        public const int Optics=4, Tools=5, Network=6, LastProject=Network;

        public static bool ValidDepotState(DepotState state,Hull kind,int buildTicks) => state switch
        {
            DepotState.None => true,
            DepotState.Linking or DepotState.LinkHeld or DepotState.Linked or DepotState.Offline
                => kind==Hull.Depot && buildTicks==0,
            _ => false
        };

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

        // Only HQs and depots supply compute. Maximize the specified output
        // within one pool, counting grandfathered facilities before new ones.
        private static int SupplyCeiling(RidgeConfig c,int sites,int baseYield,int depotYield,
            int heldBases,int heldDepots,int requiredDepots)
        {
            int slots=Math.Max(sites,heldBases+heldDepots);
            int labs=Math.Max(requiredDepots,heldDepots);
            if (slots<heldBases+labs || labs>Math.Max(heldDepots,c.BuildingLimit(Hull.Depot))) return -1;
            int spare=slots-heldBases-labs;
            int moreBases=Math.Max(0,c.BuildingLimit(Hull.Base)-heldBases);
            int moreLabs=Math.Max(0,c.BuildingLimit(Hull.Depot)-labs);
            int bases=baseYield>depotYield ? Math.Min(spare,moreBases) :
                Math.Min(moreBases,Math.Max(0,spare-moreLabs));
            int depots=Math.Min(spare-bases,moreLabs);
            return checked((heldBases+bases)*baseYield+(labs+depots)*depotYield);
        }

        // Founding research needs a depot alongside the opening HQ. A link
        // can also operate after losing that HQ, since a depot sustains a
        // seat. A depot covers StudyPower over its permitted range.
        private const int LinkDepots=2;
        private static int StudyCeiling(RidgeConfig c,bool link=false,int? heldBases=null,int heldDepots=0) =>
            SupplyCeiling(c,c.SiteLimit,c.BaseCompute,c.DepotCompute,
                heldBases??(link ? 0 : 1),heldDepots,link ? LinkDepots : 1);

        public static string StudySetupIssue(RidgeConfig c)
        {
            if (!c.Progression) return "";
            int ceiling=StudyCeiling(c);
            if (ceiling<0) return "Research needs sites for an HQ and a depot";
            return ceiling<c.StudyCompute ? $"Research needs {c.StudyCompute} compute · rules allow {ceiling}" : "";
        }

        private static bool LandmarkPossible(RidgeConfig c,Hull kind,bool paired)
        {
            // A support plant and both assembly stations must coexist with
            // a surviving HQ, tower or depot. An HQ or depot can sustain the
            // seat and supply the recruit's compute in every legal preset.
            bool civic=kind==Hull.Procession;
            Hull support=civic ? Hull.Clinic : Hull.Radiator;
            Hull station=civic ? Hull.Substation : Hull.Crane;
            int remaining=c.SiteLimit-1-RidgeDesigns.LandmarkProducers;
            if(remaining<1 || c.BuildingLimit(support)<1 ||
                c.BuildingLimit(station)<RidgeDesigns.LandmarkProducers) return false;
            int power=SupplyCeiling(c,remaining,c.BasePower,c.DepotPower,0,0,0);
            // An isolated commissioned works can supply its full output.
            // Do not assume siting, current outages or competing loads persist.
            if(CampusReport.Enabled(paired,c)) power=checked(power+c.WorksPower);
            if(!civic) return power>=c.TrainPower;
            // Local reserve can charge while production is paused. It still
            // requires surplus above the clinic's own draw to store any power.
            return power>=c.TrainPower+c.ClinicPower ||
                c.Progression && power>c.ClinicPower && power>=c.TrainPower;
        }

        // Report exclusions before starting. Live changes preserve paid work.
        public static string SetupExclusions(RidgeConfig config,bool paired)
        {
            string text = "";
            void Add(string name) => text += (text.Length == 0 ? "" : " · ") + name;
            string issue=StudySetupIssue(config);
            if (!config.Progression) Add("Research");
            else if (issue.Length!=0) Add(issue);
            else if (StudyCeiling(config,link:true)<config.StudyCompute) Add("Depot links");
            foreach (var design in RidgeDesigns.All)
                if (RidgeDesigns.Landmark(design.Kind) && (issue.Length!=0 || !LandmarkPossible(config,design.Kind,paired)))
                    Add(design.Name);
            return text;
        }

        public static RidgeStudy StudyAt(DuelView v, Contact site)
        {
            // A held ticket stays valid in its own report after a newer
            // publication cancels it. Never lend it to that new report.
            if (site.Seat != v.Seat || site.Kind != Hull.Depot ||
                !ReferenceEquals(site,v.ReportedContact(site.Id))) return default;
            return site.Lab;
        }

        // Doctrine and equipment each make a single choice. Different
        // facilities can work on unrelated subjects after doctrine.
        public static bool SameSubject(int left, int right) => left == right ||
            left is 1 or 2 && right is 1 or 2 ||
            left is Optics or Tools && right is Optics or Tools;

        // Reports and checkpoints can contain several paid labs. Apply
        // the same subject exclusion as admission across their active rows.
        internal static bool TryClaimSubject(ref int claimed,int project)
        {
            if(project<1 || project>LastProject) return false;
            for(int id=1;id<=LastProject;id++)
                if((claimed&(1<<id))!=0 && SameSubject(id,project)) return false;
            claimed|=1<<project;
            return true;
        }

        // Lowering a live limit preserves paid dispatches and foundations.
        // Their owners can still complete a second depot under the new cap.
        public static string NetworkRequirement(DuelView v) => NetworkRequirement(new RuleQuery(v));
        private static string NetworkRequirement(RuleQuery v)
        {
            if (v.NetworkReady) return "";
            int cap=v.Config.BuildingLimit(Hull.Depot);
            if (v.Layout.FreePlacement && cap<LinkDepots && RidgeSiting.Count(v,Hull.Depot)<LinkDepots)
                return $"Needs {LinkDepots} depots · limit {cap}";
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
            if (!producer.CanStudy || !v.IncludesStudyContact(site)) return "Complete a depot";
            if ((project==3 && v.Siege) || (project<=2 && doctrine!=0) ||
                project==v.Fit || (project==Network && v.NetworkBuilt)) return "Already fitted";
            if (site.Lab.Id != 0) return "Depot already studying";
            if (v.Studying(project)) return "Subject already in progress";
            if (project>=3 && doctrine==0) return "Choose a doctrine";
            if (project==Network && !v.NetworkReady) return NetworkRequirement(v);
            if (producer.HasJobs) return "Finish recruitment";
            // Solo can deliberately lower limits during play. Count retained
            // buildings, foundations and paid dispatches before refusing a new
            // project. A recoverable shortage still allows a held ticket.
            bool link=project==Network;
            if (StudyCeiling(c,link)<c.StudyCompute &&
                StudyCeiling(c,link,RidgeSiting.Count(v,Hull.Base),RidgeSiting.Count(v,Hull.Depot))<c.StudyCompute)
                return link ? $"Depot links need {c.StudyCompute} compute" : StudySetupIssue(c);
            if (v.Delivered<c.RequiredAlloy(project) || v.DeliveredRare<c.RequiredRare(project))
                return $"Deliver {c.RequiredAlloy(project)} alloy and {c.RequiredRare(project)} rare";
            if (alloy<c.ProjectAlloy(project) || rare<c.ProjectRare(project))
                return "More stock needed";
            return "";
        }
    }

    internal readonly partial struct RuleQuery
    {
        // A live caller resolves its producer synchronously from this query.
        // A report quote must use the producer row from the same report.
        internal bool IncludesStudyContact(Contact site) =>
            view==null || ReferenceEquals(site,view.ReportedContact(site.Id));

        internal bool Siege => game!=null ? game.StudyStatus(Seat).Siege : view!.Siege;
        internal bool NetworkReady => game!=null ? game.LinkedSites(Seat) : view!.NetworkReady;
        internal bool NetworkBuilt => game!=null ? game.StudyStatus(Seat).Linked : view!.NetworkBuilt;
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
        internal (bool Siege,bool Linked,int Fit,int Delivered,int Rare) StudyStatus(int seat)
        {
            var s=study[seat];
            return (s.Siege,s.Linked,s.Fit,s.Delivered,s.Rare);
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

        private DepotState FieldStatus(Unit site,SurveyCost? cost=null)
        {
            if(site.Kind!=Hull.Depot || site.BuildTicks!=0) return DepotState.None;
            if(cost?.DepotStage is DepotState cached) return cached;
            var stage=NetworkStage(site.Seat,cost);
            if(cost!=null)
            {
                CountQuery(ref cost.Queries.Stages);
                cost.DepotStage=stage;
            }
            return stage;
        }

        // Every finished depot of the same owner reports the same network.
        private DepotState NetworkStage(int seat,SurveyCost? cost)
        {
            var s=study[seat];
            if(s.Linked) return NetworkOn(seat,cost) ? DepotState.Linked : DepotState.Offline;
            if(s.Id==0) return DepotState.None;
            foreach(var other in units.ForSeat(seat,cost).Depots)
            {
                if(cost!=null) CountQuery(ref cost.Queries.LabRows);
                if(other.Lab.Id==RidgeAdvance.Network)
                    return LinkedSites(seat,cost) && GridRuns(other) ? DepotState.Linking : DepotState.LinkHeld;
            }
            return DepotState.None;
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
            site.Lab = ticket;
            RefreshStudy(seat);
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

        // Report the first active project. Each depot owns its paid ticket.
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

        private void ForfeitStudy(Unit depot)
        {
            if(depot.Lab.Id==0) return;
            depot.Lab=default;
            if(study[depot.Seat].Site==depot.Id) RefreshStudy(depot.Seat);
        }

        private void CheckSavedStudy(int seat)
        {
            Unit? first=null, pendingCasualty=null;
            int claimed=0;
            foreach(var depot in units.ForSeat(seat).Depots)
            {
                if(depot.Lab.Id==0) continue;
                if(depot.Health<=0)
                {
                    // An offscreen fixture can record the exact cut after
                    // damage and before the ordered casualty settlement.
                    if(first==null) pendingCasualty??=depot;
                    continue;
                }
                MatchStream.Check(depot.Training.Count==0 && RidgeAdvance.TryClaimSubject(ref claimed,depot.Lab.Id),
                    "Invalid saved research producers.");
                first??=depot;
            }
            var summary=study[seat];
            bool Matches(Unit? depot)
            {
                var lab=depot?.Lab??default;
                return summary.Site==(depot?.Id??-1) && summary.Id==lab.Id &&
                    summary.Left==lab.Left && summary.Total==lab.Total &&
                    summary.Paid==lab.Paid && summary.PaidRare==lab.PaidRare;
            }
            MatchStream.Check(Matches(first) || pendingCasualty!=null && Matches(pendingCasualty),
                "Saved research summary does not match the first depot.");
        }

        private bool CancelStudy(Unit site)
        {
            if (site.Lab.Id == 0) return false;
            stock[site.Seat] += site.Lab.Paid;
            rare[site.Seat] += site.Lab.PaidRare;
            site.Lab = default;
            RefreshStudy(site.Seat);
            return true;
        }
        private void AdvanceStudy(int seat)
        {
            if (study[seat].Id==0) return;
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
