#nullable enable
using UnityEngine;

namespace Crossing
{
    // Keep the deck feet stationary through the entire raise/scan/fold stroke.
    // CU already has a split mast. FS has three rigid articles in one native
    // stream. Keep its original triangles, paint, order and LOD thresholds.
    internal sealed class RidgeScoutRig
    {
        private static readonly Vector3 Heel = new(0,.069f,0);
        private static readonly Vector3 Hub = new(.144f,.356f,-.064f);
        private const float OpenFan = 1.26f;
        private readonly Transform arm;
        internal readonly Transform Lens;
        internal readonly Geometry Shape;

        internal RidgeScoutRig(Transform instrument,Vector3 bearing,RidgeWalkerFit fit,float socketY,
            RidgeRigParts? fan)
        {
            bool paddle = fan==null;
            Shape=new Geometry(paddle,bearing,fit,socketY);
            if (paddle) arm = Lens = instrument;
            else
            {
                arm = RidgeRigParts.Link(instrument,"Fan elbow");
                Lens = RidgeRigParts.Link(instrument,"Gold sight");
                // A long elbow would stretch its bottom axle through the
                // clip plane. Keep those two native drums in the fixed seat
                // when the extended radius consumes the journal clearance.
                bool pin = (Heel.y-.024153f)*Shape.Open > Heel.y-.002f;
                fan!.Bind(instrument,arm,Lens,pin);
                var group = instrument.GetComponent<LODGroup>();
                group.size = Mathf.Max(group.size,(fit.WorkingTop-socketY)/RidgeCompany.Scale);
            }
        }

        // The top and the aft corner lie on different edges of the lens.
        // Use the supporting points of the native LOD0 profiles in the fold
        // plane. A taller instrument can stand more upright for transport
        // without protruding behind a short chassis. Solve once per fitting.
        internal static (float pitch,float closed,float open) Stops(bool paddle,Vector3 joint,
            RidgeWalkerFit fit,float socketY)
        {
            float top = (fit.StowedTop-socketY)/RidgeCompany.Scale - joint.y;
            float raised = (fit.WorkingTop-socketY)/RidgeCompany.Scale - joint.y;
            float open = paddle ? raised / (.682334f-joint.y) :
                (raised - OpenFan*(.695494f-Hub.y))/(Hub.y-joint.y);
            // The CU and FS rear extremities are .636 and .702 in chassis
            // space. Reserve the signed margins for deck pitch and LOD rims.
            float room = ((paddle ? .626f : .684f) + RidgeWalkerFit.Clips.z)
                * fit.Body.z / RidgeCompany.Scale;
            float Reach(float pitch,out float arm)
            {
                float angle = pitch*Mathf.Deg2Rad;
                float s = Mathf.Sin(angle), c = Mathf.Cos(angle);
                if (paddle)
                {
                    float Span(float y,float z) => (top+s*(z-joint.z))/(c*(y-joint.y));
                    arm = Mathf.Min(Span(.673207f,-.082590f),Span(.682334f,-.090153f));
                    return -joint.z - Mathf.Min(
                        s*arm*(.665285f-joint.y)+c*(-.170361f-joint.z),
                        s*arm*(.653871f-joint.y)+c*(-.173557f-joint.z));
                }
                // The foil stays at its authored size relative to the hub
                // until it clears the deck. Only the lower link extends.
                float Edge(float y,float z) => c*(y-Hub.y)-s*(z-Hub.z);
                float crest = pitch == -46 ? .198091f : Mathf.Max(Edge(.686658f,-.107935f),
                    Mathf.Max(Edge(.692784f,-.114111f),Edge(.695494f,-.124196f)));
                arm = (top-crest+s*Hub.z)/(c*(Hub.y-joint.y));
                float Back(float y,float z) => s*(y-Hub.y)+c*z;
                return -s*arm*(Hub.y-joint.y)-Mathf.Min(Back(.675146f,-.186120f),
                    Mathf.Min(Back(.671284f,-.189590f),Back(.665158f,-.192466f)));
            }
            float folded = paddle ? -55 : -46;
            if (Reach(folded,out var closed)<=room) return (folded,closed,open);
            float upright = 0;
            for (int i=0;i<14;i++)
            {
                float trial = (folded+upright)*.5f;
                if (Reach(trial,out _)>room) folded = trial;
                else upright = trial;
            }
            Reach(upright,out closed);
            return (upright,closed,open);
        }

        // This clock belongs to one continuous sighting, independent of
        // the lens or the direct/instanced representation of the fitting.
        internal struct Posture
        {
            private const float Stroke=.4f, Swivel=.2f;
            private float clock, lift;
            internal bool Folding => lift<Stroke;
            internal bool Folded => lift==0;
            internal void Reset() => clock=float.NaN;

            internal bool Advance(bool deployed,float seconds,bool scaled,out float raise,out float sweep)
            {
                float elapsed=seconds-clock;
                clock=seconds;
                // A settled arm stays still relative to its moving deck.
                // A reset or reverse step always writes both stops anew.
                if (scaled && !deployed && Folded && elapsed>=0)
                {
                    raise=sweep=0;
                    return false;
                }
                float target=deployed ? Stroke+Swivel : 0;
                lift=elapsed>=0 ? Mathf.MoveTowards(lift,target,elapsed) : target;
                raise=lift/Stroke;
                sweep=Mathf.SmoothStep(0,1,(lift-Stroke)/Swivel);
                return true;
            }

            internal static Quaternion Yaw(float sweep,float seconds) => sweep>0
                ? Quaternion.Euler(0,58*sweep*Mathf.Sin(1.84f*seconds),0) : Quaternion.identity;
        }

        internal readonly struct Joint
        {
            internal readonly Vector3 Position,Scale;
            internal readonly Quaternion Rotation;
            internal Joint(Vector3 position,Quaternion rotation,Vector3 scale) =>
                (Position,Rotation,Scale)=(position,rotation,scale);
            internal Matrix4x4 Matrix => Matrix4x4.TRS(Position,Rotation,Scale);
            internal void Apply(Transform part)
            {
                part.localScale=Scale;
                part.SetLocalPositionAndRotation(Position,Rotation);
            }
        }

        internal readonly struct Geometry
        {
            internal readonly bool Paddle;
            private readonly Vector3 joint;
            private readonly float pitch,closed;
            internal readonly float Open;

            internal Geometry(bool paddle,Vector3 bearing,RidgeWalkerFit fit,float socketY)
            {
                Paddle=paddle;
                joint=paddle ? bearing : Heel;
                (pitch,closed,Open)=Stops(paddle,joint,fit,socketY);
            }

            internal void Pose(float raise,Quaternion yaw,out Joint arm,out Joint lens)
            {
                // Lift clear of the rails before opening. Bring the lens
                // home and retract before settling on the reverse stroke.
                float stroke=Mathf.SmoothStep(0,1,raise);
                float extension=Mathf.SmoothStep(0,1,2*raise-1);
                var fold=Quaternion.Euler(Mathf.Lerp(pitch,0,stroke),0,0);
                var scale=new Vector3(1,Mathf.Lerp(closed,Open,extension),1);
                var turn=Paddle ? yaw*fold : fold;
                arm=new Joint(joint-turn*Vector3.Scale(joint,scale),turn,scale);
                if (Paddle) { lens=arm; return; }
                // Only the fan traverses. Its hub stays on the upper journal.
                Vector3 pivot=joint+fold*Vector3.Scale(Hub-joint,scale);
                var face=yaw*fold;
                var foil=Vector3.one*Mathf.Lerp(1,OpenFan,extension);
                lens=new Joint(pivot-face*Vector3.Scale(Hub,foil),face,foil);
            }

            internal void Glass(bool right,out Vector3 centre,out Vector3 normal,out Vector3 up)
            {
                var rake=Paddle ? Quaternion.Euler(-12,0,0) : Quaternion.Euler(-16,-20,0);
                centre=Paddle ? Vector3.up*.061f+rake*new Vector3(right ? .309f : -.309f,.36f,.0345f)
                    : Hub+rake*new Vector3(0,.307f,.040f);
                normal=rake*Vector3.forward;
                up=rake*Vector3.up;
            }

            internal UnityEngine.Pose Socket(bool right,in Matrix4x4 lens)
            {
                Glass(right,out var centre,out var normal,out var up);
                var front=lens.inverse.transpose.MultiplyVector(normal);
                return new UnityEngine.Pose(lens.MultiplyPoint3x4(centre),
                    Quaternion.LookRotation(front,lens.MultiplyVector(up)));
            }
        }

        internal UnityEngine.Pose Socket(bool right)
        {
            // The inverse transpose carries the lit face normal through
            // the nonuniform telescoping arm halfway through deployment.
            Shape.Glass(right,out var centre,out var normal,out var up);
            var front=Lens.worldToLocalMatrix.transpose.MultiplyVector(normal);
            return new UnityEngine.Pose(Lens.TransformPoint(centre),
                Quaternion.LookRotation(front,Lens.TransformVector(up)));
        }

        internal void Pose(float raise,Quaternion yaw)
        {
            Shape.Pose(raise,yaw,out var link,out var lens);
            link.Apply(arm);
            if (!Shape.Paddle) lens.Apply(Lens);
        }
    }
}
