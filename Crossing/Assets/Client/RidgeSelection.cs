#nullable enable
using System.Collections.Generic;
using UnityEngine;

namespace Crossing
{
    // Bottom-left render pixels throughout. IDs are stable across reorders,
    // reinforcement and loss of contact. No snapshot index survives a pick.
    internal static class RidgeSelection
    {
        internal enum Subject { None, Ground, Unit, Node, Pad, Water, Shore, Grove, Lost }
        internal readonly struct Target
        {
            internal readonly Subject What;
            internal readonly int Id, X, Y;
            internal Target(Subject what,int id,int x=0,int y=0)
            { What=what; Id=id; X=x; Y=y; }
        }

        // Equal seat numbers can denote different viewers after a replay
        // cut. Compare the complete public directory and this viewer's grants.
        internal readonly struct Perspective
        {
            private readonly int seat, active, friendly, hostile, sight, control;
            private readonly bool audience, paired;
            private readonly ReportRows<RidgeIdentity>? directory;

            internal Perspective(DuelView a,bool retain)
            {
                seat=a.Seat; audience=a.PublicAudience; paired=a.Paired;
                active=a.ActiveMask; friendly=a.FriendlyMask; hostile=a.HostileMask;
                sight=a.SightMask; control=a.ControlMask;
                // The published public directory is immutable. A writer can
                // switch viewers or revise an identity on the same report.
                directory=a.Participants;
                if(retain && !a.IsPublished)
                {
                    var copy=new RidgeIdentity[a.SeatCount];
                    for(int i=0;i<copy.Length;i++) copy[i]=a.Participants[i];
                    directory=copy;
                }
            }

            internal bool Matches(DuelView b)
            {
                if(directory==null || seat!=b.Seat || audience!=b.PublicAudience || paired!=b.Paired ||
                    directory.Length!=b.SeatCount || active!=b.ActiveMask || friendly!=b.FriendlyMask ||
                    hostile!=b.HostileMask || sight!=b.SightMask || control!=b.ControlMask)
                    return false;
                if(ReferenceEquals(directory,b.Participants)) return true;
                for(int i=0;i<directory.Length;i++)
                {
                    var x=directory[i];
                    var y=b.Participants[i];
                    if(x.Team!=y.Team || x.Bank!=y.Bank || x.Faction!=y.Faction || x.Controller!=y.Controller)
                        return false;
                }
                return true;
            }
        }

        internal static bool SamePerspective(DuelView a,DuelView b) =>
            ReferenceEquals(a,b) || new Perspective(a,retain:false).Matches(b);

        // A report may arrive before presentation. Reuse the displayed pose
        // only within this viewer's forward history on the same survey.
        internal static bool SameSession(DuelView prior,DuelView current) => ReferenceEquals(prior,current) ||
            prior.Tick<=current.Tick && prior.Map==current.Map && prior.Layout.SameSurvey(current.Layout) &&
            SamePerspective(prior,current);

        // Separate same-tick publications have no ordering by tick. A report
        // with only an updated event window still shares the original rows.
        internal static bool CanReadPose(DuelView sampled,DuelView view,Contact actor) =>
            ReferenceEquals(sampled,view) || SameSession(sampled,view) &&
            (view.Tick>sampled.Tick || ReferenceEquals(sampled.ReportedContact(actor.Id),actor));

        internal static Contact? Find(DuelView view,int id) =>
            view.ReportedContact(id) is { Health: >0 } contact ? contact : null;

        // Coalesced reports can contain a hit from a retired sighting even on
        // the tick of reacquisition. Only a lethal hit may use a vanished body.
        internal static Contact? ImpactTarget(DuelView view,DuelView? prior,in BattleEvent hit)
        {
            var victim=Find(view,hit.Target);
            if (victim==null && hit.Lethal && prior!=null && SamePerspective(prior,view) &&
                prior.Tick<=hit.Tick && hit.Tick<=view.Tick)
                victim=Find(prior,hit.Target);
            return victim!=null && victim.InSighting(hit) ? victim : null;
        }

        internal static bool CanSelect(DuelView view,Contact? unit) =>
            unit!=null && RidgeActions.CanDirect(view,unit);

        internal static void Prune(DuelView view,HashSet<int> selected) =>
            selected.RemoveWhere(id=>!CanSelect(view,Find(view,id)));

        // A control grant permits selecting reported allies, never looking
        // through their carriers. Only the owner's private roster can keep
        // a missing crew ID in a group until it lands.
        private static Dictionary<int,Resident> OwnedRiders(DuelView view)
        {
            var result=new Dictionary<int,Resident>();
            foreach(var rider in view.Residents)
                if(rider.Health>0 && Find(view,rider.Host) is { } host && host.Seat==view.Seat && CanSelect(view,host))
                    result[rider.Id]=rider;
            return result;
        }

        internal static (int Aboard,int Passengers) Recall(DuelView view,HashSet<int> ids,
            HashSet<int> selected,HashSet<int> hosts,bool shift,bool selectHosts)
        {
            Dictionary<int,Resident>? riders=null;
            int aboard=0,passengers=0;
            ids.RemoveWhere(id=>
            {
                if(Find(view,id) is { } unit) return !CanSelect(view,unit);
                if(view.Residents.Length==0) return true;
                riders??=OwnedRiders(view);
                if(!riders.TryGetValue(id,out var rider)) return true;
                hosts.Add(rider.Host);
                aboard++;
                if(Find(view,rider.Host)!.Kind==Hull.Ferry) passengers++;
                return false;
            });
            if(ids.Count==0) return default;
            if(!shift) selected.Clear();
            if(selectHosts || aboard==ids.Count && !view.Layout.WorldScale) selected.UnionWith(hosts);
            else foreach(int id in ids)
                if(riders==null || !riders.ContainsKey(id)) selected.Add(id);
            return (aboard,passengers);
        }

        // Selection and hotkeys retain IDs across reports. Retire them on
        // a cut or replacement before the old ID can name a different unit.
        internal static bool Reconcile(DuelView prior,DuelView current,HashSet<int> selected,
            Dictionary<int,HashSet<int>> groups)
        {
            if(!SameSession(prior,current))
            {
                selected.Clear();
                groups.Clear();
                return false;
            }
            bool Retired(int id)
            {
                var actor=Find(current,id);
                return !CanSelect(current,actor) || !actor!.SameSighting(Find(prior,id));
            }
            if(selected.Count>0) selected.RemoveWhere(Retired);
            if(groups.Count==0) return true;

            // Owners retain saved crews while sheltered or on deck. Build
            // each resident lookup only on an actual missing group member.
            Dictionary<int,Resident>? before=null,after=null;
            static Hull? Identity(DuelView view,int id,Contact? actor,ref Dictionary<int,Resident>? riders)
            {
                if(actor!=null) return actor.Seat==view.Seat ? actor.Kind : null;
                if(view.Residents.Length==0) return null;
                riders??=OwnedRiders(view);
                return riders.TryGetValue(id,out var rider) ? rider.Kind : null;
            }
            bool LostMember(int id)
            {
                var a=Find(prior,id);
                var b=Find(current,id);
                if(a!=null && b!=null) return !a.SameSighting(b) || !CanSelect(current,b);
                var kind=Identity(prior,id,a,ref before);
                return !kind.HasValue || kind!=Identity(current,id,b,ref after);
            }
            foreach(var members in groups.Values) members.RemoveWhere(LostMember);
            return true;
        }

        internal static Vector3 Pixel(RidgeField field,DuelView view,int index)
        {
            var u=view.Contacts[index];
            return field.TryPose(view,u,out var position)
                ? field.Lens.WorldToScreenPoint(position+Vector3.up*RidgeField.Height(view,u)) : Vector3.back;
        }

        internal static float Radius(DuelView view,int index,float pixelsPerMetre) =>
            RidgeField.Radius(view,view.Contacts[index])*pixelsPerMetre;

        internal static float FocalPixels(Camera lens) =>
            lens.pixelHeight*.5f*Mathf.Abs(lens.projectionMatrix.m11);

        // Match RidgeAperture's view-space comparison. Unity's camera
        // transform uses positive forward depth, the shader uses -eye.z.
        internal static bool InAperture(Vector3 hit,Vector4 area)
        {
            float x=hit.x-area.x*hit.z,y=hit.y-area.y*hit.z;
            return hit.z>0 && hit.z<area.z && x*x+y*y<area.w*hit.z*hit.z;
        }

        // Covered actors can coincide in a shallow view. Search locally in
        // rings, without producing overlapping buttons or covering the HUD.
        internal static Rect? CoverMarker(Vector2 point,FieldHud hud,DuelDesk.MarkerLayout field,
            List<(Rect Box,int Id)> labels,out Rect stem)
        {
            stem=default;
            if(!field.OnField(new Rect(point.x-.5f,point.y-.5f,1,1))) return null;
            for(int r=0;r<=3;r++)
            for(int y=-r;y<=r;y++)
            for(int x=-r;x<=r;x++)
            {
                if(Mathf.Max(Mathf.Abs(x),Mathf.Abs(y))!=r) continue;
                var box=new Rect(point.x+18*x-7.5f,point.y+18*y-7.5f,15,15);
                // Reject the candidate, not the actor. A visible contact by a
                // card edge often needs a second local box and a clear stem.
                var bounds=field.Bounds(hud,box);
                if(!field.OnField(bounds)) continue;
                bool overlap=false;
                foreach(var other in labels)
                    if(other.Box.Overlaps(bounds)) { overlap=true; break; }
                if(overlap) continue;
                var at=box.center;
                if(at!=point)
                {
                    var line=Rect.MinMaxRect(Mathf.Min(point.x,at.x)-1,Mathf.Min(point.y,at.y)-1,
                        Mathf.Max(point.x,at.x)+1,Mathf.Max(point.y,at.y)+1);
                    if(!field.OnField(field.Bounds(hud,line))) continue;
                    stem=line;
                }
                return box;
            }
            return null;
        }

        internal static float ClickTolerance(Camera lens) =>
            Mathf.Max(4,6*Mathf.Min(lens.pixelWidth/1440f,lens.pixelHeight/810f));

        internal static bool Click(Camera lens,Vector2 from,Vector2 to)
        {
            float tolerance=ClickTolerance(lens);
            return (from-to).sqrMagnitude<tolerance*tolerance;
        }

        private static float AssistPixels(Camera lens) =>
            Mathf.Max(5,9*Mathf.Min(lens.pixelWidth/1440f,lens.pixelHeight/810f));

        // Shared by picking, label placement and dispatch. Neutral map
        // footprints never reveal which opposing bay is in use.
        internal static bool KnownNode(DuelView v,int id)
        {
            if ((uint)id>=v.Layout.SiteTotal || (uint)id>=v.Remaining.Length || v.Remaining[id]<0 || !v.Layout.Active(v.Config,id))
                return false;
            // A zero reading cannot distinguish a spent seam from a spare
            // starting bay. Exclude spare bays only for a disclosed home.
            var site=v.Layout.Site(id);
            if (site.Type!=0) return true;
            return KnownHome(v,site.Seat,id,out _);
        }

        internal static bool KnownHome(DuelView v,int bank,int id,out bool disclosed)
        {
            disclosed=false;
            bool unknown=false;
            for(int seat=0;seat<v.SeatCount;seat++)
            {
                if(v.BankOf(seat)!=bank) continue;
                int home=v.HomeFor(seat);
                if(home<0) unknown=true;
                else if(RidgeLayout.HomeNode(home)==id) return disclosed=true;
            }
            return unknown;
        }

        internal static Target SiteAt(RidgeField field,Vector2 pixel) =>
            field.TryGround(pixel,out int x,out int y) ? new Target(Subject.Ground,-1,x,y) : default;

        // Only the perpendicular distance from the pointer to the waterline
        // is assisted. The along-shore coordinate is never quantized to a lot.
        internal static Target SiteAt(RidgeField field,DuelView v,Vector2 pixel,Hull kind)
        {
            if (kind!=Hull.Dock && kind!=Hull.Ferry) return SiteAt(field,pixel);
            var coast=v.Layout.Coast;
            if (coast==null || !field.CoastPick(pixel,out int x,out int y,shore:true)) return default;
            ShoreSite site;
            bool fit=kind==Hull.Dock ? coast.TryDock(x,y,out site,RidgePier.For(v.Layout.WorldScale,v.Layout.Scale).DryLength) :
                coast.TryLanding(x,y,out site,v.Layout.Marine.LandingHalf);
            if (!fit) return default;
            return new Target(kind==Hull.Dock ? Subject.Ground : Subject.Shore,-1,site.X,site.Y);
        }

        // Resolve occlusion in the submitted report first. Filter the winner
        // against the latest grant, without clicking through a lost contact.
        private static Contact? Current(DuelView sampled,DuelView current,Contact shown)
        {
            if(ReferenceEquals(sampled,current)) return shown;
            var live=Find(current,shown.Id);
            return shown.SameSighting(live) && (sampled.Tick<current.Tick || ReferenceEquals(shown,live)) ? live : null;
        }

        // Only primary colour candidates cross the write to the next frame.
        // Ordinary walkers store one pose. Mesh instances and animated mounts
        // contribute local pick geometry, never a renderer, contact or report.
        internal struct Body
        {
            internal long Sighting,SeenAfter;
            internal int Id,Seat,SeenFrom,First,End,Pad;
            internal Hull Kind;
            internal Vector3 Ground;
            internal float Height,Bearing,Radius,Width,Depth;
            internal bool Mounted,Shell,Guard,Selectable,Lost;
            internal Vector3 Center => Ground+Vector3.up*Height;

            internal Body(RidgeField field,DuelView view,Contact u,Vector3 ground)
            {
                this=default;
                Id=u.Id;
                Seat=u.Seat;
                Kind=u.Kind;
                Sighting=u.Sighting;
                SeenFrom=u.SeenFrom;
                SeenAfter=u.SeenAfter;
                Ground=ground;
                Height=RidgeField.Height(view,u);
                Pad=u.Pad;
                Shell=RidgeSpecialistView.PicksShell(u);
                if(RidgeDesigns.Added(Kind) || RidgeStats.Marine(Kind) || Kind==Hull.Dock) return;
                Mounted=u.WorldScale && u.Kind!=Hull.Lead;
                if(Mounted) Bearing=field.CameraPath.Bearing(view,u);
                else if(RidgeStats.Mobile(u.Kind)) Radius=RidgeField.Radius(view,u);
                else
                {
                    var site=new RidgeSite(u,bank:view.BankOf(u.Seat));
                    Width=.002f*site.HalfX;
                    Depth=.002f*site.HalfY;
                }
            }

            internal bool Matches(Contact? actor) => !Lost && actor!=null && actor.Id==Id && actor.Seat==Seat &&
                actor.Kind==Kind && actor.Sighting==Sighting && actor.SeenFrom==SeenFrom && actor.SeenAfter==SeenAfter;
        }

        internal sealed class History
        {
            private struct Shape
            {
                internal Matrix4x4 Inverse;
                internal Bounds Local,World;
                internal Mesh? Mesh;
                internal Dictionary<Mesh,RidgeIndustry.PickMesh>? Cache;
                internal Vector3[]? Rails;
                internal bool Broad;
                internal int SupportSeat;

                internal void Test(Ray ray,ref float best)
                {
                    if(Broad && !World.Contains(ray.origin) && (!World.IntersectRay(ray,out float at) || at>=best)) return;
                    if(Rails!=null)
                    {
                        if(RidgeFleetView.RampHit(ray,Inverse,Local,Rails,out float ramp)) best=Mathf.Min(best,ramp);
                        return;
                    }
                    if(Cache!=null && !Mesh) return;
                    var mesh=Cache!=null ? RidgeIndustry.PickKit.Surface(Mesh!,Cache) : null;
                    RidgeIndustry.PickKit.Intersect(ray,Inverse,mesh,Local,ref best);
                }
            }

            private readonly List<Shape> parts=new();
            private readonly List<bool> nodes=new();
            private readonly List<int> groves=new();
            private readonly List<(Rect Box,Target Target)> labels=new();
            private readonly Plane[] frustum=new Plane[6];
            internal readonly List<Body> Bodies=new();
            internal readonly List<Vector4> Apertures=new();
            internal readonly List<FieldHud.HitKey> Hud=new();
            internal RidgeInputAcquisition.Submission Stamp { get; private set; }
            private RidgeField.InputSurface surface;
            private ulong session;
            private int supportStart;
            private Matrix4x4 view,projection;
            private Rect viewport;
            private Vector3 origin,dx,dy,forward,fx,fy;
            internal float Near,Far,Focal;
            internal int Occupied { get; private set; }

            // Four assist diameters per cell. Index only when there are at
            // least as many primary colour rows as cells. Neither quantity
            // limits the number of contacts or changes the exact pick.
            private static float Cell(float assist) => 8*assist;
            private static int Cells(Rect area,float step) =>
                Mathf.CeilToInt(area.width/step)*Mathf.CeilToInt(area.height/step);
            internal static int IndexFrom(Camera lens) => Cells(lens.pixelRect,Cell(AssistPixels(lens)));

            // Use one pool, not a high-water allocation for every screen
            // cell an army passes through. The final bucket spans the lens.
            private readonly List<int> heads=new(),hits=new();
            private readonly List<(int Body,int Next)> links=new();
            private int columns,rows;
            private float assist;
            private int Column(float x) => Mathf.Clamp(Mathf.FloorToInt((x-viewport.xMin)/Cell(assist)),0,columns-1);
            private int Row(float y) => Mathf.Clamp(Mathf.FloorToInt((y-viewport.yMin)/Cell(assist)),0,rows-1);

            // The broad phase encloses the actual oriented hull, equipment
            // and click assistance. Unknown or near-plane extents take the
            // exact path on every query. Never truncate a large silhouette.
            private float Reach(DuelView sample,in Body unit,Vector3 pixel)
            {
                if(pixel.z<=Near) return float.PositiveInfinity;
                float radius=0;
                if(unit.Mounted && !RidgeDesigns.Qualifies(unit.Kind))
                {
                    var size=sample.Layout.Scale.For(sample.FactionOf(unit.Seat),unit.Kind);
                    var scale=WalkerSize(unit,size);
                    float top=Mathf.Max(unit.Height,scale.y-unit.Height);
                    radius=Mathf.Sqrt(.25f*(scale.x*scale.x+scale.z*scale.z)+top*top);
                }
                else if(unit.Width>0)
                    radius=.5f*Footprint(unit).magnitude;
                for(int i=unit.First;i<unit.End;i++)
                {
                    var part=parts[i];
                    if(!part.Broad) return float.PositiveInfinity;
                    radius=Mathf.Max(radius,Vector3.Distance(unit.Center,part.World.center)+part.World.extents.magnitude);
                }
                if(pixel.z<=radius) return float.PositiveInfinity;
                // Bound the perspective divide with the nearest point on
                // the sphere. Include off-axis projection and round outward
                // by a display pixel for the saved/live matrix conversion.
                float x=Mathf.Abs(pixel.x-viewport.center.x)+.5f*viewport.width*
                    (Mathf.Abs(projection.m00)+Mathf.Abs(projection.m01)+Mathf.Abs(projection.m02));
                float y=Mathf.Abs(pixel.y-viewport.center.y)+.5f*viewport.height*
                    (Mathf.Abs(projection.m10)+Mathf.Abs(projection.m11)+Mathf.Abs(projection.m12));
                float extent=Mathf.Max(x,y)*radius/(pixel.z-radius);
                return 1+Mathf.Max(assist,Mathf.Max(unit.Radius*Focal/pixel.z,extent));
            }

            private void Project(DuelView sample)
            {
                var step=Cell(assist);
                columns=Mathf.CeilToInt(viewport.width/step);
                rows=Mathf.CeilToInt(viewport.height/step);
                int whole=columns*rows;
                for(int cell=0;cell<=whole;cell++) heads.Add(-1);
                void Add(int cell,int body)
                {
                    links.Add((body,heads[cell]));
                    heads[cell]=links.Count-1;
                }
                for(int i=Bodies.Count-1;i>=0;i--)
                {
                    var unit=Bodies[i];
                    var pixel=Pixel(unit.Center);
                    float r=Reach(sample,unit,pixel);
                    // At most four entries per body, even when zoomed in.
                    if(!(2*r<step)) { Add(whole,i); continue; }
                    int left=Column(pixel.x-r), right=Column(pixel.x+r);
                    int bottom=Row(pixel.y-r), top=Row(pixel.y+r);
                    for(int y=bottom;y<=top;y++)
                        for(int x=left;x<=right;x++) Add(y*columns+x,i);
                }
            }

            // Indices address this immutable display interval only. A stable
            // merge preserves the original priority at equal depth or slop.
            internal List<int>? Candidates(DuelView sample,Vector2 from,Vector2 to)
            {
                if(Bodies.Count<Cells(viewport,Cell(assist)) || projection.m30!=0 || projection.m31!=0 ||
                    projection.m32!=-1 || projection.m33!=0) return null;
                if(columns==0) Project(sample);
                int left=Column(Mathf.Min(from.x,to.x)),right=Column(Mathf.Max(from.x,to.x));
                int bottom=Row(Mathf.Min(from.y,to.y)),top=Row(Mathf.Max(from.y,to.y));
                hits.Clear();
                int wide=heads[columns*rows];
                if(left==right && bottom==top)
                {
                    int local=heads[bottom*columns+left];
                    while(local>=0 || wide>=0)
                    {
                        if(wide<0 || local>=0 && links[local].Body<links[wide].Body)
                        { hits.Add(links[local].Body); local=links[local].Next; }
                        else { hits.Add(links[wide].Body); wide=links[wide].Next; }
                    }
                    return hits;
                }
                // A box can cross the same body several times. Preserve
                // roster order for formation planning. Large drags can use
                // the original dense walk as soon as it is cheaper.
                void Include(int link)
                {
                    for(;link>=0;link=links[link].Next) hits.Add(links[link].Body);
                }
                Include(wide);
                for(int y=bottom;y<=top;y++)
                for(int x=left;x<=right;x++)
                {
                    Include(heads[y*columns+x]);
                    if(hits.Count>=Bodies.Count) return null;
                }
                hits.Sort();
                int n=0;
                for(int i=0;i<hits.Count;i++)
                    if(n==0 || hits[n-1]!=hits[i]) hits[n++]=hits[i];
                hits.RemoveRange(n,hits.Count-n);
                return hits;
            }

            internal void Clear()
            {
                Stamp=default;
                surface=default;
                columns=rows=Occupied=0;
                heads.Clear();
                links.Clear();
                hits.Clear();
                parts.Clear();
                Bodies.Clear();
                Apertures.Clear();
                nodes.Clear();
                groves.Clear();
                Hud.Clear();
                labels.Clear();
            }

            internal bool Follows(RidgeField field) => Stamp.Sequence!=0 && session==field.InputSession &&
                surface.Matches(field.Lens);

            internal void Save(RidgeField field,DuelView shown,DuelView next)
            {
                Clear();
                var lens=field.Lens;
                session=field.InputSession;
                surface=field.Surface;
                Near=lens.nearClipPlane;
                Far=lens.farClipPlane;
                Focal=FocalPixels(lens);
                assist=AssistPixels(lens);
                view=lens.worldToCameraMatrix;
                projection=lens.projectionMatrix;
                viewport=lens.pixelRect;
                GeometryUtility.CalculateFrustumPlanes(lens,frustum);
                // On a flat near plane the ray origins and directions at
                // unit axial depth are affine in the two pixel coordinates.
                var a=lens.ScreenPointToRay(viewport.min);
                var b=lens.ScreenPointToRay(new Vector2(viewport.xMax,viewport.yMin));
                var c=lens.ScreenPointToRay(new Vector2(viewport.xMin,viewport.yMax));
                origin=a.origin;
                dx=b.origin-origin;
                dy=c.origin-origin;
                var axis=lens.transform.forward;
                forward=a.direction/Vector3.Dot(a.direction,axis);
                fx=b.direction/Vector3.Dot(b.direction,axis)-forward;
                fy=c.direction/Vector3.Dot(c.direction,axis)-forward;
                foreach(var actor in shown.Contacts)
                {
                    if(!field.TryPose(shown,actor,out var ground)) continue;
                    var row=new Body(field,shown,actor,ground)
                    {
                        First=parts.Count,
                        Lost=shown.Tick==next.Tick && !ReferenceEquals(shown,next) && Current(shown,next,actor)==null,
                        Selectable=CanSelect(shown,actor)
                    };
                    if(RidgeDesigns.Added(row.Kind)) field.SpecialistHit(shown,actor,default,out _,this);
                    else if(RidgeStats.Marine(row.Kind) || row.Kind==Hull.Dock)
                        field.FleetHit(shown,actor,default,out _,this);
                    else if(row.Mounted)
                    {
                        if(RidgeDesigns.Qualifies(row.Kind)) field.CameraPath.StructureHit(shown,actor,ground,default,out _,this);
                        else if(GuardFittings(field,shown,actor) is { } fitting)
                        {
                            row.Guard=true;
                            field.CameraPath.FittingHit(fitting,default,out _,this);
                        }
                        else if(row.Kind==Hull.Scout)
                        {
                            var size=shown.Layout.Scale.For(shown.FactionOf(row.Seat),row.Kind);
                            for(int i=0;i<2;i++)
                                if(field.SurveySocket(shown,actor,i==0) is { } glass)
                                    WorldBox(Instrument(glass.position,size));
                        }
                    }
                    row.End=parts.Count;
                    if(!RidgeDesigns.Added(row.Kind) && !RidgeStats.Marine(row.Kind) && row.Kind!=Hull.Dock &&
                        !RidgeStats.Mobile(row.Kind) && (uint)row.Pad<RidgeLayout.PadCount) Occupied|=1<<row.Pad;
                    Bodies.Add(row);
                }
                for(int id=0;id<shown.Layout.SiteTotal;id++) nodes.Add(KnownNode(shown,id));
                SaveGroves(shown);
                supportStart=parts.Count;
                Stamp=field.Submitted;
            }

            internal Ray ScreenRay(Vector2 pixel)
            {
                var uv=Rect.PointToNormalized(viewport,pixel);
                return new Ray(origin+dx*uv.x+dy*uv.y,forward+fx*uv.x+fy*uv.y);
            }

            internal Vector3 Pixel(Vector3 world)
            {
                var eye=view.MultiplyPoint3x4(world);
                if(eye.z>=0) return Vector3.back;
                var clip=projection.MultiplyPoint(eye);
                return new Vector3(viewport.center.x+viewport.width*.5f*clip.x,
                    viewport.center.y+viewport.height*.5f*clip.y,-eye.z);
            }

            internal bool InClip(Ray ray,float depth)
            {
                if(!(depth>=0)) return false;
                float z=-view.MultiplyPoint3x4(ValleyScene.RayPoint(ray,depth)).z;
                return z>=Near && z<=Far;
            }

            internal bool CutThrough(Ray ray,float depth)
            {
                var p=view.MultiplyPoint3x4(ValleyScene.RayPoint(ray,depth));
                p.z=-p.z;
                foreach(var area in Apertures) if(InAperture(p,area)) return true;
                return false;
            }

            internal void Box(Vector3 point,Quaternion inverse,Bounds local)
            {
                var matrix=Matrix4x4.TRS(inverse*(-point),inverse,Vector3.one);
                parts.Add(new Shape { Inverse=matrix,Local=local });
            }

            internal void WorldBox(Bounds world) => parts.Add(new Shape
                { Inverse=Matrix4x4.identity,Local=world,World=world,Broad=true });

            internal void Part(Renderer part,bool oriented,int seat=-1)
            {
                if(!part.enabled || part.forceRenderingOff || !part.gameObject.activeInHierarchy) return;
                var bounds=part.bounds;
                if(!GeometryUtility.TestPlanesAABB(frustum,bounds)) return;
                parts.Add(new Shape { Inverse=oriented ? part.worldToLocalMatrix : Matrix4x4.identity,
                    Local=oriented ? part.localBounds : bounds,World=bounds,Broad=true,SupportSeat=seat });
            }

            internal void Fitting(Bounds world,Renderer part,Mesh mesh,Dictionary<Mesh,RidgeIndustry.PickMesh> cache)
            {
                if(!GeometryUtility.TestPlanesAABB(frustum,world)) return;
                parts.Add(new Shape { Inverse=part.worldToLocalMatrix,Local=mesh.bounds,World=world,Broad=true,
                    Mesh=mesh,Cache=mesh.isReadable ? cache : null });
            }

            internal void Ramp(Matrix4x4 inverse,Bounds local,Vector3[] rails) =>
                parts.Add(new Shape { Inverse=inverse,Local=local,Rails=rails });

            internal bool Hit(in Body row,Ray ray,out float depth)
            {
                depth=float.PositiveInfinity;
                for(int i=row.First;i<row.End;i++) parts[i].Test(ray,ref depth);
                return depth<float.PositiveInfinity;
            }

            internal bool Support(DuelView current,Vector2 pixel)
            {
                if(current.HomeWorks.Phase==SitePhase.None) return false;
                var ray=ScreenRay(pixel);
                for(int i=supportStart;i<parts.Count;i++)
                {
                    var part=parts[i];
                    float depth=float.PositiveInfinity;
                    part.Test(ray,ref depth);
                    if(depth>0 && InClip(ray,depth) && current.WorksFor(part.SupportSeat).Phase!=SitePhase.None) return true;
                }
                return false;
            }

            internal bool Known(int id) => (uint)id<nodes.Count && nodes[id];
            // Preserve only the visible IDs from the submitted frame. InputReport
            // requires the same survey, so a delayed click can use its immutable
            // footprints without retaining the old report or copying every lobe.
            internal void SaveGroves(DuelView shown)
            {
                groves.Clear();
                for(int id=RidgeFeature.Fixed;id<shown.Features.Length;id++)
                    if(RidgeFelling.Visible(shown,id)) groves.Add(id);
            }

            internal int Grove(RidgeMap map,int x,int y)
            {
                foreach(int id in groves) if(RidgeFeature.WoodlotContains(map,id,x,y)) return id;
                return -1;
            }

            internal bool Valid(Contact? actor,List<int>? candidates)
            {
                if(actor==null) return false;
                int count=candidates?.Count ?? Bodies.Count;
                for(int i=0;i<count;i++)
                {
                    var row=Bodies[candidates==null ? i : candidates[i]];
                    if(row.Id==actor.Id) return row.Matches(actor);
                }
                return false;
            }

            internal void SaveLabels(float scale,float height,List<(Rect Box,int Id)> units,
                List<(Rect Box,int Id)> sites,List<(Rect Box,int Id)> pads)
            {
                void Add(List<(Rect Box,int Id)> source,Subject subject)
                {
                    foreach(var (box,id) in source)
                        labels.Add((new Rect(box.x*scale,(height-box.yMax)*scale,box.width*scale,box.height*scale),
                            new Target(subject,id)));
                }
                Add(units,Subject.Unit);
                Add(sites,Subject.Node);
                Add(pads,Subject.Pad);
            }

            internal Target? LabelAt(Vector2 pixel)
            {
                foreach(var entry in labels) if(entry.Box.Contains(pixel)) return entry.Target;
                return null;
            }

        }

        // The centre of a bent woodlot may be bare ground. Locate a real body
        // near the focus point (or the witnessed edge for a fracture cue).
        internal static (int X,int Y,int Width,int Depth) NearestGroveBody(RidgeMap map,int id,int x,int y)
        {
            long nearest=long.MaxValue;
            (int X,int Y,int Width,int Depth) result=default;
            foreach(var body in RidgeFeature.WoodlotBodies(map,id))
            {
                long dx=System.Math.Max(0,System.Math.Abs(x-body.X)-body.Width);
                long dy=System.Math.Max(0,System.Math.Abs(y-body.Y)-body.Depth);
                long distance=dx*dx+dy*dy;
                if(distance>=nearest) continue;
                nearest=distance;
                result=body;
            }
            return result;
        }

        internal static Target TargetAt(RidgeField field,DuelView current,Vector2 pixel,Target? marker=null)
        {
            var sampled=field.InputReport(current);
            if(sampled==null || !field.Lens.pixelRect.Contains(pixel)) return default;
            var prior=field.Borrowed;
            List<int>? candidates=null;
            var target=marker ?? HitTest(field,sampled,pixel,out candidates);
            if(target.What==Subject.Unit)
            {
                var shown=Find(sampled,target.Id);
                if(shown==null || !(prior?.Valid(shown,candidates) ?? field.PresentedPose(sampled,shown)) ||
                    Current(sampled,current,shown)==null)
                    return new Target(Subject.Lost,-1);
            }
            if(target.What==Subject.Node && (!(prior?.Known(target.Id) ?? KnownNode(sampled,target.Id)) || !KnownNode(current,target.Id)))
                return new Target(Subject.Lost,-1);
            if(target.What==Subject.Pad && (current.Layout.FreePlacement ||
                !RidgeLayout.Allowed(current.BankOf(current.Seat),current.HomePad,target.Id)))
                return new Target(Subject.Lost,-1);
            if(target.What==Subject.Grove && !RidgeOrders.GroveHit(current,target.Id,target.X,target.Y))
                return new Target(Subject.Lost,-1);
            return target;
        }

        // ScreenPointToRay starts on the near plane. Clip mounted geometry
        // in axial camera depth, not in oblique ray length.
        internal static bool InClip(Camera lens,Ray ray,float depth)
        {
            if(!(depth>=0)) return false;
            float z=Vector3.Dot(ValleyScene.RayPoint(ray,depth)-lens.transform.position,lens.transform.forward);
            return z>=lens.nearClipPlane && z<=lens.farClipPlane;
        }

        private static Target HitTest(RidgeField field,DuelView v,Vector2 pixel,out List<int>? candidates)
        {
            var lens=field.Lens;
            var prior=field.Borrowed;
            var ray=prior?.ScreenRay(pixel) ?? lens.ScreenPointToRay(pixel);
            float focal=prior?.Focal ?? FocalPixels(lens);
            float near=prior?.Near ?? lens.nearClipPlane,far=prior?.Far ?? lens.farClipPlane;
            Vector3 Screen(Vector3 point) => prior?.Pixel(point) ?? lens.WorldToScreenPoint(point);
            bool Clipped(float depth) => !(prior?.InClip(ray,depth) ?? InClip(lens,ray,depth));
            bool Known(int id) => prior?.Known(id) ?? KnownNode(v,id);
            float slop=AssistPixels(lens);
            float nearest=float.PositiveInfinity, bestSlop=float.PositiveInfinity;
            Target best=default, assisted=default;
            var rows=field.PickRows(v);
            candidates=rows?.Candidates(v,pixel,pixel);
            int occupied=rows?.Occupied ?? 0;

            void Assist(Subject what,int id,float distance)
            {
                if (distance<slop*slop && distance<bestSlop)
                {
                    bestSlop=distance;
                    assisted=new Target(what,id);
                }
            }

            void Mounted(Body unit,Contact? live)
            {
                var p=Screen(unit.Center);
                var size=v.Layout.Scale.For(v.FactionOf(unit.Seat),unit.Kind);
                bool building=RidgeDesigns.Qualifies(unit.Kind);
                float depth;
                bool hit=building ? prior!=null ? prior.Hit(unit,ray,out depth) :
                    field.CameraPath.StructureHit(v,live!,unit.Ground,ray,out depth) :
                    WalkerHit(field,v,unit,live,size,ray,out depth);
                if(hit)
                {
                    if(depth>=nearest || Clipped(depth) || building &&
                        (prior?.CutThrough(ray,depth) ?? field.CameraPath.CutThrough(v,ray,depth))) return;
                    nearest=depth;
                    best=new Target(Subject.Unit,unit.Id);
                    return;
                }
                if(p.z<near || p.z>far) return;
                // Help survey-size symbols only after a physical miss. A
                // magnified arch or the gap between legs stays transparent.
                if(Mathf.Min(size.WidthM,size.DepthM)*focal/p.z>2*slop) return;
                Assist(Subject.Unit,unit.Id,(pixel-(Vector2)p).sqrMagnitude);
            }

            void Consider(Subject what,int id,Vector3 center,float radius,Vector3 size)
            {
                var p=Screen(center);
                if (p.z<near || p.z>far) return;
                float distance=(pixel-(Vector2)p).sqrMagnitude;
                float r=radius*focal/p.z;
                // Machinery uses its projected radius. Rectangular buildings
                // and pads use their real footprint, even on a shallow orbit.
                float depth=Vector3.Dot(center-ray.origin,ray.direction)-radius;
                bool hit=size==Vector3.zero ? distance<=r*r :
                    new Bounds(center,size).IntersectRay(ray,out depth);
                if (hit)
                {
                    if (depth>=nearest) return;
                    nearest=depth;
                    best=new Target(what,id);
                }
                else Assist(what,id,distance);
            }

            int count=candidates?.Count ?? rows?.Bodies.Count ?? v.Contacts.Length;
            for(int i=0;i<count;i++)
            {
                Contact? live=null;
                Body u;
                if(rows!=null)
                {
                    u=rows.Bodies[candidates==null ? i : candidates[i]];
                    if(prior==null) live=Find(v,u.Id);
                }
                else
                {
                    live=v.Contacts[i];
                    if(!field.TryPose(v,live,out var ground)) continue;
                    u=new Body(field,v,live,ground);
                }
                bool specialist=RidgeDesigns.Added(u.Kind);
                if(specialist || RidgeStats.Marine(u.Kind) || u.Kind==Hull.Dock)
                {
                    float depth;
                    bool hit=prior!=null ? prior.Hit(u,ray,out depth) :
                        specialist ? field.SpecialistHit(v,live!,ray,out depth) : field.FleetHit(v,live!,ray,out depth);
                    if(hit && depth<nearest && !Clipped(depth))
                    {
                        nearest=depth;
                        best=new Target(Subject.Unit,u.Id);
                    }
                    else if(best.What==Subject.None && u.Shell)
                    {
                        var p=Screen(u.Center);
                        if(p.z>=near && p.z<=far) Assist(Subject.Unit,u.Id,(pixel-(Vector2)p).sqrMagnitude);
                    }
                    continue;
                }
                bool mobile=RidgeStats.Mobile(u.Kind);
                if(rows==null && !mobile && (uint)u.Pad<RidgeLayout.PadCount) occupied|=1<<u.Pad;
                if(u.Mounted) Mounted(u,live);
                else Consider(Subject.Unit,u.Id,u.Center,u.Radius,mobile ? Vector3.zero : Footprint(u));
            }
            for (int id=0;id<v.Layout.SiteTotal;id++)
            {
                if (!Known(id) || v.Layout.WetNode(id)) continue;
                var p=v.Layout.Site(id);
                var ore=v.Layout.Scale.DryOre(p.Type);
                float h=RidgeIndustry.SiteHeight*(v.Layout.WorldScale ? ore.ScaleY : 1);
                var body=v.Layout.WorldScale ? new Vector3(ore.WidthM,2*h,ore.DepthM)
                    : new Vector3(.002f*RidgeLayout.PadHalfX,2*h,.002f*RidgeLayout.NodeHalfZ);
                Consider(Subject.Node,id,field.Ground(p.X,p.Y)+Vector3.up*h,0,body);
            }
            // Only own empty pads are actionable. A hidden opposing building
            // and its empty pad must produce exactly the same local answer.
            for (int id=0;!v.Layout.FreePlacement && id<RidgeLayout.PadCount;id++)
            {
                if (!RidgeLayout.Allowed(v.BankOf(v.Seat),v.HomePad,id)) continue;
                if ((occupied&(1<<id))!=0) continue;
                var p=v.Layout.Pad(id);
                float h=RidgeIndustry.PadHeight*.5f;
                Consider(Subject.Pad,id,field.Ground(p.X,p.Y)+Vector3.up*h,0,
                    Footprint(RidgeLayout.Structure(id)==Hull.Tower,h));
            }
            if (best.What!=Subject.None) return best;
            if (assisted.What!=Subject.None) return assisted;
            if (v.Layout.Coastal && field.CoastPick(pixel,out int x,out int y))
            {
                // Pick the actual ore ring in the water plane, after an
                // occupying ship has had the first chance at a hull hit.
                float radius=1000*RidgeIndustry.WetRadius;
                float rx=v.Layout.WorldScale ? radius*v.Layout.Scale.WetOre.ScaleX : radius;
                float ry=v.Layout.WorldScale ? radius*v.Layout.Scale.WetOre.ScaleZ : radius;
                for (int id=0;id<v.Layout.SiteTotal;id++)
                {
                    if (!v.Layout.WetNode(id) || !Known(id)) continue;
                    var p=v.Layout.Site(id);
                    long dx=p.X-x,dy=p.Y-y;
                    if (dx*dx/(rx*rx)+dy*dy/(ry*ry)<=1) return new Target(Subject.Node,id);
                }
                return new Target(Subject.Water,-1,x,y);
            }
            if (!field.TryGround(pixel,out int gx,out int gy)) return default;
            int grove=prior?.Grove(v.Layout,gx,gy) ?? RidgeOrders.GroveAt(v,gx,gy);
            if (grove>=0) return new Target(Subject.Grove,grove,gx,gy);
            return v.Layout.Blocked(gx,gy) ? default : new Target(Subject.Ground,-1,gx,gy);
        }

        // The chassis is instanced, without a selectable Transform. Follow
        // the interpolated deck bearing and the attached survey instrument.
        private static Bounds Instrument(Vector3 position,RidgeSize size) =>
            new(position,Vector3.one*(size.WidthM*.32f));

        private static Vector3 WalkerSize(in Body actor,RidgeSize size) =>
            new(size.WidthM,actor.Kind==Hull.Worker ? 2*actor.Height : size.HeightM,size.DepthM);

        private static Vector3 Footprint(in Body actor) =>
            new(actor.Width,Mathf.Max(.12f,2*actor.Height),actor.Depth);

        // Deployed Sweep shoes extend beyond the Far Shore walker box.
        // Use the same mounted surfaces on the live and retired input paths.
        private static RidgeIndustry.PickKit? GuardFittings(RidgeField field,DuelView view,Contact? actor) =>
            actor is { Kind: Hull.Patrol } && (actor.Detail.Deployed || view.FactionOf(actor.Seat)==Side.Custodians)
                ? field.GuardParts(view,actor) : null;

        private static bool WalkerHit(RidgeField field,DuelView view,in Body actor,Contact? live,RidgeSize size,
            Ray ray,out float depth)
        {
            var inverse=Quaternion.Euler(0,-actor.Bearing,0);
            var local=new Ray(inverse*(ray.origin-actor.Ground),inverse*ray.direction);
            var scale=WalkerSize(actor,size);
            var body=new Bounds(Vector3.up*(scale.y*.38f),new Vector3(scale.x,scale.y*.76f,scale.z));
            bool hit=body.IntersectRay(local,out depth);
            bool guard=actor.Guard;
            if(field.Borrowed is { } prior)
            {
                if(prior.Hit(actor,ray,out float fitting) && (!hit || fitting<depth)) { depth=fitting; hit=true; }
            }
            else if(GuardFittings(field,view,live) is { } parts)
            {
                guard=true;
                if(field.CameraPath.FittingHit(parts,ray,out float fitting) && (!hit || fitting<depth))
                { depth=fitting; hit=true; }
            }
            else if(actor.Kind==Hull.Scout)
            {
                for(int i=0;i<2;i++)
                {
                    if(field.SurveySocket(view,live!,i==0) is not { } glass) continue;
                    var lens=Instrument(glass.position,size);
                    if(lens.IntersectRay(ray,out float t) && (!hit || t<depth)) { depth=t; hit=true; }
                }
            }
            // Only the Custodian mount replaces the upper chassis box.
            if(guard && size.Faction==Side.Custodians) return hit;
            var top=new Bounds(Vector3.up*(scale.y*.84f),new Vector3(scale.x*.78f,scale.y*.32f,scale.z*.78f));
            if(top.IntersectRay(local,out var at) && (!hit || at<depth)) { depth=at; hit=true; }
            return hit;
        }

        private static Vector3 Footprint(bool tower,float height) =>
            new Vector3(.002f*(tower ? RidgeLayout.TowerHalf : RidgeLayout.PadHalfX),
                Mathf.Max(.12f,2*height),.002f*(tower ? RidgeLayout.TowerHalf : RidgeLayout.PadHalfZ));

        internal static int Pick(RidgeField field,DuelView v,Vector2 pixel)
        {
            var target=TargetAt(field,v,pixel);
            return target.What==Subject.Unit ? target.Id : -1;
        }

        internal static int PickNode(RidgeField field,DuelView v,Vector2 pixel)
        {
            var target=TargetAt(field,v,pixel);
            return target.What==Subject.Node ? target.Id : -1;
        }

        internal static void Apply(RidgeField field,DuelView v,Vector2 from,Vector2 to,
            bool shift,HashSet<int> selected,Target? marker=null)
        {
            var sampled=field.InputReport(v);
            if(sampled==null) return;
            var lens=field.Lens;
            Rect viewport=lens.pixelRect;
            if (!viewport.Contains(from) || !viewport.Contains(to)) return;
            if (Click(lens,from,to))
            {
                var target=TargetAt(field,v,to,marker);
                int id=target.What==Subject.Unit ? target.Id : -1;
                if (CanSelect(v,Find(v,id))) Toggle(selected,id,shift);
                else if (!shift) selected.Clear();
                return;
            }

            // Drag selects mobile units only. A factory inside the formation
            // must not redirect a ground order into a rally point.
            if (!shift) selected.Clear();
            var box=Rect.MinMaxRect(Mathf.Min(from.x,to.x),Mathf.Min(from.y,to.y),
                Mathf.Max(from.x,to.x),Mathf.Max(from.y,to.y));
            if(field.PickRows(sampled) is { } rows)
            {
                var prior=field.Borrowed;
                var candidates=rows.Candidates(sampled,from,to);
                int count=candidates?.Count ?? rows.Bodies.Count;
                for(int i=0;i<count;i++)
                {
                    var row=rows.Bodies[candidates==null ? i : candidates[i]];
                    if(!row.Selectable || !RidgeStats.Mobile(row.Kind)) continue;
                    var p=prior?.Pixel(row.Center) ?? lens.WorldToScreenPoint(row.Center);
                    if(p.z<rows.Near || p.z>rows.Far || !box.Contains(p)) continue;
                    var actor=Find(sampled,row.Id);
                    if(row.Matches(actor) && CanSelect(v,Current(sampled,v,actor!))) selected.Add(row.Id);
                }
                return;
            }
            for (int i=0;i<sampled.Contacts.Length;i++)
            {
                var u=sampled.Contacts[i];
                if (!CanSelect(sampled,u) || !RidgeStats.Mobile(u.Kind)) continue;
                Vector3 p=Pixel(field,sampled,i);
                if (p.z>=lens.nearClipPlane && p.z<=lens.farClipPlane && box.Contains(p) &&
                    CanSelect(v,Current(sampled,v,u)))
                    selected.Add(u.Id);
            }
        }

        internal static void Toggle(HashSet<int> selected,int id,bool shift)
        {
            if (!shift) selected.Clear();
            if (!selected.Add(id)) selected.Remove(id);
        }
    }
}
