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

        // The list is rebuilt after presentation, on the seat's real camera.
        // No remembered site, fog texture or simulated opponent is consulted.
        internal void Cutaway(DuelView? report,HashSet<int>? selection)
        {
            covered.Clear();
            foreground.Clear();
            coverageReport=null;
            rig.Apertures=0;
            if(selection==null || report==null || !report.Layout.WorldScale ||
                !ReferenceEquals(report,view) || report.Seat!=Seat || report.PublicAudience) return;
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
