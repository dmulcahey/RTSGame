#nullable enable
using System.Collections.Generic;

namespace Crossing
{
    // One reader-owned reduction of an already authorized report. Keep no
    // simulation handle or history. A skipped report, seek or seat change
    // starts from the new membership, even if the displayed tick is equal.
    public sealed class RidgeSeatOverview
    {
        private HashSet<int>? assigned;
        private Dictionary<int,Contact>? pads;
        private List<Contact>? unfinished;
        private List<int>? available;
        private Contact? gatherer;

        public DuelView View { get; }
        public RidgeRecruitment Roster { get; }
        public int Workers { get; private set; }
        public int Scouts { get; private set; }
        public int Army { get; private set; }
        public int Idle { get; private set; }
        public Contact? Lab { get; private set; }
        public Contact? Home { get; private set; }
        public Contact? Blocked { get; private set; }
        public Contact? Unstaffed { get; private set; }
        public bool Waiting { get; private set; }
        public int Waits { get; private set; }
        public Contact? Warning { get; private set; }
        public bool Depot { get; private set; }
        public bool BuildingDepot { get; private set; }
        public bool TrainingScout { get; private set; }
        public int PausedDepot { get; private set; }
        public Contact? Producer { get; private set; }
        public Contact? Scout { get; private set; }
        public Contact? Hauler { get; private set; }
        public long QueuedAlloy { get; private set; }
        public long QueuedRare { get; private set; }
        public int AvailableWorkers => available?.Count ?? 0;
        public int AvailableWorker(int i) => available![i];
        public int PreferredWorker => available?[0] ?? gatherer?.Id ?? 0;

        public RidgeSeatOverview(DuelView view)
        {
            View=view;
            Roster=RidgeRecruitment.Measure(view,this);
            // A builder may follow its foundation in report order. Only
            // unfinished structures need this second, indexed join.
            if(unfinished==null) return;
            foreach(var site in unfinished)
            {
                bool staffed=HasBuilder(site);
                if(!staffed) Unstaffed=site;
                if(site.Kind!=Hull.Depot || site.Health<=0) continue;
                if(staffed) BuildingDepot=true;
                else PausedDepot=site.Id;
            }
            unfinished=null;
        }

        public bool HasBuilder(int pad) => !View.Layout.FreePlacement && assigned?.Contains(pad)==true;
        public bool HasBuilder(Contact site) => site.Seat==View.Seat &&
            assigned?.Contains(View.Layout.FreePlacement ? site.Id : site.Pad)==true;
        public Contact? Building(int pad)
        {
            if(View.Layout.FreePlacement) return pad==View.HomePad ? Home : null;
            return pads!=null && pads.TryGetValue(pad,out var site) ? site : null;
        }

        public static bool IdleWorker(Contact u) => u.Kind==Hull.Worker && u.Health>0 &&
            u.State==Work.Idle && u.Detail.Mode==FieldOp.None;

        public static bool EmptyWorker(Contact u) => u.BoardingId==0 &&
            CampusReport.EmptyWorker(u.Kind,u.Cargo,u.Scrap,u.AmmoPack);

        public static bool WaitingForOrders(Contact u) =>
            (u.State==Work.Blocked && u.Queued>0 && u.Maintain>0) ||
            u.Standby!=Standby.Ready &&
            u.Standby!=Standby.Enough && u.Standby!=Standby.Paid && u.Standby!=Standby.Returning &&
            (u.Duty!=Duty.Off || u.Maintain>0 || u.EscortId>0 ||
                u.Kind==Hull.Patrol && (u.RouteHeld || u.Standby==Standby.NoWork));

        internal void Observe(Contact u)
        {
            if(RidgeStats.Mobile(u.Kind))
            {
                if(u.Kind==Hull.Worker)
                {
                    Workers++;
                    if(IdleWorker(u)) Idle++;
                    if(u.State==Work.Build && (!View.Layout.FreePlacement || u.Health>0))
                        (assigned??=new HashSet<int>()).Add(View.Layout.FreePlacement ? u.FoundationId : u.Pad);
                }
                else if(u.Kind==Hull.Scout) Scouts++;
                else if(RidgeStanding.Armed(u.Kind)) Army++;
            }
            else
            {
                if(!View.Layout.FreePlacement) (pads??=new Dictionary<int,Contact>()).TryAdd(u.Pad,u);
                if(u.Kind==Hull.Depot && u.BuildTicks==0 &&
                    (u.Id==View.ResearchSite || Lab==null || Lab.Id!=View.ResearchSite && u.Queued<Lab.Queued)) Lab=u;
                if(u.Queued>0 && u.State==Work.Blocked) Blocked=u;
                if(u.BuildTicks>0) (unfinished??=new List<Contact>()).Add(u);
            }
            // Presentation totals above include reported casualties until
            // removal. Opening guidance and recruitment require live actors.
            if(WaitingForOrders(u))
            {
                if(u.BuildTicks<=0) { Warning??=u; Waits++; }
                Waiting|=u.Health>0;
            }
            if(u.Health<=0) return;
            if(u.BuildTicks==0)
            {
                if(u.Kind==Hull.Base) Home??=u;
                if(u.Kind==Hull.Depot) Depot=true;
                if(RidgeStanding.Producer(u.Kind) &&
                    (Producer==null || !TrainingScout && u.Queued<Producer.Queued)) Producer=u;
            }
            if(u.Kind==Hull.Scout) Scout??=u;
            if(u.Kind!=Hull.Worker) return;
            if(u.State==Work.Build && u.Placement && u.PlannedKind==Hull.Depot) BuildingDepot=true;
            if(u.Duty==Duty.Off && EmptyWorker(u))
            {
                if(IdleWorker(u)) (available??=new List<int>()).Add(u.Id);
                if(u.State==Work.Gather) gatherer??=u;
            }
            if(u.Scrap==0 && u.AmmoPack==0 &&
                (u.State==Work.Gather || u.State==Work.Return ||
                 View.Own==Side.FarShore && View.HomeWorks.Online && u.State==Work.Commission) &&
                (Hauler==null || Hauler.Cargo==0 && u.Cargo>0)) Hauler=u;
        }

        internal void ObserveJob(Contact site,Job job)
        {
            QueuedAlloy+=job.Alloy;
            QueuedRare+=job.Rare;
            if(job.Kind!=Hull.Scout || job.Returning || site.BuildTicks!=0 || !RidgeStanding.Producer(site.Kind)) return;
            TrainingScout=true;
            Producer=site;
        }

        // Sorting report positions, rather than IDs or hash iteration, keeps
        // the same first contact, last ally and first held guard as the HUD.
        public void SelectedRows(HashSet<int> selected,List<int> positions)
        {
            positions.Clear();
            // For a majority selection a single ordered pass avoids
            // materializing a lookup and sorting most of the report.
            if(selected.Count>View.Units.Length-selected.Count)
            {
                for(int i=0;i<View.Units.Length;i++)
                {
                    var u=View.Units[i];
                    if(u.Seat==View.Seat && selected.Contains(u.Id)) positions.Add(i);
                }
                return;
            }
            bool ordered=true;
            foreach(int id in selected)
            {
                int i=View.ReportedPosition(id);
                if(i<0 || View.Units[i].Seat!=View.Seat) continue;
                if(positions.Count>0 && positions[positions.Count-1]>i) ordered=false;
                positions.Add(i);
            }
            if(!ordered) positions.Sort();
        }
    }
}
