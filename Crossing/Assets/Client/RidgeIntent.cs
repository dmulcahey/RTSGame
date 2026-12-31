#nullable enable
using System;
using System.Collections.Generic;
using Unity.Mathematics;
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
        // Slot order determines both overlapping preview colors and free-list
        // reuse after expiry. Index occupied slots in that order. Each summary
        // bit covers one nonempty 64-slot word, including the partial tail.
        private readonly ulong[] words=new ulong[(Limit+63)>>6];
        private readonly ulong[] pages=new ulong[(Limit+4095)>>12];
        private int cursor,available,latest,unpainted;
        private DuelView? checkedReport;
        private long nextExpiry;
#if UNITY_EDITOR
        // Count inspected slots, including a pass which finds nothing to change.
        internal int RefreshVisits { get; private set; }
        internal int SummaryVisits { get; private set; }
#endif
        internal int Count=>units.Count;
        internal int Pending { get; private set; }
        internal int Adjusted { get; private set; }
        internal ref readonly Sample this[int i]=>ref slots[i];

        // Main thread only. Refresh may remove the current slot. No additions
        // or other removals until enumeration ends. A packed prefix needs no
        // bit operations, even when Refresh expires the entire prefix.
        internal ActiveSlots Active=>new ActiveSlots(this);
        internal struct ActiveSlots
        {
            private readonly RidgeIntent owner;
            private readonly bool packed;
            private int left,page,word,current;
            private ulong occupied,bits;
            internal ActiveSlots(RidgeIntent owner)
            {
                this.owner=owner;
                left=owner.Count;
                packed=left==Limit || owner.available==0;
                page=word=current=-1;
                occupied=bits=0;
            }
            public ActiveSlots GetEnumerator()=>this;
            public int Current=>current;
            public bool MoveNext()
            {
                if(left==0) return false;
                left--;
                if(packed) { current++; return true; }
                if(bits==0)
                {
                    while(occupied==0) occupied=owner.pages[++page];
                    word=(page<<6)+math.tzcnt(occupied);
                    occupied&=occupied-1;
                    bits=owner.words[word];
                }
                current=(word<<6)+math.tzcnt(bits);
                bits&=bits-1;
                return true;
            }
        }

        internal void Clear()
        {
            if(Count==Limit)
            {
                Array.Clear(slots,0,Limit);
                Array.Clear(words,0,words.Length);
                Array.Clear(pages,0,pages.Length);
                units.Clear();
            }
            else foreach(int i in Active) Remove(slots[i].Start.Id);
            checkedReport=null;
            Pending=Adjusted=cursor=available=latest=unpainted=0;
        }

        internal void Remove(int id)
        {
            if(!units.TryGetValue(id,out int i)) return;
            checkedReport=null;
            if(slots[i].Stage==Phase.Pending)
            {
                Pending--;
                if(slots[i].PreviewAt==0) unpainted--;
            }
            if(slots[i].Stage==Phase.Adjusted) Adjusted--;
            slots[i]=default;
            int word=i>>6;
            words[word]&=~(1UL<<i);
            if(words[word]==0) pages[word>>6]&=~(1UL<<word);
            units.Remove(id);
            free[available++]=i;
        }

        internal void Submit(DuelView v,long sequence,Directive order,long inputAt,Vector3 origin,
            RidgeLocalSettings? settings=null,double pointerQueueMs=-1)
        {
            if(sequence<=0 || order.Action!=Maneuver.March || v.Winner>=0 || v.IsAllSeatsObserver ||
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
            int word=i>>6;
            words[word]|=1UL<<i;
            pages[word>>6]|=1UL<<word;
            latest=i;
            slots[i]=new Sample { Issuer=v.Seat,Sequence=sequence,Start=u,Origin=origin,InputAt=inputAt,
                PointerQueueMs=pointerQueueMs,
                InputTick=v.Tick,X=order.X,Y=order.Y,RequestedX=order.X,RequestedY=order.Y,
                Keep=settings==null ? Lifetime : Duration(settings[RidgeLocalSettings.Preview]) };
            checkedReport=null;
            Pending++;
            unpainted++;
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
            checkedReport=null;
            Pending--;
            if(s.PreviewAt==0) unpainted--;
        }

        // The socket can publish a decision between Consume and ReadOrders.
        // Never compare it to the previous pose or an earlier paused tick.
        internal void Refresh(DuelView v,long now)
        {
            // PollSession drains receipts even without a new report. Only
            // reuse the immutable roster and route checks. A decision can
            // change the route check and restart the lifetime on this report.
            if(Count==0 || ReferenceEquals(v,checkedReport) && now<nextExpiry) return;
            if(v.IsAllSeatsObserver || v.Winner>=0) { Clear(); return; }
            long next=long.MaxValue;
            foreach(int i in Active)
            {
#if UNITY_EDITOR
                RefreshVisits++;
#endif
                ref var s=ref slots[i];
                var start=s.Start;
                long since=s.DecisionAt==0 ? s.InputAt : s.DecisionAt;
                if(v.Seat!=s.Issuer || !v.Controls(start.Seat) || v.Tick<s.InputTick ||
                    now-since>=s.Keep ||
                    RidgeSelection.Find(v,start.Id) is not Contact u || !start.SameSighting(u))
                { Remove(start.Id); continue; }
                next=Math.Min(next,since+s.Keep);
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
            nextExpiry=next;
            checkedReport=Count!=0 && v.IsPublished ? v : null;
        }

        // Repaint timestamps, never enqueue times. A fast decision may arrive
        // before any predicted frame. In that case PreviewAt stays absent.
        internal void Painted(int i,long now)
        {
            ref var s=ref slots[i];
            if(s.Sequence!=0 && s.Stage==Phase.Pending && s.PreviewAt==0 && now!=0)
            {
                s.PreviewAt=now;
                unpainted--;
            }
        }

        internal void PaintedSummary(long now)
        {
            if(unpainted==0) return;
            foreach(int i in Active)
            {
#if UNITY_EDITOR
                SummaryVisits++;
#endif
                Painted(i,now);
                if(unpainted==0) break;
            }
        }

        internal void Movement(int i,DuelView v,Contact u,Vector3 pose,bool visible,long now)
        {
            ref var s=ref slots[i];
            if(!visible || v.Paused || v.IsAllSeatsObserver || v.Winner>=0 || v.Seat!=u.Seat ||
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
            if (s.Sequence==0 || v.IsAllSeatsObserver || !v.Solo || v.Winner>=0 ||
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
                if(PlanRow.ReplacesRoute(order)) marchIntent.Remove(order.Unit);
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

        // Validate the submitted lens once per layout, then require a color
        // pose for each response. Member's report fallback is for previews.
        internal readonly ref struct MarchFrame
        {
            private readonly RidgeField field;
            private readonly DuelView? submitted;
            internal MarchFrame(RidgeField field,DuelView view)
            {
                this.field=field;
                submitted=ReferenceEquals(field.InputReport(view),view) ? view : null;
            }
            internal bool TryPose(Contact unit,out Vector3 position)
            {
                position=default;
                return submitted!=null && field.TryPose(submitted,unit,out position);
            }
        }

        internal static Rect MarchMark(Vector2 p,bool pending)=>Center(p,pending ? 5 : 12);

        // Native HUD repaint after the cards register their hit areas. No
        // camera history, new controls, simulation writes or speculative route.
        private void DrawMarchIntent(DuelView v,MarkerLayout? field=null)
        {
            if(marchIntent.Count==0 || v.Paused || v.IsAllSeatsObserver || watch!=null || ridge==null) return;
            var lens=ridge.Lens;
            var frame=new MarchFrame(ridge,v);
            long now=Clock.GetTimestamp();
            foreach(int i in marchIntent.Active)
            {
                ref readonly var s=ref marchIntent[i];
                if(s.Stage==RidgeIntent.Phase.Queued || v.Seat!=s.Issuer || !v.Controls(s.Start.Seat)) continue;
                if(s.Stage!=RidgeIntent.Phase.Accepted && v.Layout.Contains(s.X,s.Y) &&
                    ui.Project(lens,ridge.Ground(s.X,s.Y),out var p) && !ui.Hit(p*Scale,false))
                {
                    bool pending=s.Stage==RidgeIntent.Phase.Pending;
                    var cue=MarchMark(p,pending);
                    // The isolated latency trace paints the field alone.
                    // In play, aim controls can be drawn after this pass.
                    if(field==null || field.OnField(field.Bounds(ui,cue)))
                    {
                        if(pending)
                        {
                            ui.Fill(cue,Quiet);
                            marchIntent.Painted(i,now);
                        }
                        else ui.Edge(cue,s.Stage==RidgeIntent.Phase.Refused ? Coral : Copper,2);
                    }
                }
                if(s.AcceptedAt==0 || s.MovementAt!=0 || s.Start.State==Work.Move ||
                    RidgeSelection.Find(v,s.Start.Id) is not Contact u || !s.Start.SameSighting(u)) continue;
                if(u.X==s.Start.X && u.Y==s.Start.Y || !frame.TryPose(u,out var pose)) continue;
                var pixel=lens.WorldToScreenPoint(pose+Vector3.up*RidgeField.Height(v,u));
                bool visible=pixel.z>=lens.nearClipPlane && pixel.z<=lens.farClipPlane &&
                    lens.pixelRect.Contains(pixel) && !ridge.CameraPath.Covered(v,u.Id) &&
                    !ui.Hit(ui.HudPixel(pixel),false) && (field==null || field.OnField(Center(ui.HudPixel(pixel)/Scale,1)));
                marchIntent.Movement(i,v,u,pose,visible,now);
            }
        }
    }
}
