#nullable enable
namespace Crossing
{
    // A Full reader may compare the second seat in a two-seat match. Never
    // retain a private contact, wallet, or order queue in another seat's view.
    internal readonly struct RidgeSeatStock
    {
        internal readonly int Stock, Rare, AlloyFraction, RareFraction;
        internal RidgeSeatStock(int stock,int rare,int alloyFraction,int rareFraction)
        {
            Stock=stock; Rare=rare; AlloyFraction=alloyFraction; RareFraction=rareFraction;
        }
    }

    public sealed partial class Duel
    {
        internal RidgeSeatStock WatchStock(int seat) =>
            new RidgeSeatStock(stock[seat],rare[seat],alloyFraction[seat],rareFraction[seat]);
    }

    internal struct WatchTally
    {
        internal struct Row
        {
            internal (int Deployed,int Workers,int Seen) Total;
            // Index plus one preserves first-in-report order. If the first
            // completed HQ disappears, find the next one in the same cut.
            private int home;
            internal Contact? Home(DuelView.ContactRows rows) => home>0 ? rows[home-1] : null;
            internal void Update(Contact c,int index,int amount)
            {
                if(c.Kind==Hull.Worker) Total.Workers+=amount;
                else if(RidgeStats.Mobile(c.Kind)) Total.Deployed+=amount;
                else if(ReadyHome(c))
                {
                    if(amount<0 && home==index+1) home=-home;
                    if(amount>0 && (home==0 || index+1<=System.Math.Abs(home))) home=index+1;
                }
            }
            internal void Resolve(DuelView.ContactRows rows,int seat)
            {
                if(home>=0) return;
                int start=-home;
                home=0;
                for(int i=start;i<rows.Length;i++)
                {
                    var c=rows[i];
                    if(c.Seat==seat && ReadyHome(c))
                    { home=i+1; break; }
                }
            }
        }
        internal Row Owner, Second;
        private static bool ReadyHome(Contact c) => c.Kind==Hull.Base && c.Health>0 && c.BuildTicks==0;

        // Only the seat, role and readiness at this rank contribute. Home
        // stores a rank, so an equivalent replacement resolves to the new
        // contact even if its identity, pose or private details changed.
        internal void Replace(int seat,Contact? before,Contact after,int index,bool full)
        {
            if(before!=null)
            {
                if(before.Seat==after.Seat && before.Kind==after.Kind && ReadyHome(before)==ReadyHome(after))
                    return;
                Update(seat,before,index,-1,full);
            }
            Update(seat,after,index,1,full);
        }
#if CROSSING_CHECKS
        [System.ThreadStatic] internal static long DiagnosticUpdates;
#endif
        internal void Update(int seat,Contact c,int index,int amount,bool full)
        {
#if CROSSING_CHECKS
            DiagnosticUpdates++;
#endif
            if(c.Seat==seat) Owner.Update(c,index,amount);
            else
            {
                Owner.Total.Seen+=amount;
                if(full && c.Seat==1) Second.Update(c,index,amount);
            }
        }
        internal void Resolve(DuelView.ContactRows rows,int seat)
        {
            Owner.Resolve(rows,seat);
            Second.Resolve(rows,1);
        }
    }

    public readonly struct RidgeWatchLedger
    {
        public readonly Side Own;
        public readonly int Seat, Bank, HomePad, Stock, Rare, AlloyFraction, RareFraction;
        public readonly int Deployed, Workers, Seen, HomeX, HomeY;
        public readonly bool HasHome;
        internal RidgeWatchLedger(DuelView view,int seat,WatchTally.Row counts,RidgeSeatStock wallet)
        {
            Seat=seat; Bank=view.BankOf(seat); Own=view.FactionOf(seat); HomePad=view.HomeFor(seat);
            Stock=wallet.Stock; Rare=wallet.Rare;
            AlloyFraction=wallet.AlloyFraction; RareFraction=wallet.RareFraction;
            (Deployed,Workers,Seen)=counts.Total;
            var home=counts.Home(view.Units);
            HasHome=home!=null;
            HomeX=home?.X ?? 0; HomeY=home?.Y ?? 0;
        }
    }

    public sealed partial class RidgeWatch
    {
        // Resolve the ledgers and the active lens against one publication.
        // With a worker in flight the live writer is never a readable source.
        public DuelView Display(int pov,out RidgeWatchLedger selected,out RidgeWatchLedger? second)
        {
            var view=Display(pov);
            bool compare=view.PublicAudience && view.SeatCount==RidgeCapacity.PairedSeats;
            var tally=view.Units.Counts(view.Seat,compare);
            selected=new RidgeWatchLedger(view,view.Seat,tally.Owner,
                new RidgeSeatStock(view.Stock,view.Rare,view.AlloyFraction,view.RareFraction));
            second=compare ? new RidgeWatchLedger(view,1,tally.Second,
                review!=null ? review.SecondStock : shown==null ? game.WatchStock(1) : shown.World.SecondStock) : null;
            return view;
        }
    }
}
