#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using static Crossing.FieldHud;
using Clock=System.Diagnostics.Stopwatch;

namespace Crossing
{
    // This journal belongs to one live link. A request is never promoted to
    // an accepted order by elapsed time, a missing actor or a missing ticket.
    internal sealed partial class DuelDesk
    {
        private DuelLink? receiptLink;
        private readonly List<OrderReceipt> reportReceipts = new();
        // One journal per live desk. Keep the original wire history available to
        // issue capture and Watch even when a whole gesture shares a HUD line.
        private readonly OrderJournal journal=new OrderJournal();
        private Dictionary<long,long> issued=>journal.Issued;
        private OrderReceipt[] receipts=>journal.Receipts;
        private int receiptCount=>journal.Count;
        private int receiptCursor=>journal.Cursor;
        private long submitted=>journal.Submitted;
        private long decided=>journal.Decided;
        private bool historyOpen;
        private int receiptPage;

        // A gesture spans a consecutive run of submissions. The link checks
        // each directive, unit and sequence. Never infer the original scope
        // from today's selection or a rolling history of individual decisions.
        internal sealed class MoveRequest
        {
            private long before;
            private int seat,count,selected,eligible,unassigned,single,accepted,queued,refused,queueDepth;
            private OrderFlags flags;
            private string? action,recipient,notice,caption;
            private int Received=>accepted+queued+refused;
            internal bool Contains(long sequence)=>sequence>before && sequence<=before+count;
            internal bool Done=>Received==count;
            internal bool NamesRecipient=>count==1;

            internal static MoveRequest? Bind(DuelView v,RidgeOrders.Order order,long before,long through,
                int sent,int selection,int lastUnit,string notice,int unassigned=0)
            {
                if (v.IsAllSeatsObserver || v.Paused || order.Action!=Maneuver.March ||
                    order.Target.What!=RidgeSelection.Subject.Ground || sent<=0 || sent>order.Eligible ||
                    order.Eligible>selection || before<0 || through-before!=sent || unassigned<0 || unassigned>order.Eligible-sent || lastUnit<=0) return null;
                string action=CommandLabel(order);
                string? recipient=null;
                if (sent==1)
                {
                    var u=RidgeSelection.Find(v,lastUnit);
                    string role=u!=null && u.Seat==v.Seat ? RidgeTitle(u.Kind,v.Own) : "Unit";
                    recipient=$"{role} #{lastUnit}";
                }
                return new MoveRequest { before=before,seat=v.Seat,count=sent,flags=order.Flags,
                    selected=selection,eligible=order.Eligible,unassigned=unassigned,
                    action=action.Length==0 ? "Move" : action,
                    single=sent==1 ? lastUnit : 0,recipient=recipient,notice=notice };
            }

            internal void Observe(long sequence,Directive order,RidgeOrderResult result,ref string message)
            {
                if (count==0 || sequence<=before+Received || result.Seat!=seat) return;
                if (sequence!=before+Received+1 || Received>=count || order.Action!=Maneuver.March ||
                    order.Flags!=flags || order.Unit!=result.Unit || order.Unit<=0 ||
                    (single!=0 && single!=order.Unit) || result.Ticket!=0 || result.Alloy!=0 || result.Rare!=0)
                { count=accepted=queued=refused=0; return; }
                switch (result.Stage)
                {
                    case RidgeOrderStage.Accepted: accepted++; break;
                    case RidgeOrderStage.Queued: queued++; break;
                    case RidgeOrderStage.Refused: refused++; break;
                    default: count=accepted=queued=refused=0; return;
                }
                // A newer notice can have identical words. Dismiss only the
                // request itself, never a cancellation or formation detail.
                if (ReferenceEquals(message,notice)) message="";
                notice=null;
                queueDepth=result.Pending;
                caption=null;
            }

            internal string? Pending(int issuer)=>issuer==seat && Received<count ? Caption() : null;
            internal string? Answer(int issuer,long sequence)=>
                issuer==seat && sequence>before && sequence<=before+Received ? Caption() : null;

            private string Caption()
            {
                if (caption!=null) return caption;
                if (selected==1)
                {
                    string state=accepted>0 ? "accepted" : queued>0 ? "queued" : refused>0 ? "refused" : "pending";
                    string depth=queueDepth>0 ? $"   ·   Queue {queueDepth}" : "";
                    return caption=$"{action} {state}   ·   {recipient}{depth}";
                }
                if (Received==0 && selected==count) return caption=$"{action} pending   ·   {count} units";
                string text=queued==count ? $"{action}   ·   {queued}/{selected} queued" :
                    refused==count ? $"{action}   ·   {refused}/{selected} refused" :
                    $"{action}   ·   {accepted}/{selected} accepted";
                if (queued!=0 && queued!=count) text+=$"   ·   {queued} queued";
                if (refused!=0 && refused!=count) text+=$"   ·   {refused} refused";
                if (Received<count) text+=$"   ·   {count-Received} pending";
                if (count==1) text+=$"   ·   {recipient}";
                if (unassigned!=0) text+=$"   ·   {unassigned} without space";
                if (eligible>count+unassigned) text+=$"   ·   {eligible-count-unassigned} unsent";
                if (selected>eligible) text+=$"   ·   {selected-eligible} ineligible";
                return caption=text;
            }
        }

        internal sealed class OrderJournal
        {
            internal readonly Dictionary<long,long> Issued=new Dictionary<long,long>();
            internal readonly OrderReceipt[] Receipts=new OrderReceipt[64];
            internal int Count,Cursor;
            internal long Submitted,Decided;
            private int lastUnit;
            // One entry per unresolved gesture, never one per actor. A fast
            // follow-up can be sent before the first gesture's answer arrives.
            private readonly Queue<MoveRequest> moves=new Queue<MoveRequest>();
            private MoveRequest? latest,currentMove;
            private OrderReceipt? current,warning;
            private float currentUntil,warningUntil;
            private bool painted,currentAlert;

            internal void Clear()
            {
                Issued.Clear();
                Array.Clear(Receipts,0,Receipts.Length);
                Count=Cursor=lastUnit=0;
                Submitted=Decided=0;
                moves.Clear();
                latest=currentMove=null;
                current=warning=null;
                currentUntil=warningUntil=0;
                painted=currentAlert=false;
            }

            internal void Submit(long sequence,Directive order,long inputAt)
            {
                lastUnit=order.Unit;
                Issued[sequence]=inputAt;
                Submitted=sequence;
                latest=null;
            }

            internal void BindMoveRequest(DuelView v,RidgeOrders.Order order,long before,int sent,int selection,string notice,int unassigned=0)
            {
                if (!Issued.ContainsKey(Submitted)) return;
                latest=MoveRequest.Bind(v,order,before,Submitted,sent,selection,lastUnit,notice,unassigned);
                if (latest!=null) moves.Enqueue(latest);
            }

            private static bool Recovered(OrderReceipt earlier,OrderReceipt next)
            {
                if (earlier.Result.Seat!=next.Result.Seat) return false;
                if (earlier.Result.Ticket!=0) return earlier.Result.Ticket==next.Result.Ticket;
                // Unticketed retries must match this member and this exact
                // intent. An unrelated success or Resume never clears a hold.
                var a=earlier.Order;
                var b=next.Order;
                return earlier.Decision && next.Sequence>earlier.Sequence &&
                    earlier.Result.Stage==RidgeOrderStage.Refused &&
                    next.Result.Stage is RidgeOrderStage.Accepted or RidgeOrderStage.Queued &&
                    a.Action==Maneuver.March && b.Action==a.Action && a.Unit==b.Unit && a.Flags==b.Flags &&
                    a.X==b.X && a.Y==b.Y && a.Heading==b.Heading && a.X2==b.X2 && a.Y2==b.Y2;
            }

            internal bool ReceiveOrder(DuelView v,OrderReceipt receipt,float now,ref string message,out long inputAt)
            {
                inputAt=0;
                if (v.IsAllSeatsObserver || receipt.Result.Seat!=v.Seat) return false;
                MoveRequest? move=null;
                if (receipt.Decision)
                {
                    if (receipt.Sequence<=Decided || receipt.Order.Unit!=receipt.Result.Unit ||
                        !Issued.TryGetValue(receipt.Sequence,out inputAt)) return false;
                    Decided=receipt.Sequence;
                    if (moves.Count!=0 && moves.Peek().Contains(receipt.Sequence))
                    {
                        move=moves.Peek();
                        move.Observe(receipt.Sequence,receipt.Order,receipt.Result,ref message);
                        if (move.Done) moves.Dequeue();
                    }
                    Issued.Remove(receipt.Sequence);
                }
                Receipts[Cursor]=receipt;
                Cursor=(Cursor+1)%Receipts.Length;
                Count=Math.Min(Receipts.Length,Count+1);
                currentAlert=receipt.Result.Reason!=RidgeReason.None || receipt.Result.Stage==RidgeOrderStage.Refused;
                current=receipt;
                currentMove=move;
                currentUntil=now+(currentAlert ? 6f : 2.6f);
                painted=false;
                if (currentAlert) { warning=receipt; warningUntil=currentUntil; }
                else if (warning is OrderReceipt prior)
                {
                    if (Recovered(prior,receipt)) warning=null;
                    else if (move?.Contains(prior.Sequence)==true) currentUntil=Math.Max(currentUntil,warningUntil);
                }
                return true;
            }

            internal string? OrderLine(DuelView v,float now,int pending,int adjusted,out string remedy,
                out OrderReceipt? displayed,out bool preview)
            {
                remedy="";
                displayed=null;
                preview=false;
                if (v.IsAllSeatsObserver) return null;
                string? summary=v.Paused ? null : latest?.Pending(v.Seat);
                if (summary!=null || !v.Paused && pending>0 && (!current.HasValue || now>=currentUntil))
                {
                    preview=true;
                    summary??=$"Move preview  ·  {Issued.Count} awaiting a decision";
                }
                else if (current is OrderReceipt receipt && receipt.Result.Seat==v.Seat && now<currentUntil)
                {
                    if (!painted) { displayed=receipt; painted=true; }
                    summary=currentMove?.Answer(v.Seat,receipt.Sequence) ?? ReceiptSummary(receipt);
                    if (!v.Paused && receipt.Order.Action==Maneuver.March &&
                        receipt.Result.Stage==RidgeOrderStage.Accepted && adjusted>0)
                        summary+=adjusted==1 ? "  ·  1 destination changed" : $"  ·  {adjusted} destinations changed";
                }
                if (warning is not OrderReceipt alert || alert.Result.Seat!=v.Seat || now>=warningUntil) return summary;
                string why=Explain(alert.Result.Reason);
                var shown=preview ? latest : currentMove;
                if (summary!=null && shown!=null && shown.Contains(alert.Sequence))
                    remedy=shown.NamesRecipient ? why : $"Unit #{alert.Result.Unit}   ·   {why}";
                else if (!preview && currentAlert) remedy=why;
                else
                {
                    string prior="Earlier "+ReceiptSummary(alert);
                    if (summary==null) { summary=prior; remedy=why; }
                    else
                    {
                        string who=alert.Result.Unit>0 ? $"  ·  unit #{alert.Result.Unit}" : "";
                        string key=alert.Decision ? $"#{alert.Sequence}" : $"job #{alert.Result.Ticket}";
                        remedy=$"Earlier {key}{who}  ·  {alert.Result.Stage}  ·  {RidgeOrderResult.Describe(alert.Result.Reason).Status}";
                    }
                }
                return summary;
            }
        }

        private void ResetReceipts(DuelLink? link=null)
        {
            receiptLink=link;
            journal.Clear();
            marchIntent.Clear();
            receiptPage=0;
            historyOpen=false;
        }

        // The diagnostics overlay can read the local clock boundaries without
        // putting a wall time, position or global operation on the wire.
        partial void OrderSubmitted(long sequence,Directive order,long inputAt,long cueAt);
        partial void OrderObserved(OrderReceipt receipt,long inputAt);
        partial void OrderDisplayed(OrderReceipt receipt,long paintedAt);

        private void Submitted(DuelLink link,long sequence,Directive order,long inputAt)
        {
            if(receiptLink!=link) ResetReceipts(link);
            journal.Submit(sequence,order,inputAt);
            OrderSubmitted(sequence,order,inputAt,Clock.GetTimestamp());
        }

        private void ReadOrders(DuelLink? link)
        {
            if(link!=receiptLink) ResetReceipts(link);
            if(link==null) { reportReceipts.Clear(); return; }
            foreach(var receipt in reportReceipts)
            {
                if(view==null || view.Seat!=receipt.Result.Seat || ridge==null) continue;
                ReceiveOrder(receipt);
            }
            reportReceipts.Clear();
            if(view==null || watch!=null) marchIntent.Clear();
            else marchIntent.Refresh(view,Clock.GetTimestamp());
        }

        private void ReceiveOrder(OrderReceipt receipt)
        {
            if (view!=null && watch==null &&
                journal.ReceiveOrder(view,receipt,Time.unscaledTime,ref message,out long inputAt))
                OrderObserved(receipt,inputAt);
        }

        private static string Explain(RidgeReason reason)
        {
            var (cause,next)=RidgeOrderResult.Describe(reason);
            return cause.Length==0 ? "" : $"{cause}. {next.Replace('\n',' ')}";
        }

        private static string ReceiptLine(OrderReceipt receipt)
        {
            var message=ReceiptSummary(receipt);
            var cause=Explain(receipt.Result.Reason);
            return cause.Length==0 ? message : message+"  ·  "+cause;
        }

        private static string ReceiptSummary(OrderReceipt receipt)
        {
            var result=receipt.Result;
            string command=receipt.Decision ? $"#{receipt.Sequence}  {receipt.Order.Action}" : "Update";
            if(receipt.Decision && receipt.Order.Action==Maneuver.March)
            {
                if((receipt.Order.Flags&OrderFlags.AttackMove)!=0) command=$"#{receipt.Sequence}  Attack-move";
                else if((receipt.Order.Flags&OrderFlags.Exact)!=0) command=$"#{receipt.Sequence}  Exact move";
            }
            bool namesActor=receipt.Order.Action is not (Maneuver.Commit or Maneuver.Concede or Maneuver.Pause or
                Maneuver.Step or Maneuver.Tune or Maneuver.TuneFuture or Maneuver.FoundHome);
            string actor=result.Unit>0 && (!receipt.Decision || namesActor) ? $"  ·  unit #{result.Unit}" : "";
            string state=result.Stage.ToString();
            string fee=result.Ticket>0 ? $"  ·  job #{result.Ticket}" : "";
            if(result.Ticket>0 || result.Alloy>0 || result.Rare>0)
                fee+=$"  ·  paid {result.Alloy} alloy, {result.Rare} rare";
            if(result.Pending>0) fee+=$"  ·  {result.Pending} queued";
            if(result.Actor>0 && result.Stage==RidgeOrderStage.Completed) fee+=$"  ·  deployed #{result.Actor}";
            return $"{command}{actor}  ·  {state}{fee}";
        }

        private void ToggleHistory()
        {
            historyOpen=!historyOpen;
            receiptPage=0;
            painted=Sheet.None;
            dragging=keyboardAim=false;
            ui.Blur();
        }

        private void DrawHistory()
        {
            float x=(ui.W-1260)*.5f,y=(ui.H-700)*.5f;
            ui.Card(new Rect(x,y,1260,700));
            ui.Fit(new Rect(x+24,y+15,1212,44),
                $"Recent orders   /   {submitted} sent   ·   {decided} decisions   ·   {issued.Count} awaiting a decision",
                22,White,true);
            const int rows=8;
            int total=Math.Max(1,(receiptCount+rows-1)/rows);
            for(int r=0;r<rows;r++)
            {
                int index=receiptPage*rows+r;
                if(index>=receiptCount) break;
                var receipt=receipts[(receiptCursor+receipts.Length-1-index)%receipts.Length];
                float top=y+69+r*68;
                ui.Fill(new Rect(x+24,top,1212,1),Rule);
                bool alert=receipt.Result.Reason!=RidgeReason.None;
                ui.Text(new Rect(x+24,top+3,190,55),$"Tick {receipt.Result.Tick}",16,Quiet);
                ui.Fit(new Rect(x+214,top+3,1020,alert ? 29 : 55),ReceiptSummary(receipt),17,alert ? Amber : White,true);
                if(alert) ui.Fit(new Rect(x+214,top+32,1020,29),Explain(receipt.Result.Reason),17,Amber);
                OrderDisplayed(receipt,Clock.GetTimestamp());
            }
            if(receiptCount==0) ui.Text(new Rect(x+24,y+75,1180,55),"No decisions received yet.",19,Quiet);
            ui.Button(new Rect(x+24,y+627,214,48),"Newer",()=>receiptPage--,enabled:receiptPage>0);
            ui.Button(new Rect(x+250,y+627,214,48),"Older",()=>receiptPage++,enabled:receiptPage+1<total);
            ui.Text(new Rect(x+480,y+627,230,48),$"{receiptPage+1} / {total}",18,White);
            ui.Button(new Rect(x+995,y+627,240,48),"Close   /   Esc",ToggleHistory,true);
        }

        private string? OrderLine(DuelView v,Contact? blocked,Contact? selectedActor,out string remedy)
        {
            var line=journal.OrderLine(v,Time.unscaledTime,marchIntent.Pending,marchIntent.Adjusted,
                out remedy,out var displayed,out bool preview);
            if (preview) marchIntent.PaintedSummary(Clock.GetTimestamp());
            if (displayed is OrderReceipt receipt) OrderDisplayed(receipt,Clock.GetTimestamp());
            if (line!=null || v.IsAllSeatsObserver) return line;
            return LiveOrderLine(v,blocked,selectedActor,out remedy) ??
                (issued.Count>0 ? $"{issued.Count} awaiting a decision" : null);
        }

        // A seat-wide hold can outlive the selection. Keep the producer
        // attached to its job, even while another unit receives orders.
        internal static string? LiveOrderLine(DuelView v,Contact? blocked,Contact? selectedActor,out string remedy)
        {
            remedy="";
            var subject=blocked??selectedActor;
            if(!v.IsAllSeatsObserver && subject!=null && subject.Seat==v.Seat)
            {
                var live=RidgeOrderResult.Current(v,subject.Id);
                if(live.Stage is RidgeOrderStage.Blocked or RidgeOrderStage.Interrupted ||
                    live.Ticket>0 || live.Pending>0 || live.Alloy>0 || live.Rare>0)
                {
                    remedy=Explain(live.Reason);
                    string paid=live.Ticket>0 ? $" · job #{live.Ticket}" : "";
                    if(live.Ticket>0 || live.Alloy>0 || live.Rare>0)
                        paid+=$" · paid {live.Alloy} alloy, {live.Rare} rare";
                    return $"{RidgeTitle(subject.Kind,v.Own)} #{live.Unit} · {live.Stage} · {live.Pending} queued{paid}";
                }
            }
            return null;
        }
    }
}
