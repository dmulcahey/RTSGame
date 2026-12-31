#nullable enable
using System;
using UnityEngine;
using static Crossing.FieldHud;
using Subject = Crossing.RidgeSelection.Subject;
using Target = Crossing.RidgeSelection.Target;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        private enum FieldGesture { Context, Move, AttackMove }
        private enum FieldPreference { Travel, Destination, Rally }
        private FieldGesture fieldGesture;
        private bool cautiousTravel,autoRally,exactGroup;
        private bool RidgeAlt => dispatchEdge.HasValue ? HeldAtEdge(RidgeInputAcquisition.Chord.Alt) : RidgeBindings.Alt;
        private bool AttackHeld => dispatchEdge.HasValue ? keys.Available(RidgeKey.AttackMove) &&
            HeldAtEdge(RidgeInputAcquisition.Chord.Attack) : keys.Held(RidgeKey.AttackMove);
        private FieldGesture Gesture => !keys.TapAttack && AttackHeld ? FieldGesture.AttackMove :
            RidgeAlt ? FieldGesture.Move : fieldGesture;
        private OrderFlags Travel => cautiousTravel ? OrderFlags.Cautious : OrderFlags.Direct;

        // These choices apply only when the player issues an order. Selection,
        // camera movement and stance changes never rewrite a pending route.
        private void ArmGesture(FieldGesture gesture)
        {
            if (!CanCommand || view==null) return;
            CancelBuild();
            ordersOpen=false;
            fieldGesture=gesture;
            painted=Sheet.None;
            string key=keyboardAim ? "Enter" : "Right-click";
            Notice(gesture==FieldGesture.AttackMove ? $"{key} to attack-move. Esc cancels." :
                $"{key} to move to the exact point. Esc cancels.");
        }

        private Target BareGround(Vector2 pixel)
        {
            var scene=ridge!;
            return scene.CoastPick(pixel,out int x,out int y) ? new Target(Subject.Water,-1,x,y) :
                RidgeSelection.SiteAt(scene,pixel);
        }

        private OrderFlags IntentFlags(Maneuver action,FieldGesture gesture) =>
            HumanFlags(action,gesture,Travel,autoRally,exactGroup,RidgeShift);

        private static OrderFlags HumanFlags(Maneuver action,FieldGesture gesture,OrderFlags travel,bool autoRally,
            bool exactGroup,bool append)
        {
            if (action is Maneuver.Rally or Maneuver.RallyNode)
                return autoRally && gesture==FieldGesture.Context ? OrderFlags.None : OrderFlags.Exact;
            bool queueable=RidgeStanding.Queueable(action);
            var flags=queueable || RidgeSiting.IsPlacement(action) ||
                action is Maneuver.SiteWorks or Maneuver.ResumeSite or Maneuver.Engineer or Maneuver.SiteBridge or Maneuver.Breach or
                    Maneuver.Recover or Maneuver.Land or Maneuver.Shelter or Maneuver.ClearSite or Maneuver.Operate or
                    Maneuver.Found ? travel : OrderFlags.None;
            if (queueable && append) flags|=OrderFlags.Append;
            if (action==Maneuver.March)
            {
                if (gesture==FieldGesture.AttackMove) flags|=OrderFlags.AttackMove;
                if (gesture==FieldGesture.Move || exactGroup) flags|=OrderFlags.Exact;
            }
            return flags;
        }

        private bool SendField(Directive d) => SendFieldMember(d) && (!planning || PlannedNotice());

        private bool SendFieldMember(Directive d)
        {
            if (view==null) return SendMember(d);
            var flags=d.Flags|IntentFlags(d.Action,FieldGesture.Context);
            return SendIntent(new Directive(d.Action,d.Unit,d.X,d.Y,d.Heading,flags,d.X2,d.Y2));
        }

        private bool SendIntent(Directive order)
        {
            if ((order.Flags&OrderFlags.Append)!=0)
            {
                var v=view;
                if (v==null) return false;
                var actor=RidgeSelection.Find(v,order.Unit);
                if (actor==null || !RidgeOrders.CanAppend(v,actor,order))
                {
                    const string reason="Only mobile crews can queue this order.";
                    if (planning) return RefusePlanGesture(reason);
                    Notice(reason);
                    return false;
                }
                // Do not infer another owner's queue from redacted reports or
                // local plans. The authority checks it on submission.
                if (actor.Seat!=v.Seat) return SendMember(order);
                int pending=actor.Orders.Length;
                if (planning)
                    foreach (var row in plans)
                        foreach (var d in row.Orders)
                            if (d.Unit==order.Unit && (PlanRow.PlannedRoute(d) || d.Action==Maneuver.Stop))
                                pending=(d.Flags&OrderFlags.Append)!=0 ? pending+1 : 0;
                if (pending>=DirectiveCodec.QueueLimit)
                {
                    string reason=$"Queue full for #{order.Unit}. Replace its route or stop it first.";
                    if (planning) return RefusePlanGesture(reason+" This gesture was not added.");
                    Notice(reason);
                    return false;
                }
            }
            return SendMember(order);
        }

        private static string CommandLabel(RidgeOrders.Order order)
        {
            if (order.Action==Maneuver.March && (order.Flags&OrderFlags.AttackMove)!=0) return "Attack-move";
            if (order.Action==Maneuver.March && (order.Flags&OrderFlags.Exact)!=0) return "Exact move";
            if (order.Action is Maneuver.Rally or Maneuver.RallyNode)
                return (order.Flags&OrderFlags.Exact)!=0 ? "Pinned rally" : "Automatic rally";
            return order.Action==Maneuver.Attack && (order.Flags&OrderFlags.Direct)!=0 ? "Focus fire" : "";
        }

        internal static Rect IntentCard=>new(OrdersCard.xMax+8,OrdersCard.y,362,OrdersCard.height);

        private void DrawIntentChoices(DuelView v,RidgeTotals t)
        {
            float x=IntentCard.x;
            ui.Card(IntentCard);
            void Say(int y,string text,Color colour,bool bold=false) =>
                ui.Fit(new Rect(x+13,y,336,25),text,15,colour,bold);
            void Pair(FieldPreference preference,string left,string right,bool second,Action<bool> choose)
            {
                int y=182+63*(int)preference;
                ui.Button(new Rect(x+13,y,165,33),left,()=>choose(false),active:!second,size:15,binding:new HudTarget((int)preference,0));
                ui.Button(new Rect(x+184,y,165,33),right,()=>choose(true),active:second,size:15,binding:new HudTarget((int)preference,1));
            }
            Say(129,"FIELD ORDERS",Mint,true);
            Say(155,"Travel, hauling and escort",Quiet);
            Pair(FieldPreference.Travel,"Direct","Cautious",cautiousTravel,b=>cautiousTravel=b);
            Say(219,"Group destination",Quiet);
            Pair(FieldPreference.Destination,"Formation","Same point",exactGroup,b=>exactGroup=b);
            Say(282,"Rally point or source",Quiet);
            Pair(FieldPreference.Rally,"Pinned","Automatic",autoRally,b=>autoRally=b);
            ui.Button(new Rect(x+13,351,165,36),"Exact move   Alt",()=>ArmGesture(FieldGesture.Move),
                enabled:t.Group.CanMarch,size:15);
            ui.Button(new Rect(x+184,351,165,36),"Attack-move   "+Shortcut(RidgeKey.AttackMove),()=>ArmGesture(FieldGesture.AttackMove),
                enabled:t.Group.CanMarch,size:15);
            Say(391,"Alt or "+Shortcut(RidgeKey.AttackMove)+" to move through targets. F1 for controls.",White);
            Say(416,"Shift queues. "+Shortcut(RidgeKey.Append)+" toggles queue and add.",White);
            Say(441,"Alt + group number selects the carriers.",Quiet);
            string queue="Select one crew to inspect its queue.";
            if (t.Count==1 && t.First is Contact u)
            {
                var q=u.Orders;
                queue=q.Length==0 ? $"#{u.Id}   ·   No queued orders" :
                    $"#{u.Id}   ·   {q.Length} queued   ·   Next   {LegName(q[0])}";
            }
            Say(466,queue,Mint,true);
            ui.Button(new Rect(x+13,495,165,35),"Stop",StopSelection,enabled:t.CanStop,size:15);
            ui.Button(new Rect(x+184,495,165,35),"Stop + reset",()=>StopSelection(true),enabled:t.CanStop,size:15);
            Say(533,"Reset also restores free fire.",Quiet);
        }

        private static string LegName(Directive d) => d.Action==Maneuver.March ?
            ((d.Flags&OrderFlags.AttackMove)!=0 ? "Attack-move" : "Move")+$" {d.X}, {d.Y}" :
            d.Action==Maneuver.Gather ? $"Gather from {d.X}" : $"{d.Action} #{d.X}";
    }
}
