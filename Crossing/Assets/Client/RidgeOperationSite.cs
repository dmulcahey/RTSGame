#nullable enable
using UnityEngine;
using static Crossing.FieldHud;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        // A freight operation has three distinct identities. Neither a changed
        // load nor a replacement crane inherits the player's drop position.
        private bool positioningOperation;
        private Directive operationSite;
        private int operationSeat,operationSurvey,operationLoad,operationCrane;

        private static Hull? OperationSiteKind(Contact actor,Directive d)
        {
            if (d.Action==Maneuver.Train && d.Y==0 && d.X>0 && d.X<=(int)RidgeDesigns.Last &&
                RidgeDesigns.Landmark((Hull)d.X)) return (Hull)d.X;
            if (d.Action==Maneuver.Operate && actor.Kind==Hull.Mover && actor.Detail.Load>0 &&
                (FieldOp)d.X is FieldOp.Relocate or FieldOp.Unload &&
                actor.Detail.Payload is Hull.Workshop or Hull.Radiator) return actor.Detail.Payload;
            return null;
        }

        private static string ExactOperationNeed(DuelView v,Contact actor,Directive d)
        {
            if (!v.Layout.WorldScale || actor.Seat!=v.Seat || actor.Id!=d.Unit ||
                actor.Health<=0 || actor.BuildTicks!=0 || OperationSiteKind(actor,d) is not Hull kind)
                return "Operator or payload unavailable.";
            return d.Action==Maneuver.Train ? RidgeDesigns.Eligible(v,actor,kind,d) :
                Crossing.RidgeActions.Need(v,actor,d);
        }

        private bool BeginOperationSite(DuelView v,Directive d)
        {
            if (v!=view || !CanCommand || !v.Layout.WorldScale || !selected.Contains(d.Unit)) return false;
            var actor=RidgeSelection.Find(v,d.Unit);
            if (actor==null || actor.Seat!=v.Seat || !OperationSiteKind(actor,d).HasValue) return false;
            CloseOperations();
            CancelBuild();
            campusOpen=tacticsOpen=crossingsOpen=rosterOpen=utilitiesOpen=ordersOpen=clean=false;
            positioningOperation=true;
            operationRevision=v.ConfigRevision;
            operationSeat=v.Seat;
            operationSurvey=v.Layout.Fingerprint;
            operationSite=d;
            operationLoad=actor.Detail.Load;
            operationCrane=d.Action==Maneuver.Train ? actor.Id :
                (FieldOp)d.X==FieldOp.Relocate ? d.Y : actor.Detail.Destination;
            var crane=RidgeSelection.Find(v,operationCrane);
            if (crane!=null && crane.Seat==v.Seat)
            {
                aimHeading=crane.Heading;
                ridge!.CameraPath.SurveyFocus(crane.X,crane.Y,true);
            }
            painted=Sheet.None;
            return true;
        }

        private Contact? SiteOperator(DuelView v)
        {
            if (!positioningOperation || view!=v || !CanCommand || !v.Layout.WorldScale ||
                v.Seat!=operationSeat || v.ConfigRevision!=operationRevision || v.Layout.Fingerprint!=operationSurvey ||
                !selected.Contains(operationSite.Unit)) return null;
            var actor=RidgeSelection.Find(v,operationSite.Unit);
            var receiver=RidgeSelection.Find(v,operationCrane);
            if (actor==null || actor.Seat!=operationSeat || receiver==null || receiver.Seat!=operationSeat ||
                !OperationSiteKind(actor,operationSite).HasValue || operationLoad!=actor.Detail.Load ||
                operationSite.Action==Maneuver.Operate && (FieldOp)operationSite.X==FieldOp.Unload &&
                    actor.Detail.Destination!=operationCrane) return null;
            return actor;
        }

        private Directive Positioned(int x,int y) =>
            new Directive(operationSite.Action,operationSite.Unit,operationSite.X,operationSite.Y,aimHeading??0,
                OrderFlags.Exact|(operationSite.Action==Maneuver.Operate ? Travel : OrderFlags.None),x,y);

        private bool OperationSiteInput(DuelView v,Vector2 pixel,bool blocked)
        {
            if (!positioningOperation) return false;
            dragging=false;
            if (TargetRight) { CancelBuild(); return true; }
            var actor=SiteOperator(v);
            if (actor==null)
            { CancelBuild(); Notice("Placement cancelled. Check the operator, load and receiver."); return true; }
            if (!ConfirmPinned && (blocked || !TargetLeft && !ConfirmPoint)) return true;
            if (!TrySiteGround(v,pixel,out int x,out int y)) { Notice("Choose a point on the ground."); return true; }
            var order=Positioned(x,y);
            string need=ExactOperationNeed(v,actor,order);
            if (need.Length!=0) { Notice(need); return true; }
            if (!Send(order)) return true;
            CancelBuild();
            painted=Sheet.None;
            Acknowledge(order.Action==Maneuver.Train ? $"Assembly requested at #{actor.Id}." :
                $"Requested drop from #{actor.Id} at crane #{operationCrane}.");
            return true;
        }

        private string operationReason="";
        private Color operationTint;
        private void DrawOperationSite(DuelView v)
        {
            var actor=SiteOperator(v);
            if (actor==null || OperationSiteKind(actor,operationSite) is not Hull kind) return;
            string reason="Choose a position near the highlighted facility.";
            Color colour=White;
            if ((!siteOverHud || fixedPoint.HasValue) && TrySiteGround(v,FieldPixel,out int x,out int y))
            {
                var order=Positioned(x,y);
                reason=ExactOperationNeed(v,actor,order);
                var lot=new RidgeSite(true,operationLoad,v.Seat,kind,x,y,order.Heading,v.Layout.Scale,bank:v.BankOf(v.Seat));
                bool blocked=reason.Length!=0;
                bool busy=!blocked && RidgeSiting.InUse(v,lot,actor.Id);
                colour=blocked ? Coral : busy ? Amber : Mint;
                DrawSiteFootprint(lot,colour,blocked);
                if (!blocked) reason=busy ? "Occupied. Work may wait until the site clears." :
                    "Click or press Enter to confirm. Esc cancels.";
            }
            if (RidgeSelection.Find(v,operationCrane) is Contact receiver)
            {
                DrawSiteFootprint(new RidgeSite(receiver,bank:v.BankOf(receiver.Seat)),White);
                if (trafficHints && receiver.Kind==Hull.Crane)
                    DrawSiteReach(v,new RidgeSite(receiver,bank:v.BankOf(receiver.Seat)),Crossing.RidgeActions.CraneReach,fromSensor:true);
                else if (trafficHints && receiver.Kind==Hull.Substation)
                    DrawSiteReach(v,new RidgeSite(receiver,bank:v.BankOf(receiver.Seat)),v.Layout.Scale.Service(kind));
            }
            operationReason=reason;
            operationTint=colour;
        }

        internal static readonly Rect OperationSiteCard=new(16,119,450,98);

        private void DrawOperationSiteCard(DuelView v)
        {
            var actor=SiteOperator(v);
            if (actor==null || OperationSiteKind(actor,operationSite) is not Hull kind) return;
            ui.Card(OperationSiteCard);
            string action=operationSite.Action==Maneuver.Train ? "Assemble" : "Unload";
            ui.Fit(new Rect(28,124,314,28),$"{action} {RidgeOrders.Name(kind)}   ·   #{operationCrane}",16,White,true);
            ui.Button(new Rect(348,124,106,30),"Cancel   Esc",CancelBuild,size:15);
            ui.Fit(new Rect(28,158,426,24),operationReason,15,operationTint);
            ui.Fit(new Rect(28,182,426,24),operationSite.Action==Maneuver.Train ?
                OperationPrice(v.Config.Price(kind),v.Config.RareCost(kind)) :
                $"Mover #{actor.Id}   ·   Payload #{operationLoad}   ·   Crane #{operationCrane}",14,Quiet);
        }
    }
}
