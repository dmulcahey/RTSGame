#nullable enable
using System.Collections.Generic;

namespace Crossing
{
    // Display order is the authorized report order, including casualties for
    // structure labels. Only live actors enter the two inset layers. Retain
    // ordinals for one reader, never IDs to resolve against a different cut.
    public sealed class RidgeHudRows
    {
        private readonly List<int> structures=new(), local=new(), others=new();
        public IReadOnlyList<int> Structures => structures;
        public IReadOnlyList<int> Layer(bool own) => own ? local : others;
        public DuelView? Report { get; private set; }

#if CROSSING_CHECKS || UNITY_EDITOR
        public int Visits { get; private set; }
#endif
        public void Clear()
        {
            Report=null;
            structures.Clear();
            local.Clear();
            others.Clear();
        }

        // True means inset geometry must be rebuilt. A linked publication
        // can change health, orders or cargo without moving any dots. The
        // client separately invalidates for session, lens and selection.
        public bool Read(DuelView view)
        {
#if CROSSING_CHECKS || UNITY_EDITOR
            Visits=0;
#endif
            if(!view.IsParticipantSeat(view.Seat)) { Clear(); return true; }
            var prior=Report;
            if(ReferenceEquals(prior,view)) return false;
            Report=view.IsPublished ? view : null;
            var rows=view.Units;
            if(prior!=null && view.IsPublished && prior.Seat==view.Seat &&
                prior.IsAllSeatsObserver==view.IsAllSeatsObserver && prior.Units.Length==rows.Length)
            {
                if(ReferenceEquals(prior.Units,rows)) return false;
                var changes=rows.ChangesFrom(prior.Units);
                if(!changes.Dense)
                {
                    bool moved=false;
                    foreach(var (start,end) in changes)
                    for(int i=start;i<end;i++)
                    {
#if CROSSING_CHECKS || UNITY_EDITOR
                        Visits++;
#endif
                        var a=prior.Units[i];
                        var b=rows[i];
                        if(a.Seat!=b.Seat || a.Kind!=b.Kind || (a.Health>0)!=(b.Health>0)) goto Regroup;
                        moved|=a.Id!=b.Id || a.X!=b.X || a.Y!=b.Y || a.Kind==Hull.Dock && a.Heading!=b.Heading;
                    }
                    return moved;
                }
            }

        Regroup:
            structures.Clear();
            local.Clear();
            others.Clear();
            for(int i=0;i<rows.Length;i++)
            {
#if CROSSING_CHECKS || UNITY_EDITOR
                Visits++;
#endif
                var actor=rows[i];
                if(!RidgeStats.Mobile(actor.Kind)) structures.Add(i);
                if(actor.Health>0) (actor.Seat==view.Seat ? local : others).Add(i);
            }
            return true;
        }
    }

    // One reader-owned reduction of an already authorized report. Keep no
    // simulation handle or history. A skipped report, seek or seat change
    // starts from the new membership, even if the displayed tick is equal.
    public sealed class RidgeSeatOverview
    {
        private HashSet<int>? assigned;
        private HashSet<int>? repairs;
        private Dictionary<int,Contact>? pads;
        private List<Contact>? unfinished;
        private List<int>? available;
        private Contact? gatherer;

        public DuelView View { get; }
        public RidgeRecruitment Roster { get; }
        // Command buttons cover live, controllable contacts. Keep recruitment,
        // opening guidance, casualties and private job totals owner-only.
        [System.Flags]
        public enum MobileGroup : byte { All=1, Workers=2, Army=4, Scouts=8 }

        public int SelectableMobile { get; private set; }
        public int SelectableWorkers { get; private set; }
        public int SelectableArmy { get; private set; }
        public int SelectableScouts { get; private set; }

        private static MobileGroup Groups(DuelView view,Contact actor)
        {
            if(!RidgeActions.CanDirect(view,actor) || !RidgeStats.Mobile(actor.Kind)) return 0;
            var groups=MobileGroup.All;
            if(actor.Kind==Hull.Worker) groups|=MobileGroup.Workers;
            if(RidgeStanding.Armed(actor.Kind)) groups|=MobileGroup.Army;
            if(actor.Kind==Hull.Scout) groups|=MobileGroup.Scouts;
            return groups;
        }

        internal void ObserveRecipients(Contact actor)
        {
            var groups=Groups(View,actor);
            if(groups==0) return;
            SelectableMobile++;
            if((groups&MobileGroup.Workers)!=0) SelectableWorkers++;
            if((groups&MobileGroup.Army)!=0) SelectableArmy++;
            if((groups&MobileGroup.Scouts)!=0) SelectableScouts++;
        }

        // Recheck the activation report. Never carry a painted recipient set
        // across a grant change, casualty or loss of sight.
        public static void SelectMobile(DuelView view,MobileGroup group,HashSet<int> selected)
        {
            selected.Clear();
            foreach(var actor in view.Units)
                if((Groups(view,actor)&group)!=0) selected.Add(actor.Id);
        }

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
                u.Kind==Hull.Patrol && (u.RouteHeld || u.Standby is Standby.NoWork or Standby.EscortEnded));

        // Reported intent can precede work or payment. Cradles report
        // recovery through the field target, without a worker reservation.
        public static int ServiceTarget(Contact u)
        {
            if(u.Health<=0 || u.BuildTicks!=0) return 0;
            return u.Kind switch
            {
                Hull.Worker when u.State==Work.Repair => u.RepairId,
                Hull.Workshop when u.Detail.Mode==FieldOp.Service => u.RepairId,
                Hull.Cradle when u.Detail.Mode==FieldOp.Recover => u.Detail.Target,
                _ => 0
            };
        }

        public bool HasService(int target) => target>0 && repairs?.Contains(target)==true;

        internal void Observe(Contact u)
        {
            // The recruitment pass already visits the owner's rows once.
            // A seek, replacement report or new seat gets a new reduction.
            if(!View.IsAllSeatsObserver)
            {
                int service=ServiceTarget(u);
                if(service>0) (repairs??=new HashSet<int>()).Add(service);
            }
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

        // A delegated contact may be followed or directed without granting
        // access to its orders, cargo, jobs or other owner-only controls.
        public readonly struct Selection
        {
            public readonly int Count,Owned;
            public readonly Contact? Follow;
            public readonly bool CanMarch;
            public int Allied => Count-Owned;
            internal Selection(int count,int owned,Contact? follow,bool canMarch)
            { Count=count; Owned=owned; Follow=follow; CanMarch=canMarch; }
        }

        // Both the follow target and the owner's private command rows use
        // report order, independent of hash order and the actor ID sequence.
        public Selection SelectedRows(HashSet<int> selected,List<int> positions)
        {
            positions.Clear();
            int count=0,first=View.Units.Length;
            bool ordered=true,canMarch=false;
            void Include(int i)
            {
                var actor=View.Units[i];
                if(!RidgeActions.CanDirect(View,actor)) return;
                count++;
                if(i<first) first=i;
                // The shared preview checks an ally's public condition only.
                if(!canMarch && RidgeActions.MarchNeed(View,actor).Length==0) canMarch=true;
                if(actor.Seat!=View.Seat) return;
                if(positions.Count>0 && positions[positions.Count-1]>i) ordered=false;
                positions.Add(i);
            }
            // For a majority selection the ordered pass avoids sorting
            // most of the report. Sparse selection uses its existing index.
            if(selected.Count>View.Units.Length-selected.Count)
            {
                for(int i=0;i<View.Units.Length;i++)
                    if(selected.Contains(View.Units[i].Id)) Include(i);
            }
            else foreach(int id in selected)
            {
                int i=View.ReportedPosition(id);
                if(i>=0) Include(i);
            }
            if(!ordered) positions.Sort();
            return new Selection(count,positions.Count,count==0 ? null : View.Units[first],canMarch);
        }
    }
}
