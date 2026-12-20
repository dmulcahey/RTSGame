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
        private readonly Dictionary<long,long> issued=new Dictionary<long,long>();
        private readonly OrderReceipt[] receipts=new OrderReceipt[64];
        private int receiptCursor,receiptCount,receiptPage;
        private long submitted,decided;
        private bool historyOpen;
        private float receiptUntil;
        private OrderReceipt? banner;
        private bool bannerPainted;

        private void ResetReceipts(DuelLink? link=null)
        {
            receiptLink=link;
            marchIntent.Clear();
            issued.Clear();
            Array.Clear(receipts,0,receipts.Length);
            receiptCount=receiptCursor=receiptPage=0;
            submitted=decided=0;
            banner=null;
            receiptUntil=0;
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
            issued[sequence]=inputAt;
            submitted=sequence;
            OrderSubmitted(sequence,order,inputAt,Clock.GetTimestamp());
        }

        private void ReadOrders(DuelLink? link)
        {
            if(link!=receiptLink) ResetReceipts(link);
            if(link==null) return;
            while(link.TryReadReceipt(out var receipt))
            {
                if(view==null || view.Seat!=receipt.Result.Seat || ridge==null) continue;
                ReceiveOrder(receipt);
            }
            if(view==null || watch!=null) marchIntent.Clear();
            else marchIntent.Refresh(view,Clock.GetTimestamp());
        }

        private void ReceiveOrder(OrderReceipt receipt)
        {
            if(view==null || watch!=null || receipt.Result.Seat!=view.Seat) return;
            long inputAt=0;
            if(receipt.Decision)
            {
                if(receipt.Sequence<=decided) return;
                decided=receipt.Sequence;
                issued.TryGetValue(receipt.Sequence,out inputAt);
                issued.Remove(receipt.Sequence);
            }
            OrderObserved(receipt,inputAt);
            receipts[receiptCursor]=receipt;
            receiptCursor=(receiptCursor+1)%receipts.Length;
            receiptCount=Math.Min(receipts.Length,receiptCount+1);
            bool alert=receipt.Result.Reason!=RidgeReason.None || receipt.Result.Stage==RidgeOrderStage.Refused;
            // A coalesced batch can include both a refusal and the successful
            // Resume. Keep the refusal visible. Every result remains browsable.
            if(!alert && banner.HasValue && banner.Value.Result.Reason!=RidgeReason.None &&
                Time.unscaledTime<receiptUntil && (receipt.Result.Ticket==0 ||
                receipt.Result.Ticket!=banner.Value.Result.Ticket)) return;
            banner=receipt;
            receiptUntil=Time.unscaledTime+(alert ? 6f : 2.6f);
            bannerPainted=false;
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

        private string? OrderLine(DuelView v,Contact? selectedActor,out string remedy)
        {
            remedy="";
            if(!v.Paused && marchIntent.Pending>0 &&
                (!banner.HasValue || Time.unscaledTime>=receiptUntil ||
                banner.Value.Result.Reason==RidgeReason.None && banner.Value.Result.Stage!=RidgeOrderStage.Refused &&
                banner.Value.Order.Action==Maneuver.March))
            {
                marchIntent.PaintedSummary(Clock.GetTimestamp());
                return $"Move preview  ·  {issued.Count} awaiting a decision";
            }
            if(banner is OrderReceipt receipt && receipt.Result.Seat==v.Seat && Time.unscaledTime<receiptUntil)
            {
                if(!bannerPainted) { OrderDisplayed(receipt,Clock.GetTimestamp()); bannerPainted=true; }
                remedy=Explain(receipt.Result.Reason);
                string summary=ReceiptSummary(receipt);
                if(!v.Paused && receipt.Order.Action==Maneuver.March && receipt.Result.Stage==RidgeOrderStage.Accepted &&
                    marchIntent.Adjusted>0)
                    summary+=marchIntent.Adjusted==1 ? "  ·  1 destination changed" :
                        $"  ·  {marchIntent.Adjusted} destinations changed";
                return summary;
            }
            if(selectedActor!=null && selectedActor.Seat==v.Seat)
            {
                var live=RidgeOrderResult.Current(v,selectedActor.Id);
                if(live.Stage is RidgeOrderStage.Blocked or RidgeOrderStage.Interrupted ||
                    live.Ticket>0 || live.Pending>0 || live.Alloy>0 || live.Rare>0)
                {
                    remedy=Explain(live.Reason);
                    string paid=live.Ticket>0 ? $"  ·  job #{live.Ticket}" : "";
                    if(live.Ticket>0 || live.Alloy>0 || live.Rare>0)
                        paid+=$"  ·  paid {live.Alloy} alloy, {live.Rare} rare";
                    return $"{live.Pending} queued{paid}  ·  {live.Stage}";
                }
            }
            return issued.Count>0 ? $"{issued.Count} awaiting a decision" : null;
        }
    }
}
