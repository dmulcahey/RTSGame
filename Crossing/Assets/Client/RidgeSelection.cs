#nullable enable
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace Crossing
{
    // Bottom-left render pixels throughout. IDs are stable across reorders,
    // reinforcement and loss of contact. No snapshot index survives a pick.
    internal static class RidgeSelection
    {
        internal enum Subject { None, Ground, Unit, Node, Pad, Water, Shore, Grove }
        internal readonly struct Target
        {
            internal readonly Subject What;
            internal readonly int Id, X, Y;
            internal Target(Subject what,int id,int x=0,int y=0)
            { What=what; Id=id; X=x; Y=y; }
        }

        // WithEvents shares the published, viewer-filtered array. A replacement,
        // even on the same tick, has its own index. Neither the index nor its
        // weak key keeps an old frame or a previous sighting alive.
        private static readonly ConditionalWeakTable<Contact[],ContactIndex> contacts = new();
        private static readonly ConditionalWeakTable<Contact[],ContactIndex>.CreateValueCallback buildIndex =
            units => new ContactIndex(units);

        private sealed class ContactIndex
        {
            private readonly int first;
            private readonly int[]? slots;
            private readonly Dictionary<int,int>? sparse;

            internal ContactIndex(Contact[] units)
            {
                // Reports have unique positive IDs but no required sort order.
                int last=first=units[0].Id;
                foreach (var unit in units)
                {
                    if (unit.Id<first) first=unit.Id;
                    if (unit.Id>last) last=unit.Id;
                }
                // Use a direct table only when it fits in the space of one
                // (ID, position) pair per contact. Zero denotes a missing ID.
                int span=last-first+1;
                if (span<=2*units.Length)
                {
                    slots=new int[span];
                    for (int i=0;i<units.Length;i++) slots[units[i].Id-first]=i+1;
                }
                else
                {
                    sparse=new Dictionary<int,int>(units.Length);
                    for (int i=0;i<units.Length;i++) sparse.Add(units[i].Id,i);
                }
            }

            internal int Position(int id)
            {
                if (slots==null) return sparse!.TryGetValue(id,out int i) ? i : -1;
                int offset=id-first;
                return (uint)offset<slots.Length ? slots[offset]-1 : -1;
            }
        }

        internal static Contact? Find(DuelView view,int id)
        {
            if (id<=0) return null;
            var units=view.Units;
            if (units.Length==0) return null;
            int index=contacts.GetValue(units,buildIndex).Position(id);
            return index>=0 && units[index].Health>0 ? units[index] : null;
        }

        // Coalesced reports can contain a hit from a retired sighting even on
        // the tick of reacquisition. Only a lethal hit may use a vanished body.
        internal static Contact? ImpactTarget(DuelView view,DuelView? prior,in BattleEvent hit)
        {
            var victim=Find(view,hit.Target);
            if (victim==null && hit.Lethal && prior!=null && prior.Seat==view.Seat &&
                prior.PublicAudience==view.PublicAudience && prior.Own==view.Own && prior.Rival==view.Rival &&
                prior.Tick<=hit.Tick && hit.Tick<=view.Tick)
                victim=Find(prior,hit.Target);
            return victim!=null && victim.InSighting(hit) ? victim : null;
        }

        internal static void Prune(DuelView view,HashSet<int> selected) =>
            selected.RemoveWhere(id=>Find(view,id)?.Seat!=view.Seat);

        internal static Vector3 Pixel(RidgeField field,DuelView view,int index)
        {
            var u=view.Units[index];
            return field.Lens.WorldToScreenPoint(field.Member(u)+Vector3.up*RidgeField.Height(view,u));
        }

        internal static float Radius(DuelView view,int index,float pixelsPerMetre) =>
            RidgeField.Radius(view,view.Units[index])*pixelsPerMetre;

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
        internal static Rect? CoverMarker(Vector2 point,Rect available,List<(Rect Box,int Id)> labels)
        {
            if(!available.Contains(point)) return null;
            for(int r=0;r<=3;r++)
            for(int y=-r;y<=r;y++)
            for(int x=-r;x<=r;x++)
            {
                if(Mathf.Max(Mathf.Abs(x),Mathf.Abs(y))!=r) continue;
                var box=new Rect(point.x+18*x-7.5f,point.y+18*y-7.5f,15,15);
                if(box.xMin<available.xMin || box.xMax>available.xMax ||
                    box.yMin<available.yMin || box.yMax>available.yMax) continue;
                bool overlap=false;
                foreach(var other in labels)
                    if(other.Box.Overlaps(box)) { overlap=true; break; }
                if(!overlap) return box;
            }
            return null;
        }

        internal static bool Click(Camera lens,Vector2 from,Vector2 to)
        {
            float tolerance=Mathf.Max(4,6*Mathf.Min(lens.pixelWidth/1440f,lens.pixelHeight/810f));
            return (from-to).sqrMagnitude<tolerance*tolerance;
        }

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
            int home=site.Seat==v.Seat ? v.HomePad : v.RivalHomePad;
            return home<0 || RidgeLayout.HomeNode(home)==id;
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

        internal static Target TargetAt(RidgeField field,DuelView v,Vector2 pixel)
        {
            var lens=field.Lens;
            if (!lens.pixelRect.Contains(pixel)) return default;
            var ray=lens.ScreenPointToRay(pixel);
            float focal=FocalPixels(lens);
            float slop=Mathf.Max(5,9*Mathf.Min(lens.pixelWidth/1440f,lens.pixelHeight/810f));
            float nearest=float.PositiveInfinity, bestSlop=float.PositiveInfinity;
            Target best=default, assisted=default;
            int occupied=0;

            void Assist(Subject what,int id,float distance)
            {
                if (distance<slop*slop && distance<bestSlop)
                {
                    bestSlop=distance;
                    assisted=new Target(what,id);
                }
            }

            void Mounted(Contact unit,Vector3 basePoint,Vector3 center)
            {
                var p=lens.WorldToScreenPoint(center);
                var size=v.Layout.Scale.For(unit.Seat==v.Seat ? v.Own : v.Rival,unit.Kind);
                bool building=RidgeDesigns.Qualifies(unit.Kind);
                float depth;
                bool hit=building ? field.CameraPath.StructureHit(v,unit,basePoint,ray,out depth) :
                    WalkerHit(field,v,unit,size,basePoint,ray,out depth);
                if(hit)
                {
                    if(depth<0 || depth>=nearest || building && field.CameraPath.CutThrough(v,ray,depth)) return;
                    float z=Vector3.Dot(ray.GetPoint(depth)-lens.transform.position,lens.transform.forward);
                    if(z<lens.nearClipPlane || z>lens.farClipPlane) return;
                    nearest=depth;
                    best=new Target(Subject.Unit,unit.Id);
                    return;
                }
                if(p.z<lens.nearClipPlane || p.z>lens.farClipPlane) return;
                // Help survey-size symbols only after a physical miss. A
                // magnified arch or the gap between legs stays transparent.
                if(Mathf.Min(size.WidthM,size.DepthM)*focal/p.z>2*slop) return;
                Assist(Subject.Unit,unit.Id,(pixel-(Vector2)p).sqrMagnitude);
            }

            void Consider(Subject what,int id,Vector3 center,float radius,Vector3 size)
            {
                var p=lens.WorldToScreenPoint(center);
                if (p.z<lens.nearClipPlane || p.z>lens.farClipPlane) return;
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

            foreach (var u in v.Units)
            {
                if (u.Health<=0) continue;
                float h=RidgeField.Height(v,u);
                var ground=field.Member(u);
                var center=ground+Vector3.up*h;
                if (RidgeDesigns.Added(u.Kind))
                {
                    if (field.SpecialistHit(v,u,ray,out float depth) && depth>=0 && depth<nearest)
                    {
                        nearest=depth;
                        best=new Target(Subject.Unit,u.Id);
                    }
                    else if (best.What==Subject.None && RidgeSpecialistView.PicksShell(u))
                    {
                        // The Eccentric's centre can be open all the way to
                        // the ground. Any real hit still wins through the gap.
                        var p=lens.WorldToScreenPoint(center);
                        if (p.z>=lens.nearClipPlane && p.z<=lens.farClipPlane)
                            Assist(Subject.Unit,u.Id,(pixel-(Vector2)p).sqrMagnitude);
                    }
                }
                else if (RidgeStats.Marine(u.Kind) || u.Kind==Hull.Dock)
                {
                    if (field.FleetHit(v,u,ray,out float depth) && depth>=0 && depth<nearest)
                    {
                        nearest=depth;
                        best=new Target(Subject.Unit,u.Id);
                    }
                }
                else if(u.WorldScale && u.Kind!=Hull.Lead)
                {
                    if((uint)u.Pad<RidgeLayout.PadCount && !RidgeStats.Mobile(u.Kind)) occupied|=1<<u.Pad;
                    Mounted(u,ground,center);
                }
                else if (RidgeStats.Mobile(u.Kind))
                    Consider(Subject.Unit,u.Id,center,RidgeField.Radius(v,u),Vector3.zero);
                else
                {
                    if ((uint)u.Pad<RidgeLayout.PadCount) occupied|=1<<u.Pad;
                    var site=new RidgeSite(u);
                    Consider(Subject.Unit,u.Id,center,0,new Vector3(
                        .002f*site.HalfX,Mathf.Max(.12f,2*h),.002f*site.HalfY));
                }
            }
            for (int id=0;id<v.Layout.SiteTotal;id++)
            {
                if (!KnownNode(v,id) || v.Layout.WetNode(id)) continue;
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
                if (!RidgeLayout.Allowed(v.Seat,v.HomePad,id)) continue;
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
                    if (!v.Layout.WetNode(id) || !KnownNode(v,id)) continue;
                    var p=v.Layout.Site(id);
                    long dx=p.X-x,dy=p.Y-y;
                    if (dx*dx/(rx*rx)+dy*dy/(ry*ry)<=1) return new Target(Subject.Node,id);
                }
                return new Target(Subject.Water,-1,x,y);
            }
            if (!field.TryGround(pixel,out int gx,out int gy)) return default;
            int grove=RidgeOrders.GroveAt(v,gx,gy);
            if (grove>=0) return new Target(Subject.Grove,grove,gx,gy);
            return v.Layout.Blocked(gx,gy) ? default : new Target(Subject.Ground,-1,gx,gy);
        }

        // The chassis is instanced, without a selectable Transform. Follow
        // the interpolated deck bearing and the attached survey instrument.
        private static bool WalkerHit(RidgeField field,DuelView view,Contact actor,RidgeSize size,
            Vector3 ground,Ray ray,out float depth)
        {
            var inverse=Quaternion.Euler(0,-field.CameraPath.Bearing(actor),0);
            var local=new Ray(inverse*(ray.origin-ground),inverse*ray.direction);
            // Reserve the same reel height even when cargo information is
            // private. The Scout instrument has its own live sockets below.
            float topY=actor.Kind==Hull.Worker ? 2*RidgeField.Height(view,actor) : size.HeightM;
            var scale=new Vector3(size.WidthM,topY,size.DepthM);
            var body=new Bounds(Vector3.up*(scale.y*.38f),new Vector3(scale.x,scale.y*.76f,scale.z));
            bool hit=body.IntersectRay(local,out depth);
            if(actor.Kind==Hull.Patrol && size.Faction==Side.Custodians && field.GuardParts(view,actor) is { } parts)
            {
                if(field.CameraPath.FittingHit(parts,ray,out float fitting) && (!hit || fitting<depth))
                {
                    depth=fitting;
                    return true;
                }
                return hit;
            }
            var top=new Bounds(Vector3.up*(scale.y*.84f),new Vector3(scale.x*.78f,scale.y*.32f,scale.z*.78f));
            if(top.IntersectRay(local,out var at) && (!hit || at<depth)) { depth=at; hit=true; }
            if(actor.Kind==Hull.Scout)
            {
                for(int i=0;i<2;i++)
                {
                    var glass=field.SurveySocket(view,actor,i==0);
                    if(!glass.HasValue) continue;
                    var lens=new Bounds(glass.Value.position,Vector3.one*(size.WidthM*.32f));
                    if(lens.IntersectRay(ray,out float t) && (!hit || t<depth)) { depth=t; hit=true; }
                }
            }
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
            var lens=field.Lens;
            Rect viewport=lens.pixelRect;
            if (!viewport.Contains(from) || !viewport.Contains(to)) return;
            if (Click(lens,from,to))
            {
                var target=marker ?? TargetAt(field,v,to);
                int id=target.What==Subject.Unit ? target.Id : -1;
                if (Find(v,id)?.Seat==v.Seat) Toggle(selected,id,shift);
                else if (!shift) selected.Clear();
                return;
            }

            // Drag selects mobile units only. A factory inside the formation
            // must not redirect a ground order into a rally point.
            if (!shift) selected.Clear();
            var box=Rect.MinMaxRect(Mathf.Min(from.x,to.x),Mathf.Min(from.y,to.y),
                Mathf.Max(from.x,to.x),Mathf.Max(from.y,to.y));
            for (int i=0;i<v.Units.Length;i++)
            {
                var u=v.Units[i];
                if (u.Seat!=v.Seat || u.Health<=0 || !RidgeStats.Mobile(u.Kind)) continue;
                Vector3 p=Pixel(field,v,i);
                if (p.z>=lens.nearClipPlane && p.z<=lens.farClipPlane && box.Contains(p))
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
