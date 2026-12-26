#nullable enable
using System;
using System.Globalization;
using UnityEngine;
using static Crossing.FieldHud;
using Target = Crossing.RidgeSelection.Target;
using Subject = Crossing.RidgeSelection.Subject;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        // An explicit bearing overrides bank alignment until reset. Numeric
        // positions are pinned to the survey and never follow the camera.
        private int? aimHeading;
        private (int X,int Y)? fixedPoint;
        private string? coordinateText;
        private bool coordinateError,trafficHints=true,gunHints=true,sightHints;
        private float rotateAgain;
        private bool SiteAiming => choosingHome || placement.HasValue || PlacingCampus || positioningOperation;
        private bool CanTurn => homeCrew==0 && placement!=Hull.Ferry;
        private bool ConfirmPoint => !dispatchEdge.HasValue && keys.Down(RidgeKey.Confirm);
        private bool ConfirmPinned => fixedPoint.HasValue && ConfirmPoint;

        private void ResetAim()
        {
            aimHeading=null;
            fixedPoint=null;
            coordinateText=null;
            coordinateError=false;
            positioningOperation=false;
            rotateAgain=0;
        }

        private Target PlacementTarget(DuelView v,Vector2 pixel,Hull kind)
        {
            if (v.Layout.WorldScale && fixedPoint.HasValue)
            {
                var p=fixedPoint.Value;
                return new Target(kind==Hull.Ferry ? Subject.Shore : Subject.Ground,-1,p.X,p.Y);
            }
            if (v.Layout.WorldScale && kind==Hull.Dock && aimHeading.HasValue)
            {
                // A rotated dock can fit where a bank-normal one would fail.
                // Project the chosen bearing, then validate at the exact lip.
                if (v.Layout.Coast is RidgeCoast coast && ridge!.CoastPick(pixel,out int x,out int y,shore:true) &&
                    coast.TryDock(x,y,out var dock,RidgePier.For(v.Layout.WorldScale,v.Layout.Scale).DryLength,aimHeading))
                    return new Target(Subject.Ground,-1,dock.X,dock.Y);
            }
            return RidgeSelection.SiteAt(ridge!,v,pixel,kind);
        }

        private bool TrySiteGround(DuelView v,Vector2 pixel,out int x,out int y)
        {
            if (v.Layout.WorldScale && fixedPoint.HasValue)
            { (x,y)=fixedPoint.Value; return true; }
            return ridge!.TryGround(pixel,out x,out y);
        }

        private int PlacementHeading(DuelView v,Hull kind,Target target)
        {
            if (!v.Layout.WorldScale || kind==Hull.Ferry) return 0;
            if (aimHeading.HasValue) return aimHeading.Value;
            if (kind==Hull.Dock && target.What==Subject.Ground && v.Layout.Coast is RidgeCoast coast &&
                coast.TryDock(target.X,target.Y,out var site)) return site.Heading;
            return 0;
        }

        private bool CurrentAim(DuelView v,Vector2 pixel,out int x,out int y,out int heading)
        {
            heading=aimHeading??0;
            if (choosingHome && homePinned)
            {
                if (homeCrew!=0 && crewAim.HasValue) { (x,y)=crewAim.Value; return true; }
                if (homePreview!=null) { x=homePreview.Site.X; y=homePreview.Site.Y; return true; }
            }
            if (placement is Hull kind)
            {
                var target=PlacementTarget(v,pixel,kind);
                heading=PlacementHeading(v,kind,target);
                (x,y)=(target.X,target.Y);
                return target.What!=Subject.None;
            }
            return TrySiteGround(v,pixel,out x,out y);
        }

        private static string Degrees(int heading) => (heading*.1).ToString("0.#",CultureInfo.InvariantCulture)+"°";

        // Screen position is the last input for a pointer order. Keyboard
        // rotation changes only the angle, even on a pinned or invalid site.
        private bool AdjustAim(DuelView v,Vector2 pixel)
        {
            if (!v.Layout.WorldScale || !SiteAiming && !(PlacingBridge && v.Layout.FreeSpans) ||
                homePending || ridge==null) return false;
            if (keys.Down(RidgeKey.Coordinates))
            {
                coordinateText="";
                coordinateError=false;
                painted=Sheet.None;
                return true;
            }
            if (PlacingBridge) return false;
            if (keys.Down(RidgeKey.Unpin))
            {
                fixedPoint=null;
                homePinned=false;
                return true;
            }
            if (CanTurn && placement!=Hull.Dock && keys.Down(RidgeKey.Traffic)) trafficHints=!trafficHints;
            if (!PlacingCampus && !positioningOperation && CanTurn && placement!=Hull.Dock)
            {
                if (keys.Down(RidgeKey.Guns)) gunHints=!gunHints;
                if (keys.Down(RidgeKey.Sight)) sightHints=!sightHints;
            }
            if (!CanTurn) return false;
            int direction=keys.Held(RidgeKey.Next) ? 1 : keys.Held(RidgeKey.Previous) ? -1 : 0;
            bool fresh=keys.Down(RidgeKey.Next) || keys.Down(RidgeKey.Previous);
            bool reset=keys.Down(RidgeKey.ResetAngle),align=keys.Down(RidgeKey.Align);
            if (!reset && !align && (direction==0 || !fresh && Time.unscaledTime<rotateAgain)) return false;
            bool valid=CurrentAim(v,pixel,out int x,out int y,out int heading);
            if (reset) aimHeading=null;
            else if (align)
            {
                if (!valid) return true;
                long best=long.MaxValue;
                foreach (var unit in v.Contacts)
                {
                    if (unit.Seat!=v.Seat || unit.Health<=0 || RidgeStats.Mobile(unit.Kind)) continue;
                    long dx=(long)unit.X-x,dy=(long)unit.Y-y;
                    long distance=dx*dx+dy*dy;
                    if (distance>=best) continue;
                    best=distance;
                    aimHeading=unit.Heading;
                }
                if (best==long.MaxValue) Notice("No friendly building to align with.");
            }
            else
            {
                int step=RidgeAlt ? 1 : RidgeShift ? 10 : 150;
                aimHeading=(heading+direction*step+RidgeHeading.Turn)%RidgeHeading.Turn;
                rotateAgain=Time.unscaledTime+(fresh ? .35f : .075f);
            }
            if (choosingHome && valid) SampleHome(v,x,y);
            return false;
        }

        private static bool ParsePosition(string text,bool bearing,out int x,out int y,out int heading)
        {
            x=y=heading=0;
            var fields=text.IndexOf(',')>=0 ? text.Split(',') : text.Split(new[]{' '},StringSplitOptions.RemoveEmptyEntries);
            for (int i=0;i<fields.Length;i++) fields[i]=fields[i].Trim();
            if (fields.Length<2 || fields.Length>(bearing ? 3 : 2) ||
                !int.TryParse(fields[0],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out x) ||
                !int.TryParse(fields[1],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out y)) return false;
            if (fields.Length==2) return true;
            if (!decimal.TryParse(fields[2],NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var degrees) ||
                degrees<0 || degrees>=360 || degrees*10!=decimal.Truncate(degrees*10)) return false;
            heading=(int)(10*degrees);
            return true;
        }

        private bool ReadCoordinates(DuelView? v)
        {
            if (coordinateText==null) return false;
            if (v==null || !v.Layout.WorldScale || !SiteAiming && !PlacingBridge ||
                (choosingHome ? !HomeReady(v) || homePending : !CanCommand) || adminOpen || confirming ||
                keys.Down(RidgeKey.Cancel) || Input.GetMouseButtonDown(1))
            {
                coordinateText=null;
                painted=Sheet.None;
                return true;
            }
            foreach (char c in Input.inputString)
            {
                if (c=='\b') { if (coordinateText.Length>0) coordinateText=coordinateText.Substring(0,coordinateText.Length-1); }
                else if ((c>='0' && c<='9' || c is '-' or '+' or ' ' or ',' or '.') && coordinateText.Length<40)
                    coordinateText+=c;
            }
            if (ConfirmPoint)
            {
                bool span=PlacingBridge;
                if (!ParsePosition(coordinateText,!span && CanTurn,out int x,out int y,out int heading) ||
                    (span ? x<v.Layout.Top || y<v.Layout.Top || x>v.Layout.Bottom || y>v.Layout.Bottom :
                        !DirectiveCodec.Point(x,y) || !v.Layout.Contains(x,y)))
                { coordinateError=true; return true; }
                if (span) PinSpan(x,y);
                else
                {
                    if (coordinateText.Split(new[]{' ',','},StringSplitOptions.RemoveEmptyEntries).Length==3)
                        aimHeading=heading;
                    fixedPoint=(x,y);
                    if (choosingHome) PinHome(v,x,y);
                    ridge!.CameraPath.SurveyFocus(x,y);
                }
                coordinateText=null;
                painted=Sheet.None;
            }
            return true;
        }

        private RidgeSite? PreviewLot(DuelView v,int x,int y,int heading)
        {
            if (PlacingCampus) return WorksGhost(v,x,y,heading).Footprint(v.Seat,v.Own);
            if (!positioningOperation) return RidgeSiting.Site(v.Layout,0,v.Seat,placement??Hull.Base,x,y,heading,bank:v.BankOf(v.Seat));
            if (SiteOperator(v) is Contact owner && OperationSiteKind(owner,operationSite) is Hull kind)
                return new RidgeSite(true,operationLoad,v.Seat,kind,x,y,heading,v.Layout.Scale,bank:v.BankOf(v.Seat));
            return null;
        }

        private bool ShowAimControls(DuelView v)=>v.Layout.WorldScale && !homePending && (SiteAiming || PlacingBridge);
        internal static Rect AimCard(bool home,bool campus,bool operation,bool turn)
        {
            float top=home ? 79 : campus ? CampusSiteCard.yMax+8 :
                operation ? OperationSiteCard.yMax+8 : OperationSiteCard.y;
            return new Rect(OperationSiteCard.x,top,OperationSiteCard.width,turn ? 102 : 56);
        }
        private Rect CurrentAimCard=>AimCard(choosingHome,PlacingCampus,positioningOperation,CanTurn);
        internal static Rect CoordinateCard(float w,float h)=>new((w-504)*.5f,(h-160)*.5f,504,160);

        private void DrawAimControls(DuelView v)
        {
            if (!ShowAimControls(v)) return;
            if (positioningOperation) DrawOperationSiteCard(v);
            if (SiteAiming)
            {
                var card=CurrentAimCard;
                float top=card.y,width=card.width;
                bool turn=CanTurn;
                ui.Surface(card);
                bool target=CurrentAim(v,FieldPixel,out int x,out int y,out int heading);
                string position=target ? $"X {x}   Y {y} mm" : "Aim at the ground";
                string lockText=fixedPoint.HasValue ? "Pinned   ·   Enter confirms   ·   Backspace releases" : Shortcut(RidgeKey.Coordinates)+"   coordinates";
                string bearing=turn ? "   ·   "+Degrees(heading) : "";
                ui.Fit(new Rect(28,top+3,width-24,23),position+bearing+"   ·   "+lockText,15,Mint,true);
                if (turn)
                {
                    ui.Fit(new Rect(28,top+26,width-24,23),$"{Shortcut(RidgeKey.Previous)} / {Shortcut(RidgeKey.Next)}   Turn 15°   ·   Shift 1°   ·   Alt 0.1°   ·   {Shortcut(RidgeKey.ResetAngle)} reset   ·   {Shortcut(RidgeKey.Align)} align",15,White);
                    string State(bool on)=>on ? "on" : "off";
                    string hints=placement==Hull.Dock ? "Slip and exit marked   ·   Amber warns of obstructions" :
                        PlacingCampus || positioningOperation ?
                        $"{Shortcut(RidgeKey.Traffic)} Access {State(trafficHints)}   ·   {Shortcut(RidgeKey.Align)} copies nearest friendly building" :
                        $"{Shortcut(RidgeKey.Traffic)} Access {State(trafficHints)}   ·   {Shortcut(RidgeKey.Guns)} Range {State(gunHints)}   ·   {Shortcut(RidgeKey.Sight)} Sight {State(sightHints)}";
                    ui.Fit(new Rect(28,top+49,width-24,23),hints,14,Quiet);
                }
                string note=turn ? placement==Hull.Dock && !aimHeading.HasValue ? "Aligned to bank" :
                     $"Heading clockwise from north   ·   {Shortcut(RidgeKey.Align)} copies nearest friendly building" : "Click to choose   ·   Esc cancels";
                if (turn && target && placement!=Hull.Dock && v.Layout.Contains(x,y) &&
                    PreviewLot(v,x,y,heading) is RidgeSite site)
                {
                    var ground=site.Foundation(v.Layout);
                    note=$"{site.LocalHalfX*.002:0.###} × {site.LocalHalfY*.002:0.###} m   ·   Floor {ground.Floor}   ·   Cut {ground.Cut}   ·   Fill {ground.Fill} mm";
                }
                ui.Fit(new Rect(28,top+(turn ? 72 : 26),width-24,23),note,14,Quiet);
            }
            if (coordinateText==null) return;
            ui.Block(new Rect(0,0,ui.W,ui.H));
            var coordinates=CoordinateCard(ui.W,ui.H);
            float left=coordinates.x,y0=coordinates.y;
            ui.Card(coordinates);
            string title=PlacingBridge ? "West Y and east Y in mm" :
                CanTurn ? "X and Y in mm, optional heading in degrees" : "X and Y in mm";
            ui.Fit(new Rect(left+16,y0+11,472,29),title,18,White,true);
            ui.Fit(new Rect(left+16,y0+42,472,30),coordinateText+"_",19,Mint,true);
            string help=PlacingBridge ? $"Enter two bank Y values in {v.Layout.Top}–{v.Layout.Bottom} mm." :
                CanTurn ? "Check map bounds and heading 0–359.9°." : "Enter X and Y inside the map.";
            ui.Fit(new Rect(left+16,y0+76,472,30),coordinateError ? help :
                PlacingBridge ? "Example   -35000, -32500" : "X increases east, Y south. Separate values with a comma.",15,coordinateError ? Coral : Quiet);
            ui.Fit(new Rect(left+16,y0+112,472,28),"Enter pins the preview   ·   Esc returns without changing it",16,White);
        }
    }
}
