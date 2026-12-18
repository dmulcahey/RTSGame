#nullable enable
using UnityEngine;

namespace Crossing
{
    internal sealed partial class WalkerMesh
    {
        private void BuildTerminalSeat()
        {
            BuildBearing();
            // CU-P01 film sole centre is 12 mm aft of the terminal origin.
            // A fixed adapter replaces the scanning joint. Outboard retainers
            // flank the brass foot, leaving the booking tray free to extend.
            Vector3 centre = WalkerFactory.AprilSeat - Vector3.forward * .012f;
            Drum(centre - .055f * Vector3.up, .136f, .021f, Fastener, Upright, 28, .003f);
            Panel(centre - .035f * Vector3.up, new Vector3(.373f, .223f, .023f), Carbon, .029f, Upright);
            Panel(centre - .016f * Vector3.up, new Vector3(.416f, .248f, .019f), Shell, .026f, Upright);
            Panel(centre - .0035f * Vector3.up, new Vector3(.342f, .203f, .007f), Seal, .015f, Upright);
            for (int side = -1; side <= 1; side += 2)
            {
                Vector3 clamp = centre + new Vector3(side * .183f, .005f, 0);
                Panel(clamp, new Vector3(.034f, .204f, .024f), Alloy, .009f, Upright);
                Panel(clamp + Vector3.up * .014f, new Vector3(.029f, .099f, .005f), Stripe, .006f, Upright);
                for (int end = -1; end <= 1; end += 2)
                {
                    Vector3 bolt = clamp + new Vector3(0, .012f, end * .077f);
                    Drum(bolt, .012f, .003f, Copper, Upright, 16);
                    Socket(bolt + Vector3.up * .003f, Upright, .009f);
                }
            }
        }

        private void BuildBearing()
        {
            // The head rides a rotating bearing. Keep air visible between the deck
            // and the underside of the optical bench when seen from the side.
            Vector3 bearing = new Vector3(0, .945f, .307f);
            Drum(bearing, .163f, .047f, Carbon, Upright, 28, .006f);
            Drum(bearing + .029f * Vector3.up, .135f, .026f, Alloy, Upright, 28, .003f);
            for (int band = 0; band < 4; band++)
                Drum(bearing + (.046f + band * .012f) * Vector3.up, .118f + (band % 2) * .006f,
                    .012f, Seal, Upright, 20);
        }

        private void BuildSensorPod()
        {
            BuildBearing();
            Vector3 bearing = new Vector3(0, .945f, .307f);
            Bind(Joint.Head);
            Drum(bearing + .091f * Vector3.up, .135f, .019f, Fastener, Upright, 24, .003f);
            Panel(new Vector3(0, 1.05f, .354f), new Vector3(.352f, .057f, .292f), Carbon, .026f);
            Panel(new Vector3(0, 1.118f, .366f), new Vector3(.442f, .177f, .355f), Carbon, .039f, null, 4);
            // A sealed casting with a forward overhang, removable lid and black
            // optical bench. The hood projects beyond the camera's front element.
            Panel(new Vector3(0, 1.127f, .359f), new Vector3(.458f, .173f, .314f), Shell, .034f, null, 4);
            Panel(new Vector3(0, 1.122f, .517f), new Vector3(.451f, .18f, .068f), Seal, .029f);
            Panel(new Vector3(0, 1.122f, .543f), new Vector3(.444f, .171f, .043f), Fastener, .022f);
            Panel(new Vector3(0, 1.122f, .565f), new Vector3(.43f, .156f, .015f), Carbon, .017f);
            // Form the overhang in plan view. Its swept corners leave the
            // outer fasteners and rotating side bearing visible in silhouette.
            Panel(new Vector3(0, 1.196f, .427f), new Vector3(.487f, .441f, .024f),
                Seal, .082f, Upright, 4);
            Panel(new Vector3(0, 1.222f, .417f), new Vector3(.509f, .468f, .052f),
                Shell, .089f, Upright, 5);
            Panel(new Vector3(.044f, 1.249f, .362f), new Vector3(.269f, .23f, .014f),
                Carbon, .032f, Upright);
            Panel(new Vector3(.044f, 1.256f, .362f), new Vector3(.246f, .216f, .009f),
                Ceramic, .024f, Upright);
            Panel(new Vector3(-.151f, 1.247f, .401f), new Vector3(.054f, .373f, .01f),
                Carbon, .024f, Upright);
            for (int rib = 0; rib < 6; rib++)
                Panel(new Vector3(.044f, 1.262f, .293f + .026f * rib),
                    new Vector3(.168f, .007f, .013f), Carbon);
            // A narrow recessed trim band beneath the sun hood.
            Panel(new Vector3(0, 1.206f, .648f), new Vector3(.298f, .009f, .009f), Fastener);

            // The visible survey lens and smaller thermal port share the same
            // construction but have independent hoods and differently sized pupils.
            Optic(new Vector3(.085f, 1.12f, .572f), .075f, 40);
            Optic(new Vector3(-.144f, 1.09f, .572f), .033f, 22);
            Panel(new Vector3(-.093f, 1.155f, .583f), new Vector3(.19f, .056f, .031f), Seal, .01f);
            Panel(new Vector3(-.093f, 1.155f, .598f), new Vector3(.178f, .044f, .008f), Glass, .005f);
            // A short index light and three status indicators, not a luminous face.
            Panel(new Vector3(-.143f, 1.155f, .603f), new Vector3(.036f, .004f, .002f), Aqua);
            Panel(new Vector3(-.058f, 1.092f, .578f), new Vector3(.067f, .041f, .021f), Seal, .007f);
            for (int sensor = 0; sensor < 3; sensor++)
                Drum(new Vector3(-.077f + sensor * .019f, 1.092f, .591f), .005f, .007f,
                    sensor == 0 ? Aqua : Glass, null, 10);
            for (int side = -1; side <= 1; side += 2)
            {
                for (int vertical = -1; vertical <= 1; vertical += 2)
                {
                    Socket(new Vector3(.199f * side, 1.122f + .059f * vertical, .573f), Quaternion.identity, .007f);
                    Socket(new Vector3(.205f * side, 1.248f, .416f + .145f * vertical), Upright, .008f);
                }
                var axis = new Vector3(side, 0, 0);
                var front = Outboard(side);
                var pivot = new Vector3(.227f * side, 1.116f, .318f);
                Bezel(pivot, front, .067f, .052f, .027f, Alloy, 24);
                Drum(pivot + axis * .013f, .052f, .016f, Seal, front, 24, .004f);
                Drum(pivot + axis * .022f, .039f, .01f, Ceramic, front, 18, .003f);
                Socket(pivot + axis * .027f, front, .013f);
                Panel(new Vector3(.229f * side, 1.123f, .451f), new Vector3(.128f, .099f, .016f),
                    Carbon, .013f, front);
                Mark(new Vector3(.238f * side, 1.124f, .451f), -.055f * side * Vector3.forward,
                    .036f * Vector3.up, Identification);
                // Guard wraps around the side window with an air gap to the sunshade.
                Tube(new Vector3(.218f * side, 1.059f, .399f), new Vector3(.271f * side, 1.039f, .433f),
                    new Vector3(.269f * side, 1.036f, .606f), new Vector3(.197f * side, 1.045f, .589f),
                    .009f, Alloy);
                Rod(new Vector3(.197f * side, 1.045f, .589f), new Vector3(.169f * side, 1.049f, .537f),
                    .011f, Carbon);
                Tube(new Vector3(.123f * side, 1.113f, .198f), new Vector3(.102f * side, 1.106f, .094f),
                    new Vector3(.171f * side, 1.048f, .129f), new Vector3(.134f * side, 1.034f, .231f),
                    .012f, Loom);
            }
            Panel(new Vector3(0, 1.132f, .201f), new Vector3(.168f, .074f, .023f), Seal, .016f);
            for (int channel = -2; channel <= 2; channel++)
                Panel(new Vector3(.026f * channel, 1.132f, .188f),
                    new Vector3(.012f, .056f, .008f), Alloy);
        }

        private void Optic(Vector3 center, float radius, int facets)
        {
            Quaternion front = Quaternion.identity;
            Bezel(center, front, radius, radius * .78f, radius * .666f, Seal, facets);
            Bezel(center + Vector3.forward * (.497f * radius), front, radius * 1.008f,
                radius * .878f, radius * .141f, Alloy, facets);
            Bezel(center + Vector3.forward * (.633f * radius), front, radius * .911f,
                radius * .713f, radius * .094f, Carbon, facets);
            Bezel(center, front, radius * .782f, radius * .696f, .329f * radius, Alloy, facets);
            Bezel(center + Vector3.forward * (.327f * radius), front,
                radius * .777f, radius * .675f, .083f * radius, OpticalMount, facets);
            Drum(center + Vector3.forward * (.114f * radius), .721f * radius, .224f * radius, Seal, null, facets);
            // A spherical glass crown, deep in the shroud. The normal field follows
            // its physical curvature, including reflections at grazing angles.
            Vector3 origin = center + radius * .326f * Vector3.forward;
            float aperture = .68f * radius;
            const float edgeSine = .552f;
            float focalRadius = aperture / edgeSine;
            float rimCosine = Mathf.Sqrt(1 - edgeSine * edgeSine);
            int pole = Vertex(origin + Vector3.forward * (focalRadius * (1 - rimCosine)),
                Vector3.forward, Lens);
            const int layers = 5;
            int first = positions.Count;
            for (int i = 0; i < facets; i++)
            {
                float angle = 2 * Mathf.PI * i / facets;
                var radial = new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0);
                for (int k = layers; k > 0; k--)
                {
                    float t = (float)k / layers;
                    float sine = t * edgeSine;
                    float cosine = Mathf.Sqrt(1 - sine * sine);
                    var n = sine * radial + cosine * Vector3.forward;
                    Vector3 p = origin + focalRadius * (n - rimCosine * Vector3.forward);
                    Vertex(p, n, Lens, 0, radial.x * t, radial.y * t);
                }
                Triangle(pole, first + (i + 1) * layers - 1, first + ((i + 1) % facets + 1) * layers - 1);
            }
            ConnectRings(first, facets, layers);
        }
    }
}
