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
        private readonly Vector3 joint;
        private readonly float closed, open, pitch;

        internal RidgeScoutRig(Transform instrument,Vector3 bearing,RidgeWalkerFit fit,float socketY,
            RidgeRigParts? fan)
        {
            bool paddle = fan==null;
            joint = paddle ? bearing : Heel;
            (pitch,closed,open) = Stops(paddle,joint,fit,socketY);
            if (paddle) arm = Lens = instrument;
            else
            {
                arm = RidgeRigParts.Link(instrument,"Fan elbow");
                Lens = RidgeRigParts.Link(instrument,"Gold sight");
                // A long elbow would stretch its bottom axle through the
                // clip plane. Keep those two native drums in the fixed seat
                // when the extended radius consumes the journal clearance.
                bool pin = (Heel.y-.024153f)*open > Heel.y-.002f;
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

        internal UnityEngine.Pose Socket(bool right)
        {
            // Native glass front centres, including the authored rake.
            // The inverse transpose carries a lit face normal through the
            // telescoping arm even halfway through a deployment.
            bool paddle = Lens==arm;
            var rake = paddle ? Quaternion.Euler(-12,0,0) : Quaternion.Euler(-16,-20,0);
            var centre = paddle ? Vector3.up*.061f + rake*new Vector3(right ? .309f : -.309f,.36f,.0345f)
                : Hub + rake*new Vector3(0,.307f,.040f);
            Vector3 front = Lens.worldToLocalMatrix.transpose.MultiplyVector(rake*Vector3.forward);
            var up = Lens.TransformVector(rake*Vector3.up);
            return new UnityEngine.Pose(Lens.TransformPoint(centre),Quaternion.LookRotation(front,up));
        }

        internal void Pose(float raise,Quaternion yaw)
        {
            float stroke = Mathf.SmoothStep(0,1,raise);
            // First lift the face away from the rear rails. On the reverse
            // stroke bring the lens home and retract before settling.
            float extension = Mathf.SmoothStep(0,1,2*raise-1);
            var fold = Quaternion.Euler(Mathf.Lerp(pitch,0,stroke),0,0);
            var scale = new Vector3(1,Mathf.Lerp(closed,open,extension),1);
            arm.localScale = scale;
            if (Lens==arm)
            {
                // The native bearing sits behind the deck centreline.
                // Keep it fixed even during the outboard sweep.
                var turn = yaw*fold;
                arm.SetLocalPositionAndRotation(joint-turn*Vector3.Scale(joint,scale),turn);
                return;
            }
            // Only the fan traverses. Its hub stays on the upper journal.
            arm.SetLocalPositionAndRotation(joint-fold*Vector3.Scale(joint,scale),fold);
            Vector3 pivot = joint + fold*Vector3.Scale(Hub-joint,scale);
            var face = yaw*fold;
            Lens.localScale = Vector3.one*Mathf.Lerp(1,OpenFan,extension);
            Lens.SetLocalPositionAndRotation(pivot-face*Vector3.Scale(Hub,Lens.localScale),face);
        }
    }
}
