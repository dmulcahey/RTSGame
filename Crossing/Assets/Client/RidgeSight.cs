#nullable enable
using System.Collections.Generic;
using UnityEngine;

namespace Crossing
{
    internal sealed partial class RidgeCamera
    {
        private RidgeIndustry? industry;
        private RidgeCompany? company;
        internal void BindCompany(RidgeCompany value) => company=value;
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

        // The primary foliage window follows a player's selection or
        // explicit follow before the ordinary lead marker.
        private Vector4 PlantWindow(DuelView report,HashSet<int>? selection,bool watch)
        {
            if(!ReferenceEquals(motion.Frame.Report,report) || !watch && (report.IsAllSeatsObserver || selection==null))
                return default;
            if(TrackingBody)
            {
                if(!Reported(report,focusedActor) || !System.Nullable.Equals(focusedActor,motion.Actor(FocusId)))
                    return default;
                // The follow key grants a local window, never command rights.
                return PlantFootprint(report,FocusId,watch,following:true);
            }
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
            if(!report.IsAllSeatsObserver)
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

        // Core diameters as fractions of the frame height, before feathering.
        private const float InspectionDiameter=.44f,PassingDiameter=.12f,MinimumCrewDiameter=.003f;

        private Vector4 PlantFootprint(DuelView report,int id,bool watch,bool lead=false,bool following=false)
        {
            if(id==0) return default;
            var unit=RidgeSelection.Find(report,id);
            if(unit==null || !RidgeStats.Mobile(unit.Kind) || !motion.Visible(report,unit) ||
                lead && (unit.Kind!=Hull.Lead || !report.Reports(unit)) ||
                !watch && !following && !RidgeSelection.CanSelect(report,unit)) return default;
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
            float radius=1.25f*size;
            // A large machine can fill the frame at inspection. Bound the
            // fade to its centre and retain the peripheral canopy.
            if(following) radius=Mathf.Min(radius,InspectionDiameter/Mathf.Abs(lens.projectionMatrix.m11));
            return new Vector4(point.x/point.z,point.y/point.z,point.z,radius);
        }

        // Ground crews can move behind the same tree while the lead is
        // elsewhere. Rank actual primary-colour bodies by angular distance
        // from the current aim. Only the direct lens sees the small additional
        // windows. They never participate in picking or clear a whole tree.
        private readonly Vector4[] crew=new Vector4[ViewRig.CrewLimit];
        private readonly float[] angles=new float[ViewRig.CrewLimit];

        // Free zoom can inspect a walker without selecting or tracking it.
        // Ease back to a passer-by window as the aim leaves its projected
        // footprint. No nearest-actor switch, saved target or camera motion.
        internal static float CrewRadius(float size,float vertical,float aimSquared,bool inspect)
        {
            float radius=1.20f*size;
            float limit=PassingDiameter;
            if(inspect && radius*vertical>limit)
                limit=Mathf.SmoothStep(InspectionDiameter,PassingDiameter,aimSquared/(size*size));
            return Mathf.Min(radius,limit/vertical)*
                Mathf.SmoothStep(0,1,Mathf.InverseLerp(MinimumCrewDiameter,.008f,size*vertical));
        }

        private void CrewWindows(DuelView report,HashSet<int>? selection,bool watch)
        {
            if(company==null || !ReferenceEquals(motion.Frame.Report,report) ||
                !watch && (report.IsAllSeatsObserver || selection==null) ||
                company.Close+company.Medium+company.Far==0 || lens.orthographic) return;

            var camera=lens.worldToCameraMatrix;
            var projection=lens.projectionMatrix;
            float near=lens.nearClipPlane,far=lens.farClipPlane;
            float vertical=Mathf.Abs(projection.m11);
            int count=0;
            bool single=!watch && selection!.Count==1;
            bool inspect=FocusId==0 && (watch || selection!.Count==0);
            foreach(var unit in motion.Groups.Company)
            {
                // A shared order needs both a current visible contact and a
                // live grant. A seat's Watch never borrows a selection.
                bool chosen=!watch && !single && selection!.Contains(unit.Id) &&
                    RidgeSelection.CanSelect(report,unit);
                if((!chosen && !report.Reports(unit)) || rig.PlantAperture.w>0 &&
                    (single ? selection!.Contains(unit.Id) : FocusId==unit.Id)) continue;
                ref readonly var pose=ref motion[unit.Id];
                var point=camera.MultiplyPoint3x4(pose.Position+Vector3.up*pose.Height);
                float z=-point.z;
                if(z<=near || z>=far || Mathf.Abs(point.x*projection.m00-z*projection.m02)>=z ||
                    Mathf.Abs(point.y*projection.m11-z*projection.m12)>=z) continue;
                float size=Mathf.Max(pose.Height,pose.Radius)/z;
                // No holes in a distant canopy for subpixel markers. Fade
                // from 0.3 to 0.8 percent of screen height in diameter and
                // limit incidental close passes to a small part of the lens.
                if(size*vertical<=MinimumCrewDiameter) continue;
                float x=point.x/z,y=point.y/z;
                float aimSquared=x*x+y*y;
                float score=aimSquared;
                // Selected crew sort before passers-by. Preserve angular
                // order within each group and the same window budget.
                if(chosen) score=-1/(1+score);
                if(count==crew.Length && score>=angles[count-1] ||
                    !motion.Presented(report,unit,company)) continue;
                float radius=CrewRadius(size,vertical,aimSquared,inspect);
                int slot=Mathf.Min(count,crew.Length-1);
                while(slot>0 && angles[slot-1]>score)
                {
                    angles[slot]=angles[slot-1];
                    crew[slot]=crew[slot-1];
                    slot--;
                }
                angles[slot]=score;
                crew[slot]=new Vector4(x,y,z,radius);
                if(count<crew.Length) count++;
            }
            if(count>0) rig.PublishCrew(crew,count);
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
            rig.CrewCount=0;
            if(report==null || !ReferenceEquals(report,view) || report.Seat!=Seat) return;
            rig.PlantAperture=PlantWindow(report,selection,watch);
            if(!TrackingBody) CrewWindows(report,selection,watch);
            if(selection==null || watch || report.IsAllSeatsObserver) return;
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
        internal bool Cuts(DuelView report) => rig.Apertures>0 && coverageReport!=null && !report.IsAllSeatsObserver &&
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
