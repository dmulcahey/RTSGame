#nullable enable
using UnityEngine;
using static Crossing.FieldHud;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        private int placementRevision;
        private bool siteOverHud;
        private string? siteNotice;
        private RidgeOrders.Order requestedSiteOrder;

        private bool HasSelectedWorker(DuelView v)
        {
            foreach (var u in v.Units)
                if (u.Seat==v.Seat && u.Health>0 && u.Kind==Hull.Worker && selected.Contains(u.Id))
                    return true;
            return false;
        }

        // Keep a request distinct from an assignment. A hidden disagreement
        // about the site is not a reason to reveal who or what occupies it.
        private void RequestSiteOrder(DuelView v,RidgeOrders.Order order)
        {
            bool resume=order.Action==Maneuver.ResumeSite;
            string action=resume ? "resume #"+order.X :
                "build "+RidgeTitle(RidgeSiting.Kind(order.Action),v.Own);
            Acknowledge($"Worker #{order.WorkerId}   ·   Requested to {action}.");
            if (planning) return;
            requestedSiteOrder=order;
            siteNotice=message;
        }

        private void ObserveSiteOrder(DuelView v)
        {
            if (siteNotice==null) return;
            if (message!=siteNotice || !v.Layout.FreePlacement || Time.unscaledTime>=until)
            { siteNotice=null; return; }
            var request=requestedSiteOrder;
            var u=RidgeSelection.Find(v,request.WorkerId);
            if (u==null || u.Seat!=v.Seat || u.State!=Work.Build) return;
            if (request.Action==Maneuver.ResumeSite)
            {
                if (u.FoundationId!=request.X) return;
                Notice($"Worker #{u.Id} assigned to resume #{u.FoundationId}.");
            }
            else
            {
                if (!u.Placement || u.PlannedKind!=RidgeSiting.Kind(request.Action) ||
                    u.PlannedX!=request.X || u.PlannedY!=request.Y) return;
                Notice($"Worker #{u.Id} assigned   ·   {RidgeTitle(u.PlannedKind,v.Own)}   ·   "+
                    (u.FoundationId>0 ? "Under construction" : "Site checked again on arrival"));
            }
            siteNotice=null;
        }

        // Draw the shared rectangle in ground space, including on a slope.
        // Entry, construction and queued intents use the same four corners.
        private void DrawSiteFootprint(RidgeSite site,Color tint,bool invalid=false)
        {
            var scene=ridge!;
            var lens=scene.Lens;
            Vector3 Corner(int sx,int sy) => lens.WorldToScreenPoint(
                scene.Ground(site.X+sx*site.HalfX,site.Y+sy*site.HalfY));
            void Stroke(Vector3 a,Vector3 b)
            {
                if (a.z<=lens.nearClipPlane || b.z<=lens.nearClipPlane) return;
                var p=new Vector2(a.x,Screen.height-a.y)/Scale;
                var q=new Vector2(b.x,Screen.height-b.y)/Scale;
                Line(p,q,Ink,4);
                Line(p,q,tint,2);
            }
            var nw=Corner(-1,-1);
            var ne=Corner(1,-1);
            var se=Corner(1,1);
            var sw=Corner(-1,1);
            Stroke(nw,ne);
            Stroke(ne,se);
            Stroke(se,sw);
            Stroke(sw,nw);
            if (invalid) { Stroke(nw,se); Stroke(ne,sw); }
        }

        private string DrawSitePreview(DuelView v,Hull kind,Vector2 pixel)
        {
            var scene=ridge!;
            var target=RidgeSelection.SiteAt(scene,v,pixel,kind);
            var order=RidgeOrders.Resolve(v,selected,target,kind);
            if (kind is Hull.Dock or Hull.Ferry) return DrawCoastPreview(v,target,order,kind);
            if (target.What!=RidgeSelection.Subject.Ground) return order.Hint;
            var site=new RidgeSite(0,v.Seat,kind,target.X,target.Y);
            bool obstructed=order.Allowed && SiteInUse(v,site,order.WorkerId);
            Color ink=!order.Allowed ? Coral : obstructed ? Amber : Mint;
            DrawSiteFootprint(site,ink,!order.Allowed);
            int reach=0;
            if (order.Allowed)
            {
                // Mark possible work positions, never an inferred route or a
                // claim on one of these locations. The host picks the face.
                for (int i=0;i<RidgeSite.Faces;i++)
                {
                    var (x,y)=site.Approach(i);
                    if (v.Layout.Blocked(x,y) || !v.Layout.Visible(x,y,site.X,site.Y) ||
                        !ui.Project(scene.Lens,scene.Ground(x,y),out var p)) continue;
                    ui.Fill(Center(p,5),Ink);
                    ui.Fill(Center(p,3),Mint);
                }
                reach=v.FutureStats.Range(kind);
                if (v.Config.Fog) reach=Mathf.Min(reach,RidgeAdvance.Sight(v,kind));
                if (reach>0) DrawSiteReach(v,site,reach);
            }
            var world=scene.Ground(site.X,site.Y);
            if (ui.Project(scene.Lens,world,out var center))
            {
                float depth=scene.Lens.WorldToScreenPoint(world).z;
                float radius=.001f*Mathf.Max(site.HalfX,site.HalfY)*
                    RidgeSelection.FocalPixels(scene.Lens)/(depth*Scale);
                string label=RidgeTitle(kind,v.Own)+(!order.Allowed ? "   ·   Blocked" :
                    obstructed ? "   ·   Clear site" :
                    reach>0 ? $"   ·   {reach*.001f:0.#} m range" : "   ·   Place");
                RidgeTag(null,0,center,Mathf.Clamp(radius+12,22,170),label,
                    22+label.Length*8,ink,false,true);
            }
            if (obstructed) return $"Clear the footprint before arrival. Left-click to send worker #{order.WorkerId}.";
            return order.Allowed ? "Left-click   ·   "+order.Hint : order.Hint;
        }

        // Crews may leave or a wreck may be reclaimed during the approach.
        // Only reported obstacles can warn the player. This is not a veto.
        private static bool SiteInUse(DuelView v,RidgeSite site,int builder)
        {
            foreach (var u in v.Units)
                if (u.Id!=builder && u.Health>0 && RidgeStats.Mobile(u.Kind) && site.Blocks(u.X,u.Y))
                    return true;
            foreach (var wreck in v.Wrecks)
                if (site.Contains(wreck.X,wreck.Y)) return true;
            return false;
        }

        // Maximum reach in the current light. A point on the ring never
        // implies an unobstructed shot or that the site has power.
        private void DrawSiteReach(DuelView v,RidgeSite site,int radius)
        {
            var scene=ridge!;
            int segments=48;
            for (int i=0;i<segments;i++)
            {
                float angle=i*(2*Mathf.PI/segments);
                int x=site.X+Mathf.RoundToInt(Mathf.Cos(angle)*radius);
                int y=site.Y+Mathf.RoundToInt(Mathf.Sin(angle)*radius);
                if (Mathf.Abs(x-RidgeLayout.OriginX)>v.Layout.Margin || y<v.Layout.Top || y>v.Layout.Bottom) continue;
                var p=RidgeField.World(x,y,v.Layout.Station);
                p.y=v.Layout.Grade(x,y)*.001f;
                if (ui.Project(scene.Lens,p,out var point)) ui.Fill(Center(point,3),Mint);
            }
        }

        private void DrawPlannedSites(DuelView v)
        {
            for (int i=0;i<plans.Count;i++)
            {
                var d=plans[i].Orders[0];
                if (d.Action is Maneuver.PlaceDock or Maneuver.Land)
                    DrawShorePlan(v,d.Action==Maneuver.Land,d.X,d.Y);
                else if (RidgeSiting.IsPlacement(d.Action))
                    DrawSiteFootprint(new RidgeSite(0,v.Seat,RidgeSiting.Kind(d.Action),d.X,d.Y),Amber);
                else continue;
                if (ui.Project(ridge!.Lens,ridge.Ground(d.X,d.Y),out var p))
                {
                    ui.Fill(Center(p,20),Ink);
                    ui.Text(Center(p,20),(i+1).ToString(),14,Amber,true,TextAnchor.MiddleCenter);
                }
            }
        }
    }
}
