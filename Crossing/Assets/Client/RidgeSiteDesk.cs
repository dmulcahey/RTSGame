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
        private int completingSite;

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
            completingSite=0;
            requestedSiteOrder=order;
            siteNotice=message;
        }

        // A resume receipt alone cannot establish whether a planned order succeeded.
        // Only the matching worker and the owner's actual site report can do so.
        private void ObserveResumedSite(DuelView v,Directive order)
        {
            var worker=RidgeSelection.Find(v,order.Unit);
            if (worker!=null && worker.Seat==v.Seat && worker.State==Work.Build && worker.FoundationId==order.X)
                Notice($"Worker #{worker.Id} assigned to resume #{order.X}.");
            completingSite=order.X;
            siteNotice=message;
        }

        private void ObserveSiteOrder(DuelView v)
        {
            if (siteNotice==null) return;
            if (!ReferenceEquals(message,siteNotice) || !v.Layout.FreePlacement || Time.unscaledTime>=until)
            { siteNotice=null; return; }
            if (completingSite!=0)
            {
                var site=RidgeSelection.Find(v,completingSite);
                if (site!=null && site.Seat==v.Seat && site.Health>0 && site.BuildTicks==0)
                {
                    Notice($"{RidgeTitle(site.Kind,v.Own)} #{site.Id} complete.");
                    siteNotice=null;
                }
                return;
            }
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
                    u.PlannedX!=request.X || u.PlannedY!=request.Y || u.PlannedHeading!=request.Heading) return;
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
            Vector3 Corner(float sx,float sy)
            {
                var p=site.ToWorld(Mathf.RoundToInt(sx*site.LocalHalfX),Mathf.RoundToInt(sy*site.LocalHalfY));
                return lens.WorldToScreenPoint(scene.Ground(p.X,p.Y));
            }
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
            if (site.WorldScale)
            {
                var tip=Corner(0,-1);
                Stroke(Corner(-.22f,-.66f),tip);
                Stroke(tip,Corner(.22f,-.66f));
            }
        }

        // Submit the model before the camera draws. Only the same clearances
        // that allow the real order qualify for a preview on the terrain.
        private void PreviewOperationSite(DuelView v,Hull kind,Vector2 pixel)
        {
            var order=ResolveRidge(v,pixel);
            if (!order.Allowed || !RidgeSiting.IsPlacement(order.Action)) return;
            var site=RidgeSiting.Site(v.Layout,0,v.Seat,kind,order.X,order.Y,order.Heading,bank:v.BankOf(v.Seat));
            ridge!.SpecialistPreview(v,site,RidgeSiting.InUse(v,site,order.WorkerId) ? Amber : Mint);
        }

        private string DrawSitePreview(DuelView v,Hull kind,Vector2 pixel,out Color ink)
        {
            var scene=ridge!;
            var target=PlacementTarget(v,pixel,kind);
            int heading=PlacementHeading(v,kind,target);
            var order=RidgeOrders.Resolve(v,selected,target,kind,heading);
            ink=order.Allowed ? Mint : Coral;
            if (target.What==RidgeSelection.Subject.None) return order.Hint;
            bool landing=kind==Hull.Ferry;
            var site=landing ? default : RidgeSiting.Site(v.Layout,0,v.Seat,kind,target.X,target.Y,heading,bank:v.BankOf(v.Seat));
            bool obstructed=!landing && order.Allowed && RidgeSiting.InUse(v,site,order.WorkerId);
            if (obstructed) ink=Amber;
            if (landing || kind==Hull.Dock)
            {
                bool held=!landing && v.Layout.WorldScale && v.Layout.Coast is RidgeCoast coast &&
                    coast.TryDock(target.X,target.Y,out var shore,heading:heading) &&
                    !RidgeFleet.CanLaunch(v.Layout,shore,v.Seat);
                if (held && order.Allowed) ink=Amber;
                if (!DrawShorePlan(v,landing,target.X,target.Y,ink,heading))
                {
                    ink=Coral;
                    return v.Layout.WorldScale && !landing ? "Adjust the bearing or choose a supported shoreline." :
                        "Choose a shoreline with clear space on both sides.";
                }
                if (held && order.Allowed) return "Launch path obstructed. Click to build here anyway.";
            }
            else DrawLandSite(v,site,order.Allowed,obstructed,ink);
            if (obstructed)
            {
                var (cause,hint)=RidgeOrderResult.Describe(RidgeReason.Occupied);
                return $"{cause}. {hint}";
            }
            return order.Allowed ? (keyboardAim ? "Enter" : "Left-click")+"   ·   "+order.Hint : order.Hint;
        }

        private void DrawLandSite(DuelView v,RidgeSite site,bool allowed,bool obstructed,Color ink)
        {
            var scene=ridge!;
            var kind=site.Kind;
            DrawSiteFootprint(site,ink,!allowed);
            int reach=0;
            if (allowed && site.WorldScale) reach=DrawPlacementHints(v,site);
            else if (allowed)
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
                string label=RidgeTitle(kind,v.Own)+(!allowed ? "   ·   Blocked" :
                    obstructed ? "   ·   Clear site" :
                    reach>0 ? $"   ·   {reach*.001f:0.#} m range" : "   ·   Place");
                RidgeTag(null,0,center,Mathf.Clamp(radius+12,22,170),label,
                    22+label.Length*8,ink,false,true);
            }
        }

        private int DrawPlacementHints(DuelView v,RidgeSite site)
        {
            var scene=ridge!;
            if (trafficHints)
                for (int i=0;i<RidgeSite.Faces;i++)
                {
                    // A sample of static access for a worker, never a promise
                    // that a route is clear or a larger machine can deploy.
                    var p=RidgeStanding.Producer(site.Kind) ? RidgeConvoy.Door(site,Hull.Worker,i) : site.Approach(i);
                    if (!v.Layout.Contains(p.X,p.Y) || !ui.Project(scene.Lens,scene.Ground(p.X,p.Y),out var pixel)) continue;
                    ui.Fill(Center(pixel,6),Ink);
                    ui.Fill(Center(pixel,4),v.Layout.Blocked(p.X,p.Y) ? Amber : Mint);
                }
            int reach=gunHints ? v.FutureStats.Range(site.Kind) : 0;
            if (reach>0) DrawSiteReach(v,site,reach,Mint);
            if (sightHints) DrawSiteReach(v,site,RidgeAdvance.Sight(v,site.Kind),Amber,fromSensor:true);
            return reach;
        }

        // Base range only. A gun measures from its body, a sight sensor
        // from its origin. Neither sample tests sight lines, height or power.
        private void DrawSiteReach(DuelView v,RidgeSite site,int radius,Color? ink=null,bool fromSensor=false)
        {
            if (radius<=0) return;
            var scene=ridge!;
            bool body=site.WorldScale && !fromSensor;
            void Mark(int x,int y)
            {
                if (body) (x,y)=site.ToWorld(x,y);
                else { x+=site.X; y+=site.Y; }
                if (!v.Layout.Contains(x,y)) return;
                var p=RidgeField.World(x,y,v.Layout.Station);
                p.y=v.Layout.Grade(x,y)*.001f;
                if (ui.Project(scene.Lens,p,out var point)) ui.Fill(Center(point,3),ink??Mint);
            }
            const int segments=48;
            int hx=body ? site.LocalHalfX : 0,hy=body ? site.LocalHalfY : 0;
            for (int i=0;i<segments;i++)
            {
                float angle=i*(2*Mathf.PI/segments);
                int x=i<segments/4 || i>=3*segments/4 ? hx : -hx;
                int y=i<segments/2 ? hy : -hy;
                Mark(x+Mathf.RoundToInt(Mathf.Cos(angle)*radius),y+Mathf.RoundToInt(Mathf.Sin(angle)*radius));
            }
            if (!body) return;
            int pitch=Mathf.Max(Mathf.Max(hx,hy)/12+1,Mathf.RoundToInt(radius*(2*Mathf.PI/segments)));
            for (int x=-hx;x<hx;x+=pitch) { Mark(x,hy+radius); Mark(-x,-hy-radius); }
            for (int y=-hy;y<hy;y+=pitch) { Mark(hx+radius,y); Mark(-hx-radius,-y); }
        }

        private void DrawPlannedSites(DuelView v)
        {
            for (int i=0;i<plans.Count;i++)
            {
                var d=plans[i].Orders[0];
                int x=d.X,y=d.Y;
                if (d.Action is Maneuver.PlaceDock or Maneuver.Land)
                    DrawShorePlan(v,d.Action==Maneuver.Land,d.X,d.Y,heading:d.Heading);
                else if (RidgeSiting.IsPlacement(d.Action))
                    DrawSiteFootprint(RidgeSiting.Site(v.Layout,0,v.Seat,RidgeSiting.Kind(d.Action),d.X,d.Y,d.Heading,bank:v.BankOf(v.Seat)),Amber);
                else if (v.Layout.WorldScale && d.Action==Maneuver.SiteWorks)
                    DrawSiteFootprint(WorksGhost(v,x,y,d.Heading).Footprint(v.Seat,v.Own),Amber);
                else if (v.Layout.WorldScale && (d.Flags&OrderFlags.Exact)!=0 &&
                    d.Action is Maneuver.Train or Maneuver.Operate && RidgeSelection.Find(v,d.Unit) is Contact owner &&
                    owner.Seat==v.Seat && OperationSiteKind(owner,d) is Hull payload)
                {
                    (x,y)=(d.X2,d.Y2);
                    DrawSiteFootprint(new RidgeSite(true,0,v.Seat,payload,x,y,d.Heading,v.Layout.Scale,bank:v.BankOf(v.Seat)),Amber);
                }
                else continue;
                if (ui.Project(ridge!.Lens,ridge.Ground(x,y),out var p))
                {
                    ui.Fill(Center(p,20),Ink);
                    ui.Text(Center(p,20),(i+1).ToString(),14,Amber,true,TextAnchor.MiddleCenter);
                }
            }
        }
    }
}
