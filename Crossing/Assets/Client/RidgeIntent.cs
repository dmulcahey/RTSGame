#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using static Crossing.FieldHud;
using Clock=System.Diagnostics.Stopwatch;

namespace Crossing
{
    // Transient presentation only. Every mobile actor under this viewer's control may own
    // one preview. Eviction never removes an order from the receipt journal.
    internal sealed class RidgeIntent
    {
        internal const int Limit=RidgeCapacity.Render.Walkers;
        private static long Duration(int ms) => ms*Clock.Frequency/1000;
        internal static readonly long Lifetime=Duration(RidgeLocalSettings.Preview.Default);
        internal enum Phase { Pending, Accepted, Queued, Refused, Adjusted }
        internal struct Sample
        {
            internal long Sequence,InputAt,PreviewAt,DecisionAt,MovementAt,Keep;
            internal double PointerQueueMs;
            internal int Issuer,X,Y,RequestedX,RequestedY,InputTick,DecisionTick;
            internal Contact Start;
            internal Vector3 Origin;
            internal Phase Stage;
            internal long AcceptedAt=>Stage is Phase.Accepted or Phase.Queued or Phase.Adjusted ? DecisionAt : 0;
        }

        private readonly Sample[] slots=new Sample[Limit];
        private readonly Dictionary<int,int> units=new Dictionary<int,int>(Limit);
        private readonly int[] free=new int[Limit];
        private int cursor,available,latest;
        internal int Count=>units.Count;
        internal int Pending { get; private set; }
        internal int Adjusted { get; private set; }
        internal ref readonly Sample this[int i]=>ref slots[i];

        internal void Clear()
        {
            if(Count!=0) Array.Clear(slots,0,Limit);
            units.Clear();
            Pending=Adjusted=cursor=available=0;
        }

        internal void Remove(int id)
        {
            if(!units.TryGetValue(id,out int i)) return;
            if(slots[i].Stage==Phase.Pending) Pending--;
            if(slots[i].Stage==Phase.Adjusted) Adjusted--;
            slots[i]=default;
            units.Remove(id);
            free[available++]=i;
        }

        internal void Submit(DuelView v,long sequence,Directive order,long inputAt,Vector3 origin,
            RidgeLocalSettings? settings=null,double pointerQueueMs=-1)
        {
            if(sequence<=0 || order.Action!=Maneuver.March || v.Winner>=0 || v.PublicAudience ||
                v.Tick<=0 || RidgeSelection.Find(v,order.Unit) is not Contact u ||
                !RidgeSelection.CanSelect(v,u) || !RidgeStats.Mobile(u.Kind)) return;
            Remove(u.Id);
            // Replace an existing actor in its own slot. A superseding order
            // must never evict a different actor while a slot is vacant.
            if(available==0 && slots[cursor].Sequence!=0)
            {
                Remove(slots[cursor].Start.Id);
                cursor=(cursor+1)%Limit;
            }
            int i;
            if(available!=0) i=free[--available];
            else { i=cursor; cursor=(cursor+1)%Limit; }
            units.Add(u.Id,i);
            latest=i;
            slots[i]=new Sample { Issuer=v.Seat,Sequence=sequence,Start=u,Origin=origin,InputAt=inputAt,
                PointerQueueMs=pointerQueueMs,
                InputTick=v.Tick,X=order.X,Y=order.Y,RequestedX=order.X,RequestedY=order.Y,
                Keep=settings==null ? Lifetime : Duration(settings[RidgeLocalSettings.Preview]) };
            Pending++;
        }

        internal void Decide(long sequence,Directive order,RidgeOrderResult result,long receivedAt)
        {
            if(order.Action!=Maneuver.March || order.Unit!=result.Unit ||
                !units.TryGetValue(order.Unit,out int i)) return;
            ref var s=ref slots[i];
            if(s.Stage!=Phase.Pending || s.Sequence!=sequence || result.Seat!=s.Issuer ||
                result.Tick<s.InputTick || receivedAt<s.InputAt || order.X!=s.X || order.Y!=s.Y) return;
            if(receivedAt-s.InputAt>=s.Keep) { Remove(order.Unit); return; }
            switch(result.Stage)
            {
                case RidgeOrderStage.Accepted: s.Stage=Phase.Accepted; break;
                case RidgeOrderStage.Refused: s.Stage=Phase.Refused; break;
                case RidgeOrderStage.Queued: s.Stage=Phase.Queued; break;
                default: return;
            }
            s.DecisionTick=result.Tick;
            s.DecisionAt=receivedAt;
            Pending--;
        }

        // The socket can publish a decision between Consume and ReadOrders.
        // Never compare it to the previous pose or an earlier paused tick.
        internal void Refresh(DuelView v,long now)
        {
            if(Count==0) return;
            if(v.PublicAudience || v.Winner>=0) { Clear(); return; }
            for(int i=0;i<Limit;i++)
            {
                ref var s=ref slots[i];
                if(s.Sequence==0) continue;
                var start=s.Start;
                if(v.Seat!=s.Issuer || !v.Controls(start.Seat) || v.Tick<s.InputTick ||
                    now-(s.DecisionAt==0 ? s.InputAt : s.DecisionAt)>=s.Keep ||
                    RidgeSelection.Find(v,start.Id) is not Contact u || !start.SameSighting(u))
                { Remove(start.Id); continue; }
                // Only the owner sees the route and destination after dispatch.
                if(v.Seat!=u.Seat || v.Paused || s.Stage is not (Phase.Accepted or Phase.Adjusted) ||
                    v.Tick<=s.InputTick || v.Tick<s.DecisionTick) continue;
                bool changed=(u.State==Work.Move || u.RouteHeld) &&
                    (u.TargetX!=s.RequestedX || u.TargetY!=s.RequestedY);
                if(changed!=(s.Stage==Phase.Adjusted)) Adjusted+=changed ? 1 : -1;
                s.Stage=changed ? Phase.Adjusted : Phase.Accepted;
                s.X=changed ? u.TargetX : s.RequestedX;
                s.Y=changed ? u.TargetY : s.RequestedY;
            }
        }

        // Repaint timestamps, never enqueue times. A fast decision may arrive
        // before any predicted frame. In that case PreviewAt stays absent.
        internal void Painted(int i,long now)
        {
            ref var s=ref slots[i];
            if(s.Sequence!=0 && s.Stage==Phase.Pending && s.PreviewAt==0) s.PreviewAt=now;
        }

        internal void PaintedSummary(long now)
        {
            for(int i=0;i<Limit;i++) Painted(i,now);
        }

        internal void Movement(int i,DuelView v,Contact u,Vector3 pose,bool visible,long now)
        {
            ref var s=ref slots[i];
            if(!visible || v.Paused || v.PublicAudience || v.Winner>=0 || v.Seat!=u.Seat ||
                s.Stage is not (Phase.Accepted or Phase.Adjusted) || s.MovementAt!=0 ||
                v.Tick<=s.InputTick || v.Tick<s.DecisionTick || !s.Start.SameSighting(u) ||
                s.Start.State==Work.Move || u.X==s.Start.X && u.Y==s.Start.Y ||
                u.TargetX!=s.X || u.TargetY!=s.Y || u.State!=Work.Move && (u.X!=s.X || u.Y!=s.Y) ||
                pose.x==s.Origin.x && pose.z==s.Origin.z) return;
            s.MovementAt=now;
        }

        // Only sample the newest march. A batch must not induce a fresh
        // actor scan every frame. Slot reuse, removal and reset clear identity.
        internal bool RecordTiming(DuelView v,ref MatchIssue.FlightFrame sample)
        {
            ref readonly var s=ref slots[latest];
            if (s.Sequence==0 || v.PublicAudience || !v.Solo || v.Winner>=0 ||
                v.Seat!=s.Issuer || v.Seat!=s.Start.Seat || v.Tick<s.InputTick || v.Tick<s.DecisionTick ||
                RidgeSelection.Find(v,s.Start.Id) is not Contact u || !s.Start.SameSighting(u))
                return false;
            long input=s.InputAt;
            double Elapsed(long stamp) => stamp==0 || stamp<input ? -1 : (stamp-input)*1000d/Clock.Frequency;
            sample.march=s.Sequence;
            sample.pointerQueueMs=s.PointerQueueMs;
            sample.previewMs=Elapsed(s.PreviewAt);
            sample.decisionMs=Elapsed(s.DecisionAt);
            sample.acceptanceMs=Elapsed(s.AcceptedAt);
            sample.movementMs=Elapsed(s.MovementAt);
            return true;
        }
    }

    internal sealed partial class DuelDesk
    {
        // Local diagnostic readers can sample InputAt → PreviewAt, AcceptedAt
        // and MovementAt independently. No timestamp or preview enters a view.
        private readonly RidgeIntent marchIntent=new RidgeIntent();

        partial void OrderSubmitted(long sequence,Directive order,long inputAt,long cueAt)
        {
            if(watch!=null || view==null || ridge==null) return;
            if(order.Action!=Maneuver.March)
            {
                if(ReplacesRoute(order)) marchIntent.Remove(order.Unit);
                return;
            }
            var actor=RidgeSelection.Find(view,order.Unit);
            if(actor!=null && RidgeSelection.CanSelect(view,actor))
                marchIntent.Submit(view,sequence,order,inputAt,ridge.Member(view,actor),localSettings,pointerQueueMs);
        }

        partial void OrderObserved(OrderReceipt receipt,long inputAt)
        {
            if(receipt.Decision && inputAt!=0)
                marchIntent.Decide(receipt.Sequence,receipt.Order,receipt.Result,receipt.ReceivedAt);
        }

        // Native HUD repaint after the cards register their hit areas. No
        // camera history, new controls, simulation writes or speculative route.
        private void DrawMarchIntent(DuelView v)
        {
            if(marchIntent.Count==0 || v.Paused || v.PublicAudience || watch!=null || ridge==null) return;
            var lens=ridge.Lens;
            long now=Clock.GetTimestamp();
            for(int i=0;i<RidgeIntent.Limit;i++)
            {
                ref readonly var s=ref marchIntent[i];
                if(s.Sequence==0 || s.Stage==RidgeIntent.Phase.Queued || v.Seat!=s.Issuer || !v.Controls(s.Start.Seat)) continue;
                if(s.Stage!=RidgeIntent.Phase.Accepted && v.Layout.Contains(s.X,s.Y) &&
                    ui.Project(lens,ridge.Ground(s.X,s.Y),out var p) && !ui.Hit(p*Scale,false))
                {
                    if(s.Stage==RidgeIntent.Phase.Pending)
                    {
                        ui.Fill(Center(p,5),Quiet);
                        marchIntent.Painted(i,now);
                    }
                    else ui.Edge(Center(p,12),s.Stage==RidgeIntent.Phase.Refused ? Coral : Copper,2);
                }
                if(s.AcceptedAt==0 || s.MovementAt!=0 || s.Start.State==Work.Move ||
                    RidgeSelection.Find(v,s.Start.Id) is not Contact u || !s.Start.SameSighting(u)) continue;
                if(u.X==s.Start.X && u.Y==s.Start.Y) continue;
                var pose=ridge.Member(v,u);
                var pixel=lens.WorldToScreenPoint(pose+Vector3.up*RidgeField.Height(v,u));
                bool visible=pixel.z>=lens.nearClipPlane && pixel.z<=lens.farClipPlane &&
                    lens.pixelRect.Contains(pixel) && !ridge.CameraPath.Covered(v,u.Id) &&
                    !ui.Hit(new Vector2(pixel.x,Screen.height-pixel.y),false);
                marchIntent.Movement(i,v,u,pose,visible,now);
            }
        }
    }
}
