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

        // A single inspected machine, never every unit in a formation. Watch
        // may follow a currently disclosed sighting but has no player selection.
        private Vector4 PlantWindow(DuelView report,HashSet<int>? selection,bool watch)
        {
            int id=0;
            if(watch)
            {
                if(FocusId==0 || !focusedActor.HasValue || !System.Nullable.Equals(focusedActor,motion.Actor(FocusId))) return default;
                id=FocusId;
            }
            else
            {
                if(report.PublicAudience || selection==null || selection.Count==0) return default;
                if(selection.Count==1) { foreach(int member in selection) id=member; }
                else if(FocusId!=0 && selection.Contains(FocusId)) id=FocusId;
                else return default;
            }
            var unit=RidgeSelection.Find(report,id);
            if(unit==null || !RidgeStats.Mobile(unit.Kind) || !motion.Visible(report,unit) ||
                !watch && !RidgeSelection.CanSelect(report,unit)) return default;
            ref readonly var pose=ref motion[id];
            var centre=pose.Position+Vector3.up*pose.Height;
            var pixel=lens.WorldToScreenPoint(centre);
            if(pixel.z<=lens.nearClipPlane || pixel.z>=lens.farClipPlane || !lens.pixelRect.Contains(pixel))
                return default;
            // Grow from an ordinary command marker to an inspection-sized
            // subject. Use projected diameter relative to the lens height so
            // zoom, FOV and resolution changes don't switch whole trees.
            float size=Mathf.Max(pose.Radius,pose.Height)/pixel.z;
            float diameter=size*Mathf.Abs(lens.projectionMatrix.m11);
            float strength=Mathf.SmoothStep(0,1,Mathf.InverseLerp(.04f,.12f,diameter));
            if(strength<=0) return default;
            var point=lens.transform.InverseTransformPoint(centre);
            return new Vector4(point.x/point.z,point.y/point.z,point.z,1.25f*size*strength);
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
            if(report==null || !report.Layout.WorldScale || !ReferenceEquals(report,view) || report.Seat!=Seat) return;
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
