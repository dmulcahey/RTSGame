#nullable enable
using System;
using UnityEngine;
using static Crossing.FieldHud;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        // Zero is a folded foundry. Null alone means there is no active pick.
        private int? campusActor;
        private int campusSeat,campusSurvey,campusRevision;
        private Vector2 campusPixel;
        private bool campusOverHud;
        private Directive? campusRequest;
        private CampusReport campusTrip;
        private string campusAdvice="",campusAddress="";
        private Color campusTint;
        private bool PlacingCampus=>campusOpen && campusActor.HasValue;
        private const string CampusSiteHint="Click the ground or press Enter to confirm. Right-click or Esc cancels.";
        private static CampusReport WorksGhost(DuelView v,int x,int y,int heading)=>new CampusReport
        {
            X=x,Y=y,Phase=SitePhase.Cold,Independent=v.Own!=Side.FarShore,WorldScale=v.Layout.WorldScale,Heading=heading
        };
        private static string WorksSize(DuelView v,bool anchor=false)
        {
            var ghost=WorksGhost(v,0,0,0);
            ghost.Committed=anchor;
            if (!v.Layout.WorldScale && v.Own==Side.FarShore) return $"{ghost.Width(v.Own)*.001f:g} m";
            return $"{ghost.Width(v.Own)*.001f:g} × {ghost.Depth(v.Own)*.001f:g} m";
        }

        private static string CampusLocation(RidgeMap map,int x,int y) =>
            $"{Math.Abs((long)x-RidgeLayout.OriginX)*.001:0.###} m {(x<RidgeLayout.OriginX?"W":"E")}   "+
            $"{Math.Abs((long)map.MainY-y)*.001:0.###} m {(y<map.MainY?"N":"S")} of Main";

        private static int CampusReserve(DuelView v,int x,int y) =>
            CampusReport.PrimeAt(v.Layout,x,y)?v.Config.WorksPrime:v.Config.WorksStock;

        private void ClearCampusSite()
        {
            campusActor=null;
            campusTrip=default;
            campusOverHud=true;
            campusAdvice=campusAddress="";
        }

        private void BeginCampusSite(DuelView v,int actor)
        {
            if(!CanCommand || !campusOpen || planning && !v.Layout.WorldScale || view!=v || !v.Layout.FreePlacement) return;
            CancelBuild();
            if (v.Layout.WorldScale) aimHeading=v.HomeWorks.Heading;
            campusActor=actor;
            campusSeat=v.Seat;
            campusSurvey=v.Layout.Fingerprint;
            campusRevision=v.ConfigRevision;
            campusOverHud=true;
            CheckCampusSite(v);
            painted=Sheet.None;
        }

        // A stale gesture must never borrow a different worker or a new price.
        private bool CheckCampusSite(DuelView v)
        {
            if(!PlacingCampus) return false;
            if(CanCommand && (!planning || v.Layout.WorldScale) && v.Layout.FreePlacement && v.Seat==campusSeat &&
                v.Layout.Fingerprint==campusSurvey && v.ConfigRevision==campusRevision &&
                v.HomeWorks.Health>0 && v.HomeWorks.Builder==0)
            {
                if(v.Own==Side.FarShore && campusActor==0 &&
                    v.HomeWorks.Phase is SitePhase.Cold or SitePhase.Moving) return true;
                var crew=RidgeSelection.Find(v,campusActor.GetValueOrDefault());
                if(v.Own==Side.Custodians && v.HomeWorks.Phase==SitePhase.Cold &&
                    crew!=null && crew.Seat==v.Seat && selected.Contains(crew.Id) && EmptyWorker(crew) &&
                    v.Stock>=v.Config.WorksBuildPrice) return true;
            }
            ClearCampusSite();
            Notice("Placement ended. Check your works, selection and available alloy.");
            return false;
        }

        private bool CampusSiteInput(DuelView v,Vector2 pixel,bool blocked)
        {
            if(!PlacingCampus) return false;
            dragging=false;
            if(!CheckCampusSite(v)) return true;
            campusPixel=pixel;
            campusOverHud=blocked;
            if(TargetRight) CancelBuild();
            else if(ConfirmPinned || !blocked && (TargetLeft || ConfirmPoint)) ConfirmCampusSite(v,pixel);
            return true;
        }

        // Reproject the clicked point. Never snap to an old survey pad, use a
        // previous aim under a HUD panel or probe a hidden scene collider.
        private bool ConfirmCampusSite(DuelView v,Vector2 pixel)
        {
            if(view!=v || ridge==null || !CheckCampusSite(v) ||
                !ConfirmPinned && ui.Hit(ui.HudPixel(pixel),false)) return false;
            if(!TrySiteGround(v,pixel,out int x,out int y))
            { Notice("Aim at the ground to choose a works site."); return false; }
            var d=new Directive(Maneuver.SiteWorks,campusActor.GetValueOrDefault(),x,y,
                v.Layout.WorldScale ? aimHeading??0 : 0,v.Layout.WorldScale ? Travel : OrderFlags.None);
            string reason=CampusReport.Preview(v,d.Unit,x,y,d.Heading);
            if(reason.Length!=0) { Notice(reason); return false; }
            if(!Send(d)) return false;
            ClearCampusSite();
            ResetAim();
            painted=Sheet.None;
            if (planning) { PlannedNotice(); return true; }
            campusRequest=d;
            Acknowledge(d.Unit==0?"Foundry move requested.":$"Plant requested for worker #{d.Unit}.");
            campusNotice=message;
            return true;
        }

        private void ObserveCampusSite(DuelView v,Directive d)
        {
            var k=v.HomeWorks;
            var goal=(d.X,d.Y);
            bool travelling=(k.Pending || k.Phase==SitePhase.Moving) && (k.TargetX,k.TargetY)==goal && k.TargetHeading==d.Heading;
            bool arrived=k.Point(v.Layout,v.BankOf(v.Seat))==goal && k.Heading==d.Heading;
            if(d.Unit==0 && (travelling || arrived))
                Notice(travelling?"Foundry moving. Anchor separately after it stops.":"Foundry at destination. Check anchor clearance.");
            else if(d.Unit!=0 && k.Builder==d.Unit && (travelling || k.Independent && arrived))
                Notice($"Worker #{d.Unit} assigned   ·   {k.Quote} alloy held   ·   Site rechecked on arrival");
            else if(Time.unscaledTime>=until)
                Notice("Site unconfirmed. Check the route, crew and works before retrying.");
            else return;
            campusRequest=null;
            campusNotice=null;
        }

        // Only the owner knows the route's destination. Report the transition,
        // never infer a hidden obstacle or a refund from a stock difference.
        private void ObserveCampusTravel(CampusReport k)
        {
            var last=campusTrip;
            campusTrip=k;
            if(k.Phase!=SitePhase.Cold || campusNotice!=null || PlacingCampus) return;
            if(last.Pending) Notice("Plant order ended. Recheck the worker, site and available alloy.");
            else if(last.Phase==SitePhase.Moving && (last.TargetX,last.TargetY)!=(k.X,k.Y))
                Notice("Foundry stopped short. Check clearance before moving again.");
        }

        // Draw behind the same HUD layers as ordinary building placement.
        // Reuse its ground-space collision envelope, including on slopes.
        private void DrawCampusGhost(DuelView v)
        {
            var scene=ridge;
            if(!campusOpen || !v.Layout.FreePlacement || !CanCommand || planning && !v.Layout.WorldScale || clean || scene==null) return;
            var k=v.HomeWorks;
            void Mark((int X,int Y) point,string label)
            {
                if(!ui.Project(scene.Lens,scene.Ground(point.X,point.Y),out var p) ||
                    !ridgePins.OnField(Center(p,9))) return;
                ui.Fill(Center(p,9),Ink);
                ui.Edge(Center(p,7),White,2);
                RidgeTag(null,0,p,9,label,16+label.Length*8,White,true);
            }
            bool fs=v.Own==Side.FarShore;
            bool choosing=PlacingCampus;
            int heading=v.Layout.WorldScale ? choosing ? aimHeading??0 : k.TargetHeading : 0;
            if(!choosing && k.Online)
            {
                if(fs || k.Independent) Mark(k.Door(v.Layout,v.BankOf(v.Seat)),"Access");
                if(fs && (k.Rack>0 || k.Builder!=0))
                {
                    Mark(k.Door(v.Layout,v.BankOf(v.Seat),true),"Unload");
                    if(k.Rack>0) Mark(k.Ore(v.Layout,v.BankOf(v.Seat)),"Ore");
                }
                return;
            }
            int x,y;
            bool blocked=false,room=true;
            if(choosing)
            {
                campusAddress="Point to ground. The host checks the travel route.";
                campusAdvice=CampusSiteHint;
                campusTint=White;
                if(campusOverHud && !fixedPoint.HasValue || !TrySiteGround(v,campusPixel,out x,out y)) return;
                string reason=CampusReport.Preview(v,campusActor.GetValueOrDefault(),x,y,heading);
                blocked=reason.Length!=0;
                string anchor=fs && !blocked?CampusReport.AnchorPreview(v,x,y,heading):"";
                room=anchor.Length==0;
                campusTint=blocked?Coral:room?Mint:Amber;
                campusAddress=CampusLocation(v.Layout,x,y);
                if(fs && !blocked && room) campusAddress+=$"   ·   {CampusReserve(v,x,y)} ore";
                campusAdvice=blocked?reason:!room?"Move only   ·   "+anchor:
                    fs?"Move here. Anchor separately after arrival.":"Build here. The crew checks again on arrival.";
            }
            else
            {
                if(!k.Pending && k.Phase!=SitePhase.Moving) return;
                x=k.TargetX;
                y=k.TargetY;
                room=!fs || CampusReport.AnchorPreview(v,x,y,heading).Length==0;
            }
            var site=WorksGhost(v,x,y,heading);
            DrawSiteFootprint(site.Footprint(v.Seat,v.Own),choosing?(blocked?Coral:Mint):Amber,blocked);
            if(blocked) return;
            if(fs)
            {
                site.Committed=true;
                DrawSiteFootprint(site.Footprint(v.Seat,v.Own),room?White:Amber);
                if(!room) return;
            }
            if (v.Layout.WorldScale && !trafficHints) return;
            Mark(CampusReport.DoorAt(v.Layout,v.Own,x,y,false,heading),"Access");
            if(!fs) return;
            Mark(CampusReport.DoorAt(v.Layout,v.Own,x,y,true,heading),"Unload");
            Mark(CampusReport.OreAt(v.Layout,x,y,heading),"Ore");
        }

        internal static readonly Rect CampusSiteCard=new(16,123,477,116);

        private void DrawCampusSite(DuelView v)
        {
            bool fs=v.Own==Side.FarShore;
            ui.Card(CampusSiteCard);
            string title=fs?"MOVE FOUNDRY":$"PLACE PLANT   /   Worker #{campusActor}";
            ui.Fit(new Rect(30,129,336,26),title,16,Mint,true);
            ui.Button(new Rect(370,130,110,30),"Cancel   Esc",CancelBuild,size:15);
            string terms=fs?$"Travel {WorksSize(v)}   ·   Anchored {WorksSize(v,true)}":
                $"{WorksSize(v)}   ·   {v.Config.WorksBuildPrice} of {v.Stock} alloy   ·   {JobTime(v.Config.WorksBuild)} on site";
            ui.Fit(new Rect(30,158,450,24),terms,15,White);
            ui.Fit(new Rect(30,182,450,24),campusAddress,15,Quiet);
            ui.Fit(new Rect(30,206,450,24),campusAdvice,16,campusTint,true);
        }
    }
}
