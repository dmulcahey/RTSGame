#nullable enable
using System.Collections.Generic;
using UnityEngine;

namespace Crossing
{
    internal sealed partial class RidgeCamera
    {
        private RidgeIndustry? industry;
        private readonly HashSet<int> covered=new();
        private readonly List<Contact> foreground=new();
        private DuelView? coverageReport;
        private int presentation;

        internal void BindIndustry(RidgeIndustry value) => industry=value;
        internal bool Covered(DuelView report,int id) => ReferenceEquals(coverageReport,report) && covered.Contains(id);
        internal Rect? Silhouette(DuelView report,Contact actor) =>
            industry!=null && RidgeDesigns.Qualifies(actor.Kind) && industry.TryPickKit(report,actor,out var kit)
                ? kit!.Project(lens,presentation) : null;

        internal float Bearing(DuelView report,Contact actor)
        {
            if(!RidgeStats.Mobile(actor.Kind) && actor.Kind!=Hull.Dock) return actor.Heading*.1f;
            if(motion.Visible(report,actor)) return motion[actor.Id].Heading;
            return actor.FaceX!=0 || actor.FaceY!=0 ? Mathf.Atan2(actor.FaceX,-actor.FaceY)*Mathf.Rad2Deg : actor.Heading*.1f;
        }

        internal bool FittingHit(RidgeIndustry.PickKit fitting,Ray ray,out float depth,RidgeSelection.History? save=null) =>
            fitting.Hit(lens,presentation,ray,out depth,save:save);

        internal bool StructureHit(DuelView report,Contact unit,Vector3 ground,Ray ray,out float depth,
            RidgeSelection.History? save=null)
        {
            depth=float.PositiveInfinity;
            var size=report.Layout.Scale.For(report.FactionOf(unit.Seat),unit.Kind);
            // A barrel can extend past the foundation. The broad phase covers
            // the complete turning diagonal and a full stroke above either end.
            float width=Mathf.Max(size.WidthM,size.DepthM);
            var broad=new Bounds(ground+Vector3.up*(size.HeightM*.5f),
                new Vector3(width*3,size.HeightM+width,width*3));
            if(save==null && !broad.Contains(ray.origin) && !broad.IntersectRay(ray)) return false;
            if(industry!=null && industry.TryPickKit(report,unit,out var kit))
                return kit!.Hit(lens,presentation,ray,out depth,save:save);

            // A report can arrive before LateUpdate installs its renderers.
            // Only the pad is known at this point. Never seal an unseen arch.
            var turn=Quaternion.Euler(0,-unit.Heading*.1f,0);
            var local=new Ray(turn*(ray.origin-ground),turn*ray.direction);
            var plate=new Bounds(Vector3.up*(RidgeIndustry.PadHeight-.5f*RidgeIndustry.PlateDepth),
                new Vector3(size.WidthM,RidgeIndustry.PlateDepth,size.DepthM));
            if(save==null) return plate.IntersectRay(local,out depth);
            save.Box(ground,turn,plate);
            return false;
        }

        // The direct lens has one foliage window. A player's selection or
        // explicit follow takes precedence over the ordinary lead marker.
        private Vector4 PlantWindow(DuelView report,HashSet<int>? selection,bool watch)
        {
            if(!ReferenceEquals(motion.Frame.Report,report) || !watch && (report.PublicAudience || selection==null))
                return default;
            if(!watch && selection!.Count>0)
            {
                if(selection.Count==1)
                    foreach(int member in selection) return PlantFootprint(report,member,watch);
                if(FocusId==0 || !selection.Contains(FocusId)) return default;
            }
            if(FocusId!=0)
            {
                if(!focusedActor.HasValue || !System.Nullable.Equals(focusedActor,motion.Actor(FocusId))) return default;
                return PlantFootprint(report,FocusId,watch);
            }

            // With no explicit interest, use the same on-foot lead and
            // current pose as the seat's named marker. Only all-seats Watch
            // can choose between leads. Never scan a private simulation.
            if(!report.PublicAudience)
                return PlantFootprint(report,motion.Lead(report.Seat),watch,lead:true);
            Vector4 best=default;
            float nearest=float.PositiveInfinity;
            for(int seat=0;seat<report.SeatCount;seat++)
            {
                var area=PlantFootprint(report,motion.Lead(seat),watch,lead:true);
                if(area.w<=0) continue;
                float distance=area.x*area.x+area.y*area.y;
                if(distance>=nearest) continue;
                best=area;
                nearest=distance;
            }
            return best;
        }

        private Vector4 PlantFootprint(DuelView report,int id,bool watch,bool lead=false)
        {
            if(id==0) return default;
            var unit=RidgeSelection.Find(report,id);
            if(unit==null || !RidgeStats.Mobile(unit.Kind) || !motion.Visible(report,unit) ||
                lead && (unit.Kind!=Hull.Lead || !report.Reports(unit)) ||
                !watch && !RidgeSelection.CanSelect(report,unit)) return default;
            ref readonly var pose=ref motion[id];
            var centre=pose.Position+Vector3.up*pose.Height;
            var pixel=lens.WorldToScreenPoint(centre);
            if(pixel.z<=lens.nearClipPlane || pixel.z>=lens.farClipPlane || !lens.pixelRect.Contains(pixel))
                return default;
            // The physical silhouette already shrinks with depth. Fading its
            // radius again left only the centre clear at command distance.
            // No minimum screen size that would widen holes at overview.
            float size=Mathf.Max(pose.Radius,pose.Height)/pixel.z;
            var point=lens.transform.InverseTransformPoint(centre);
            return new Vector4(point.x/point.z,point.y/point.z,point.z,1.25f*size);
        }

        // The list is rebuilt after presentation, on the seat's real camera.
        // No remembered site, fog texture or simulated opponent is consulted.
        internal void Cutaway(DuelView? report,HashSet<int>? selection,bool watch=false)
        {
            covered.Clear();
            foreground.Clear();
            coverageReport=null;
            rig.Apertures=0;
            rig.PlantAperture=default;
            if(report==null || !ReferenceEquals(report,view) || report.Seat!=Seat) return;
            rig.PlantAperture=PlantWindow(report,selection,watch);
            if(selection==null || watch || report.PublicAudience) return;
            coverageReport=report;
            foreach(var c in report.Contacts)
                if(c.Health>0 && RidgeDesigns.Qualifies(c.Kind) && motion.Visible(c.Id)) foreground.Add(c);
            if(foreground.Count==0) return;

            var eye=lens.transform.position;
            float focal=RidgeSelection.FocalPixels(lens);
            foreach(var c in report.Contacts)
            {
                if(c.Health<=0 || !RidgeStats.Mobile(c.Kind) || !motion.Visible(c.Id)) continue;
                ref readonly var actor=ref motion[c.Id];
                var centre=actor.Position+Vector3.up*actor.Height;
                var pixel=lens.WorldToScreenPoint(centre);
                if(pixel.z<=lens.nearClipPlane || pixel.z>=lens.farClipPlane || !lens.pixelRect.Contains(pixel)) continue;
                var ray=lens.ScreenPointToRay(pixel);
                float limit=Vector3.Distance(ray.origin,centre);
                foreach(var obstacle in foreground)
                {
                    var origin=motion[obstacle.Id].Position;
                    if(!StructureHit(report,obstacle,origin,ray,out float depth) || depth>=limit) continue;
                    covered.Add(c.Id);
                    if(!RidgeSelection.CanSelect(report,c) || !selection.Contains(c.Id)) break;
                    // Project into the view plane at unit distance. Keep the
                    // selected machine's near side intact, including its gear.
                    var point=lens.transform.InverseTransformDirection(centre-eye);
                    float radius=Mathf.Max(actor.Height,actor.Radius);
                    float near=Mathf.Max(lens.nearClipPlane,pixel.z-radius);
                    float r=Mathf.Clamp(1.35f*radius/near,10f/focal,.18f);
                    rig.OpenAperture(point.x/pixel.z,point.y/pixel.z,near,r);
                    break;
                }
            }
        }

        // Picking through a live cutaway must agree with the shader. The
        // central clear region uses the same radius and front-depth test.
        internal bool Cuts(DuelView report) => rig.Apertures>0 && coverageReport!=null && !report.PublicAudience &&
            RidgeSelection.SamePerspective(coverageReport,report) && coverageReport.Tick<=report.Tick &&
            coverageReport.Layout.Survey==report.Layout.Survey;

        internal bool CutThrough(DuelView report,Ray ray,float distance)
        {
            if(!Cuts(report)) return false;
            var hit=lens.transform.InverseTransformPoint(ValleyScene.RayPoint(ray, distance));
            return rig.ThroughAperture(hit);
        }
    }
}
