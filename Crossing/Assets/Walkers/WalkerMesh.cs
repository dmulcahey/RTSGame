#nullable enable
using UnityEngine;

namespace Crossing
{
    internal sealed partial class WalkerMesh
    {
        public Mesh Build(bool carrier = false)
        {
            if (lod == 2)
            {
                MakeDistantSilhouette();
                return FinishMesh();
            }

            if (lod == 0)
            {
                BuildDeck();
                BuildWinch();
                if (carrier) BuildTerminalSeat();
                else BuildSensorPod();
            }
            else
            {
                BuildTacticalHull();
            }

            for (int side = -1; side <= 1; side += 2)
            {
                BuildLeg(side, 1);
                BuildLeg(side, -1);
            }
            return FinishMesh();
        }

        private void BuildDeck()
        {
            // Longitudinal load frame. Separate skins sit proud of the dark gaskets.
            Panel(new Vector3(0, .636f, -.023f), new Vector3(.445f, .124f, .941f), Carbon, .033f);
            Panel(new Vector3(0, .738f, -.012f), new Vector3(.566f, .203f, 1.018f), Seal, .039f);
            Panel(new Vector3(0, .803f, -.012f), new Vector3(.591f, .171f, .988f), Fastener, .037f);
            Panel(new Vector3(0, .87f, -.013f), new Vector3(.625f, .102f, .973f), Shell, .032f);
            Panel(new Vector3(0, .931f, -.069f), new Vector3(.527f, .047f, .727f), Carbon, .018f);
            Panel(new Vector3(0, .934f, .235f), new Vector3(.467f, .034f, .36f), Seal, .011f);
            Panel(new Vector3(0, .98f, -.152f), new Vector3(.432f, .119f, .454f), Seal, .027f);
            Panel(new Vector3(0, .992f, -.152f), new Vector3(.418f, .118f, .428f), Shell, .023f);
            Panel(new Vector3(0, 1.048f, -.152f), new Vector3(.187f, .014f, .422f), Stripe, .006f);
            // Folded extraction handles with ribbed grips and retaining collars.
            for (int side = -1; side <= 1; side += 2)
            {
                BuildServiceBay(side);
                var start = new Vector3(.251f * side, .925f, -.453f);
                var end = new Vector3(.251f * side, .925f, .055f);
                var raised = .212f * Vector3.up;
                Tube(start, start + raised, end + raised, end, .0135f, Alloy, 13);
                Drum(start + Vector3.up * .078f, .022f, .104f, Carbon, Upright);
                Drum(end + Vector3.up * .024f, .024f, .054f, Carbon, Upright);
                var strap = new Vector3(.154f * side, 1.044f, -.152f);
                Panel(strap, new Vector3(.046f, .029f, .439f), Carbon, .011f);
                Panel(strap + .021f * Vector3.up, new Vector3(.078f, .022f, .082f), Alloy, .01f);
                Panel(strap + .032f * Vector3.up, new Vector3(.056f, .01f, .049f), Seal, .004f);
                for (int stroke = 0; stroke < 2; stroke++)
                    Panel(new Vector3(.029f * side, 1.056f, -.048f - stroke * .055f),
                        new Vector3(.019f, .004f, .078f), Ceramic, 0, Quaternion.Euler(0, -49 * side, 0));
            }
            Mark(new Vector3(0, 1.056f, -.252f), .076f * Vector3.right, .058f * Vector3.back, Identification);
            BuildIntake();
        }

        private void BuildServiceBay(int side)
        {
            Quaternion front = Outboard(side);
            Vector3 axis = side * Vector3.right;
            Vector3 plate = new Vector3(.314f * side, .772f, -.009f);
            Panel(plate - .037f * axis, new Vector3(.327f, .241f, .079f), Seal, .024f, front);
            Panel(plate + .005f * axis, new Vector3(.306f, .224f, .026f), Ceramic, .016f, front);
            Panel(plate + .021f * axis, new Vector3(.284f, .149f, .022f), Carbon, .016f, front);
            Panel(plate + .031f * axis, new Vector3(.244f, .124f, .013f), Seal, .008f, front);
            for (int rib = 0; rib < 8; rib++)
            {
                var slat = plate + .043f * axis + (.029f * rib - .102f) * Vector3.forward;
                Panel(slat, new Vector3(.021f, .102f, .012f), Alloy, 0, Quaternion.Euler(0, side * 26, 0));
            }
            for (int end = -1; end <= 1; end += 2)
                Socket(plate + .02f * axis + new Vector3(0, .086f, end * .119f), front, .009f);
            Mark(plate + .019f * axis + .089f * Vector3.up, -.079f * side * Vector3.forward,
                .011f * Vector3.up, Caution);
            Vector3 entry = plate + .059f * Vector3.down;
            Tube(entry + .08f * Vector3.back, entry + axis * .058f + new Vector3(0, -.181f, -.229f),
                entry + axis * .058f + new Vector3(0, -.181f, .211f),
                entry + .098f * Vector3.forward, .012f, Loom, 12);
            for (int end = -1; end <= 1; end += 2)
            {
                Drum(plate + new Vector3(0, -.107f, end * .116f), .017f, .049f, Copper, Upright);
                Panel(plate + .012f * axis + new Vector3(0, -.095f, end * .116f),
                    new Vector3(.058f, .034f, .057f), Carbon, .011f);
            }
        }

        private void BuildIntake()
        {
            Panel(new Vector3(0, .747f, .487f), new Vector3(.514f, .223f, .104f), Carbon, .063f);
            Panel(new Vector3(0, .757f, .536f), new Vector3(.464f, .163f, .027f), Alloy, .033f);
            Panel(new Vector3(0, .758f, .551f), new Vector3(.442f, .141f, .018f), Seal, .028f);
            for (int rib = -6; rib <= 6; rib++)
                Panel(new Vector3(.029f * rib, .758f, .563f),
                    new Vector3(.009f, .117f, .017f), Fastener, 0, Quaternion.Euler(0, 19, 0));
            for (int slat = 0; slat < 4; slat++)
                Panel(new Vector3(0, .713f + .03f * slat, .575f),
                    new Vector3(.398f, .009f, .02f), Carbon, 0, Quaternion.Euler(-26, 0, 0));
            Panel(new Vector3(0, .874f, .493f), new Vector3(.559f, .098f, .097f), Shell, .029f);
            Mark(new Vector3(0, .874f, .543f), .103f * Vector3.right, .031f * Vector3.up, Identification);
            for (int side = -1; side <= 1; side += 2)
            {
                Panel(new Vector3(.193f * side, .879f, .547f), new Vector3(.116f, .041f, .022f),
                    Seal, .01f);
                for (int diode = -1; diode <= 1; diode++)
                    Panel(new Vector3(.193f * side + diode * .028f, .879f, .559f),
                        new Vector3(.023f, .015f, .006f), diode == 0 ? Ice : Glass);
                var tow = new Vector3(.204f * side, .637f, .51f);
                Panel(tow, new Vector3(.071f, .099f, .085f), Stripe, .01f);
                Bezel(tow + new Vector3(-.026f, 0, .049f), Across, .046f, .026f, .052f, Stripe, 16);
                Rod(tow + .015f * Vector3.up, tow + new Vector3(-.063f * side, -.057f, -.183f),
                    .021f, Alloy);
                Socket(new Vector3(.259f * side, .88f, .542f), Quaternion.identity, .007f);
            }
        }

        private void BuildWinch()
        {
            // Horizontal cable drum and guarded fairlead. A single helix replaces
            // stacked discs so the cable can be followed around the spool.
            Panel(new Vector3(0, .87f, -.478f), new Vector3(.526f, .296f, .199f), Carbon, .029f);
            Drum(new Vector3(0, .838f, -.547f), .078f, .347f, Alloy, Across, 22, .006f);
            for (int coil = -7; coil <= 7; coil++)
            {
                float x = .017f * coil;
                Tube(new Vector3(x, .921f, -.55f), new Vector3(x + .002f, .921f, -.659f),
                    new Vector3(x + .006f, .755f, -.659f), new Vector3(x + .0085f, .755f, -.55f),
                    .0086f, Fastener, 8, 6);
                Tube(new Vector3(x + .0085f, .755f, -.55f), new Vector3(x + .01f, .755f, -.441f),
                    new Vector3(x + .016f, .921f, -.441f), new Vector3(x + .017f, .921f, -.55f),
                    .0086f, Fastener, 6, 6);
            }
            Panel(new Vector3(0, .927f, -.567f), new Vector3(.396f, .04f, .157f), Fastener, .012f);
            Panel(new Vector3(0, .982f, -.502f), new Vector3(.593f, .091f, .268f), Shell, .021f);
            Panel(new Vector3(0, .987f, -.627f), new Vector3(.477f, .046f, .03f), Seal, .009f);
            Panel(new Vector3(0, .716f, -.544f), new Vector3(.48f, .081f, .123f), Carbon, .018f);
            Drum(new Vector3(0, .727f, -.609f), .017f, .32f, Piston, Across);
            Mark(new Vector3(0, .987f, -.643f), .105f * Vector3.left, .013f * Vector3.up, Caution);
            for (int side = -1; side <= 1; side += 2)
            {
                Drum(new Vector3(.139f * side, .838f, -.547f), .095f, .019f, Fastener, Across, 18, .003f);
                Panel(new Vector3(.214f * side, .838f, -.541f), new Vector3(.114f, .251f, .193f),
                    Stripe, .016f);
                Panel(new Vector3(.214f * side, .835f, -.634f), new Vector3(.073f, .165f, .031f), Carbon, .012f);
                for (int bolt = -1; bolt <= 1; bolt += 2)
                    Socket(new Vector3(.214f * side, .835f + bolt * .052f, -.65f),
                        Quaternion.AngleAxis(180, Vector3.up), .012f);
                Panel(new Vector3(.186f * side, .987f, -.645f), new Vector3(.071f, .021f, .012f), Marker, .006f);
                Panel(new Vector3(.157f * side, 1.029f, -.49f), new Vector3(.082f, .021f, .198f), Stripe, .007f);
            }
            Drum(new Vector3(-.214f, 1.064f, -.427f), .029f, .081f, Carbon, Upright);
            Drum(new Vector3(-.214f, 1.179f, -.427f), .005f, .172f, Fastener, Upright, 8);
            Drum(new Vector3(-.214f, 1.254f, -.427f), .009f, .029f, Seal, Upright);
            Drum(new Vector3(.15f, 1.067f, -.537f), .044f, .071f, Carbon, Upright, 16);
            Drum(new Vector3(.15f, 1.115f, -.537f), .039f, .032f, Marker, Upright, 16, .007f);
        }

        private void BuildTacticalHull()
        {
            Casting(new Vector3(0, .742f, -.023f), new Vector3(.581f, .274f, 1.095f), Carbon);
            Casting(new Vector3(0, .86f, -.033f), new Vector3(.618f, .13f, .993f), Shell);
            Casting(new Vector3(0, .903f, -.499f), new Vector3(.54f, .252f, .254f), Stripe);
            Casting(new Vector3(0, .763f, .534f), new Vector3(.422f, .132f, .055f), Seal);
            Casting(new Vector3(0, .99f, -.174f), new Vector3(.468f, .442f, .114f), Shell, Upright, .34f);
            for (int side = -1; side <= 1; side += 2)
            {
                Panel(new Vector3(.198f * side, .869f, .524f), new Vector3(.094f, .038f, .036f), Carbon);
                Panel(new Vector3(.198f * side, .869f, .546f), new Vector3(.051f, .016f, .009f), Ice);
            }
            Panel(new Vector3(0, 1.04f, -.159f), new Vector3(.196f, .033f, .405f), Stripe);
            Drum(new Vector3(0, .974f, .318f), .143f, .137f, Fastener, Upright, 8);
            Bind(Joint.Head);
            Casting(new Vector3(0, 1.125f, .367f), new Vector3(.459f, .181f, .352f), Shell);
            Casting(new Vector3(0, 1.125f, .534f), new Vector3(.441f, .159f, .078f), Carbon);
            Drum(new Vector3(.085f, 1.12f, .588f), .074f, .083f, Fastener, null, 10);
            Drum(new Vector3(.085f, 1.12f, .631f), .052f, .015f, OpticalMount, null, 8);
            Panel(new Vector3(-.107f, 1.148f, .576f), new Vector3(.113f, .011f, .01f), Aqua);
            Casting(new Vector3(0, 1.222f, .417f), new Vector3(.509f, .468f, .052f), Shell, Upright, .27f);
        }
    }
}
