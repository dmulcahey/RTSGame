#nullable enable
using UnityEngine;

namespace Crossing
{
    // A kit is authored in metres above a fixed bearing. Keep the bearing in
    // world metres while sizing its shell, sockets and mechanisms as one tree.
    internal readonly struct RidgeSpecialistFit
    {
        internal readonly RidgeSize Size;
        internal readonly Vector3 Scale;
        internal readonly float Width, Depth, Height;
        internal readonly bool WorldScale;

        internal RidgeSpecialistFit(Hull kind, bool worldScale)
        {
            Size = RidgeScale.Site(kind);
            WorldScale = worldScale;
            Width = (worldScale ? Size.Width : Size.SourceWidth) * .001f;
            Depth = (worldScale ? Size.Depth : Size.SourceDepth) * .001f;
            float bearing = RidgeDesigns.Building(kind) ? RidgeIndustry.PadHeight : 0;
            Height = Mathf.Max(.001f,(worldScale ? Size.Height : Size.SourceHeight) * .001f - bearing);
            Scale = !worldScale || Size.Unchanged ? Vector3.one :
                new Vector3(Size.ScaleX,Height / (Size.SourceHeight * .001f - bearing),Size.ScaleZ);
        }

        internal Vector3 Point(Vector3 local) => Vector3.Scale(local,Scale);

        // A changed hull moves loose equipment and people with their socket.
        // Their dimensions still belong to their own catalogue rows. Cancel
        // inherited stretch before the occupant's yaw or reclining rotation.
        internal static void Resize(Transform frame,Vector3 scale)
        {
            if (frame.localScale == scale) return;
            frame.localScale = scale;
            const string seat = "Independent socket";
            // Only when switching between differently sized kit variants.
            foreach (var part in frame.GetComponentsInChildren<Transform>(true))
            {
                if (part.name is not ("HarborEast" or "HarborWest" or "FreightEast" or "FreightWest"
                    or RidgeCivicModel.Gurney or RidgeForklift.Body or "QuayDolly")) continue;
                // A reclining passenger is already in the cot's rigid frame.
                if (part.parent.name == RidgeCivicModel.CotPassenger) continue;
                var mount = part.parent;
                if (mount.name != seat)
                {
                    mount = new GameObject(seat).transform;
                    mount.SetParent(part.parent,false);
                    // Cots run directly on a moving arm. Keep its travel and
                    // rotation on the bed side of the independent bearing.
                    bool moving = part.name == RidgeCivicModel.Gurney;
                    if (!moving) mount.localPosition = part.localPosition;
                    part.SetParent(mount,false);
                    if (!moving) part.localPosition = Vector3.zero;
                }
                mount.localScale = RidgeKit.BeforeFit(Vector3.one,mount.parent.lossyScale);
            }
        }

        // Renderer.bounds is an axis-aligned broad phase. A long turned
        // carriage or boom can otherwise mask an entire adjacent lane.
        internal static bool Hit(Renderer part,Ray ray,bool oriented,out float depth)
        {
            depth = float.PositiveInfinity;
            if (!part.enabled || part.forceRenderingOff || !part.gameObject.activeInHierarchy ||
                !part.bounds.IntersectRay(ray,out depth)) return false;
            if (!oriented) return true;
            var inverse = part.worldToLocalMatrix;
            var direction = inverse.MultiplyVector(ray.direction);
            float length = direction.magnitude;
            if (length < .000001f) return false;
            var local = new Ray(inverse.MultiplyPoint3x4(ray.origin),direction / length);
            if (!part.localBounds.IntersectRay(local,out float entry)) return false;
            depth = entry / length;
            return true;
        }

        // The skid's long axis is X in its yard, Z when seated on the mover.
        // Its own dimensions survive either mount. Cancel only inherited scale.
        internal Vector3 SeatScale => new(Scale.z,Scale.y,Scale.x);
        internal Vector3 SkidOnMover(Hull payload) =>
            RidgeKit.BeforeFit(new RidgeSpecialistFit(payload,WorldScale).Scale,SeatScale);

        internal Vector3 PackedSize(Hull payload)
        {
            var load = new RidgeSpecialistFit(payload, WorldScale).Scale;
            return new Vector3(RidgeKilnModel.PackedWidth * load.z,
                RidgeKilnModel.PackedHeight * load.y,RidgeKilnModel.PackedLength * load.x);
        }
    }

    // One motion schedule for the four hold-downs, sprung deck, case and
    // crane. A reversal on the original pad has no received payload.
    internal readonly struct RidgeLiftPose
    {
        internal const float FoldedAt = .50f;
        internal const float HookX = .452f, HookDepth = 1.30f;
        internal readonly float Grip, Weight, Transfer, Lift, Fold;

        // Undo only the completed fraction of a pickup. The reverse order's
        // own total counts ticks to undo. An older report may lack the
        // original forward duration.
        internal static float Progress(FieldDetail d)
        {
            if (d.Total <= 0) return 0;
            if (d.Load == 0 && d.Mode == FieldOp.Unload)
                return Mathf.Clamp01((float)d.Left / Mathf.Max(d.Total,d.Charge));
            return Mathf.Clamp01(1f - (float)d.Left / d.Total);
        }

        internal RidgeLiftPose(FieldDetail d)
        {
            float p = Progress(d);
            bool delivering = d.Load != 0;
            float Phase(float start,float end) => Mathf.Clamp01(Mathf.SmoothStep(0,1,Mathf.InverseLerp(start,end,p)));
            Fold = delivering ? 1 : Phase(0,FoldedAt);
            if (delivering)
            {
                Grip = 1-Phase(0,.15f);
                Weight = 1-Phase(.15f,.25f);
                Lift = Phase(.15f,.32f)-Phase(.76f,.98f);
                Transfer = Phase(.32f,.76f);
            }
            else
            {
                Lift = Phase(FoldedAt,.60f)-Phase(.82f,.94f);
                Transfer = Phase(.60f,.82f);
                Weight = Phase(.88f,.94f);
                Grip = Phase(.94f,1);
            }
        }

        // +X is along the jib. The hook's lower curve sits just outboard
        // of the vertical line, so the line stops inboard by that amount.
        internal static (float Yaw,float Pitch,float Extension,float Drop) Reach(
            Vector3 target,Vector3 elbow,float length)
        {
            float yaw = -Mathf.Atan2(target.z,target.x) * Mathf.Rad2Deg;
            float radius = Mathf.Sqrt(target.x*target.x+target.z*target.z);
            float run = radius - HookX - elbow.x;
            float lift = Mathf.Max(3.25f,target.y+HookDepth+1f-elbow.y);
            float pitch = Mathf.Atan2(lift,run) * Mathf.Rad2Deg;
            return (yaw,pitch,Mathf.Sqrt(run*run+lift*lift)/length,elbow.y+lift-target.y-HookDepth);
        }
    }
}
