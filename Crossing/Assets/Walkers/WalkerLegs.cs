#nullable enable
using UnityEngine;

namespace Crossing
{
    internal sealed partial class WalkerMesh
    {
        private void BuildLeg(int side, int fore,
            System.Action<Vector3, int, int>? fairing = null, Finish? skin = null)
        {
            // Rest joint centres match the analytic two-link rig in WalkerPose.hlsl.
            var hip = new Vector3(.395f * side, .737f, .329f * fore);
            var knee = new Vector3(.395f * side, .425f, .548f * fore);
            var ankle = new Vector3(.395f * side, .089f, .382f * fore);
            var outward = new Vector3(side, 0, 0);
            var upper = Quaternion.LookRotation(knee - hip, Vector3.up);
            var lower = Quaternion.LookRotation(ankle - knee, Vector3.up);
            bool close = lod == 0;
            Quaternion front = Outboard(side);

            Bind(Joint.Chassis);
            if (fairing != null)
            {
                // The Ridge transfer replaces only the fixed guard and the
                // removable link covers. All bearings and contacts follow this rig.
                fairing(hip, side, fore);
                if (close) BuildSuspension(knee, side, fore);
            }
            else if (close)
            {
                BuildMudguard(hip, side, fore);
                BuildSuspension(knee, side, fore);
            }
            else
            {
                Casting(hip + new Vector3(0, .12f, 0), new Vector3(.219f, .361f, .11f),
                    Shell, Upright, .48f);
                Panel(hip + new Vector3(0, .178f, 0), new Vector3(.207f, .019f, .11f), Stripe);
            }

            Bind(Joint.Upper, fore, side);
            Vector3 sleeve = Vector3.Lerp(hip, knee, .573f) + outward * .022f;
            if (close)
            {
                Panel((hip + knee) * .5f, new Vector3(.134f, .126f, .371f), Carbon, .023f, upper);
                Panel(sleeve, new Vector3(.126f, .153f, .194f), Seal, .026f, upper);
                Panel(sleeve + outward * .015f, new Vector3(.124f, .145f, .176f), Ceramic, .022f, upper);
                Panel(sleeve + outward * .033f, new Vector3(.094f, .124f, .157f), skin ?? Shell, .016f, upper);
                Vector3 right = (knee - hip).normalized * -side;
                Vector3 up = Vector3.Cross(outward, right);
                Mark(sleeve + outward * .0815f, right * .056f, up * .019f, Caution);
                for (int end = -1; end <= 1; end += 2)
                    Socket(sleeve + outward * .081f + up * (.042f * end), front, .006f);
                BuildHub(hip, side, fore);
            }
            else
            {
                Casting((hip + knee) * .5f, new Vector3(.139f, .139f, .372f), Carbon, upper);
                Casting(sleeve, new Vector3(.157f, .147f, .192f), skin ?? Shell, upper);
                Drum(hip, .121f, .196f, Carbon, Across, 9);
                Drum(hip + outward * .095f, .079f, .027f, Alloy, Across, 7);
            }

            Bind(Joint.Lower, fore, side);
            Vector3 shin = Vector3.Lerp(knee, ankle, .391f) + outward * .021f;
            if (close)
            {
                Panel((knee + ankle) * .5f, new Vector3(.084f, .069f, .361f), Alloy, .018f, lower);
                Panel(shin, new Vector3(.103f, .113f, .191f), Seal, .016f, lower);
                Panel(shin + outward * .006f, new Vector3(.102f, .114f, .163f), skin ?? Carbon, .015f, lower);
                Panel(shin + outward * .014f, new Vector3(.093f, .11f, .091f), Stripe, .009f, lower);
                Drum(knee, .088f, .158f, Carbon, Across, 18, .004f);
                Drum(knee - outward * .077f, .058f, .018f, Alloy, front, 12);
                Socket(knee - outward * .087f, Outboard(-side), .026f);
                Bezel(knee + outward * .076f, front, .078f, .057f, .018f, Alloy, 16);
                Drum(knee + outward * .083f, .058f, .01f, Tire, front, 16);
                Socket(knee + outward * .088f, front, .024f);
                var feed = new Vector3(-.012f * side, -.023f, .055f * fore);
                Tube(knee + feed, knee + feed + new Vector3(.011f * side, -.062f, .041f * fore),
                    ankle + feed + new Vector3(0, .115f, .049f * fore), ankle + feed, .012f, Loom);
                Rod(ankle + feed, ankle, .021f, Fastener);
                for (int gasket = 0; gasket < 4; gasket++)
                {
                    var cuff = Vector3.Lerp(knee, ankle, .665f + .046f * gasket);
                    Panel(cuff, new Vector3(.111f, .103f, .014f), gasket == 0 ? Alloy : Seal, .006f, lower, 1);
                }
            }
            else
            {
                Panel((knee + ankle) * .5f, new Vector3(.098f, .104f, .355f), Carbon, 0, lower);
                Casting(shin, new Vector3(.126f, .114f, .126f), Stripe, lower);
                Drum(knee, .091f, .166f, Alloy, Across, 7);
            }

            Bind(Joint.Foot, fore, side);
            var sole = ankle + new Vector3(0, -.057f, .011f);
            if (!close)
            {
                Casting(sole + .016f * Vector3.up, new Vector3(.176f, .096f, .232f), Tire);
                return;
            }

            // The pad is wider than the ankle swivel. Both heel and toe tread
            // blocks have a flat contact surface at ground level.
            Panel(sole + .006f * Vector3.up, new Vector3(.167f, .048f, .228f), Tire, .012f);
            Panel(ankle - .022f * Vector3.up, new Vector3(.152f, .049f, .211f), Carbon, .016f);
            Drum(ankle, .051f, .148f, Fastener, Across, 14, .005f);
            Bezel(ankle + outward * .073f, front, .042f, .027f, .015f, Carbon, 12);
            Socket(ankle + outward * .078f, front, .017f);
            Panel(sole + new Vector3(0, .059f, .071f), new Vector3(.146f, .042f, .067f), Alloy, .011f);
            for (int lug = 0; lug < 5; lug++)
            {
                var pad = sole + new Vector3(0, -.019f, lug * .047f - .094f);
                Panel(pad, new Vector3(.178f, .026f, .036f), Seal, .005f, null, 1);
            }
        }

        private void BuildMudguard(Vector3 hip, int side, int fore)
        {
            Vector3 outward = side * Vector3.right;
            Quaternion face = Outboard(side);
            Drum(hip - outward * .094f, .116f, .128f, Tire, Across, 16, .009f);
            Drum(hip - outward * .055f, .142f, .045f, Alloy, Across, 16, .004f);
            Vector3 guard = hip + new Vector3(0, .143f, -.01f * fore);
            Panel(guard - Vector3.up * .042f, new Vector3(.211f, .358f, .079f), Seal, .039f, Upright);
            Panel(guard + Vector3.up * .006f, new Vector3(.219f, .368f, .093f), Shell, .049f, Upright, 4);
            Panel(guard + Vector3.up * .051f, new Vector3(.162f, .114f, .009f), Stripe, .024f, Upright);
            for (int end = -1; end <= 1; end += 2)
            {
                var anchor = guard + new Vector3(.074f * side, .052f, .142f * end);
                Socket(anchor, Upright, .009f);
                Panel(guard + new Vector3(.109f * side, .006f, end * .131f),
                    new Vector3(.015f, .082f, .031f), Fastener, .005f);
                Socket(guard + new Vector3(.117f * side, .006f, end * .131f), face, .008f);
            }
            // Inset a short retroreflective strip between the retaining clips.
            Panel(guard + new Vector3(.109f * side, .012f, 0), new Vector3(.161f, .034f, .008f),
                Carbon, .004f, face, 1);
            Panel(guard + new Vector3(.113f * side, .012f, 0), new Vector3(.137f, .017f, .004f),
                fore == 1 ? Shell : Stripe, 0, face);
            var housing = guard + .184f * fore * Vector3.forward;
            Panel(housing, new Vector3(.119f, .043f, .019f), Fastener, .017f);
            Panel(housing + .009f * fore * Vector3.forward, new Vector3(.111f, .032f, .015f), Seal, .013f);
            Panel(housing + .017f * fore * Vector3.forward, new Vector3(.071f, .009f, .006f),
                fore == 1 ? Ice : Marker);
        }

        private void BuildHub(Vector3 hip, int side, int fore)
        {
            Vector3 outward = side * Vector3.right;
            Quaternion face = Outboard(side);
            Drum(hip, .121f, .155f, Carbon, Across, 20, .009f);
            Bezel(hip + outward * .074f, face, .114f, .084f, .024f, Fastener, 22);
            Drum(hip + outward * .084f, .085f, .017f, Seal, face, 20);
            Drum(hip + outward * .097f, .069f, .022f, Ceramic, face, 20, .005f);
            Bezel(hip + outward * .108f, face, .041f, .027f, .007f, Carbon, 12);
            Socket(hip + outward * .109f, face, .023f);
            for (int bolt = 0; bolt < 6; bolt++)
            {
                float angle = bolt * Mathf.PI / 3;
                var position = hip + outward * .099f +
                    new Vector3(0, Mathf.Cos(angle) * .099f, Mathf.Sin(angle) * .099f);
                Socket(position, face, .009f);
            }
            // Cable loop terminates at the moving bearing cover.
            Tube(hip + new Vector3(.057f * side, -.039f, .022f * fore),
                hip + new Vector3(.103f * side, -.145f, -.105f * fore),
                hip + new Vector3(.042f * side, -.168f, -.043f * fore),
                hip + new Vector3(.007f * side, -.193f, .123f * fore), .009f, Loom);
        }

        private void BuildSuspension(Vector3 knee, int side, int fore)
        {
            // This offset shock spans the chassis and knee. Its two halves are
            // independently oriented in the vertex shader as the linkage flexes.
            Vector3 fixedEnd = new Vector3(.357f * side, .722f, .145f * fore);
            Vector3 movingEnd = knee - .038f * side * Vector3.right;
            Vector3 axis = (movingEnd - fixedEnd).normalized;
            Drum(fixedEnd, .041f, .129f, Fastener, Across, 12);
            Socket(fixedEnd + side * .065f * Vector3.right, Outboard(side), .019f);
            Bind(Joint.Barrel, fore, side);
            Rod(fixedEnd, fixedEnd + .302f * axis, .029f, Fastener, 12);
            Rod(fixedEnd + .058f * axis, fixedEnd + .226f * axis, .033f, Carbon, 12);
            Rod(fixedEnd + .265f * axis, fixedEnd + .292f * axis, .034f, Copper);
            Rod(fixedEnd + .292f * axis, fixedEnd + .309f * axis, .023f, Seal);
            Bind(Joint.Plunger, fore, side);
            Rod(movingEnd, movingEnd - .295f * axis, .017f, Piston, 12);
            Rod(movingEnd, movingEnd - .081f * axis, .022f, Fastener, 12);
        }

        // Only 24 triangles at strategic distance. Four open-sided feet maintain
        // daylight beneath the shell instead of turning the unit into a solid block.
        private void MakeDistantSilhouette()
        {
            for (int i = 0; i < 4; i++)
            {
                int side = i == 0 || i == 3 ? 1 : -1;
                int fore = i < 2 ? -1 : 1;
                Vertex(new Vector3(.414f * side, .65f, .537f * fore),
                    new Vector3(side, 0, fore).normalized, Carbon);
                Vertex(new Vector3(.353f * side, fore == 1 ? 1.233f : 1.064f, .589f * fore),
                    Vector3.up, fore == 1 ? Shell : Stripe);
            }
            Quad(1, 3, 5, 7);
            Quad(6, 4, 2, 0);
            for (int i = 0; i < 4; i++)
            {
                int current = i * 2;
                int next = (current + 2) % 8;
                Quad(current, next, next + 1, current + 1);
                int side = i == 0 || i == 3 ? 1 : -1;
                int fore = i < 2 ? -1 : 1;
                int start = Vertex(new Vector3(.508f * side, .863f, .548f * fore),
                    Vector3.up, Shell);
                Vertex(new Vector3(.247f * side, .716f, .439f * fore), Vector3.forward * fore, Carbon);
                Vertex(new Vector3(.463f * side, .716f, .193f * fore), Vector3.right * side, Carbon);
                Vertex(new Vector3(.392f * side, 0, .421f * fore), Vector3.right * side, Alloy);
                int second = start + (side == fore ? 1 : 2);
                int third = start + (side == fore ? 2 : 1);
                Triangle(start, second, start + 3);
                Triangle(second, third, start + 3);
                Triangle(third, start, start + 3);
            }
        }
    }
}
