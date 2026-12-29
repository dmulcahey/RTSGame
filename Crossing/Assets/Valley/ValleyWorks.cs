#nullable enable
using UnityEngine;

namespace Crossing
{
    // Dimensions are in metres. All deck furniture is outside the 9.4 m clear
    // corridor. Anything spanning the main channel belongs to a moving section.
    internal static class ValleyWorks
    {
        private const uint Carbon = 0x212933;
        private const uint Rubber = 0x171d21;
        private const uint Steel = 0x465660;
        private const uint Iron = 0x64707a;
        private const uint Alloy = 0x9ca5a5;
        private const uint Ceramic = 0xd4d7cc;
        private const uint Glass = 0x172f39;
        private const uint GlassEdge = 0x416272;
        private const uint Oxide = 0xbf4c21;
        private const uint Primer = 0x813d26;
        private const uint Safety = 0xea6727;
        private const uint Ochre = 0xc78a45;
        // Alpha 1 identifies dry cast surfaces. Higher values encode emission.
        internal const float PanelWidth = 9.77f;
        private const uint Concrete = 0x0189877f;
        private const uint Pier = 0x01bdbcae;
        private const uint Pale = 0xbdbcae;
        private const uint AmberLamp = 0xfffc8126;
        private const uint PilotLamp = 0xff62edff;
        private const uint SignalRed = 0xffff380f;
        private const uint Window = 0x62ffd690;

        private static Vector3 V(float x, float y, float z) => new Vector3(x, y, z);
        private static Vector3 Y(float y) => new Vector3(0, y, 0);

        // A flush neighbour can put a rail 6.41 m off the original centre.
        // The old headwalls reach 6.735 m and the outboard stays 8.85 m.
        // On a free survey both stays use the existing inboard sockets.
        // Fit the complete tower, brackets and lamps between the traffic
        // edge and kick plate. Fixed spans keep all four positions.
        internal const float PierScale = (RidgeMap.BridgeHalfWidth * .001f - .02f) / 6.735f;
        private static (float scale, float offset) TowerSeat(int rail)
        {
            // Bounds of the inboard jack tower in metres.
            const float near=5.32f, far=7.39f;
            const float road = RidgeLayout.LaneHalfWidth * .001f + .04f;
            const float guard = 4.745f - .04f;
            float scale = (guard - road) / (far - near);
            return (scale, rail * (road - near * scale));
        }

        internal static float WorkLightZ(float original)
        {
            var fit = TowerSeat(-1);
            return original * fit.scale + fit.offset;
        }

        // Only the standalone rescue scene has a second level crossing.
        internal const int RescueStation=26;
        private const float CableSeat=5.83f;
        public static ValleyMesh Foundations(bool ridge, bool free = false)
        {
            var work = new ValleyMesh();
            const int station=RescueStation;
            foreach (int bank in new[] { -1, 1 })
            {
                for (int lane = 0; lane < (ridge ? 1 : 2); lane++)
                {
                    int route = lane * station;
                    var body = work;
                    int start = body.BridgeStart;
                    Headwall(body, bank, route, lane == 0);
                    if (free) body.SeatBridgePart(start, PierScale, 0);
                    foreach (int rail in new[] { -1, 1 })
                    {
                        start = body.BridgeStart;
                        if (lane == 0) JackTower(body, bank, rail, free || ridge && rail > 0);
                        else CableTower(body, bank, rail, station);
                        if (free)
                        {
                            var fit = TowerSeat(rail);
                            body.SeatBridgePart(start, fit.scale, fit.offset);
                        }
                        // The Ridge streets narrow after the first kerbstone.
                        // Rescue keeps its full-width concrete approaches.
                        Margin(body, bank, route, rail, ridge ? 1 : 27);
                    }
                }
                int drain = work.BridgeStart;
                Inlet(work, bank);
                // Pass under a neighbouring keel, including its rolling lip.
                if (free) work.SeatBridgePart(drain, 1, 0, 1.35f);
            }

            if (ridge) return work;

            // The standalone rescue kit keeps its original cable towers.
            var north=work;
            foreach (int rail in new[] { -1, 1 })
            {
                float height = rail > 0 ? 5.76f : 3.88f;
                float z = station + rail * CableSeat;
                var start = V(-8.74f, height, z);
                var end = V(8.74f, height, z);
                float sag = height - 1.94f;
                north.Cable(start, end, sag, .083f, Steel, 24);
                north.Cable(start + Y(.18f), end + Y(.18f), sag, .038f, Alloy, 24);
                for (int i = 1; i < 12; i++)
                {
                    float t = i / 12f;
                    Vector3 seat = Vector3.Lerp(start, end, t) - Y(4 * sag * t * (1 - t));
                    Vector3 shoe = V(seat.x, .18f, station + rail * 5.42f);
                    north.Pipe(shoe, seat + Y(.2f), .034f, Iron, 5, 1, false);
                    north.Pipe(shoe, Vector3.Lerp(shoe, seat, .21f), .067f, Carbon, 6);
                    north.Box(seat.x, seat.y + .076f, seat.z, .16f, .32f, .198f, Steel);
                }
            }
            return work;
        }

        private static void Headwall(ValleyMesh work, int bank, float z, bool primary)
        {
            float x = bank * 9.64f;
            work.Housing(V(x, -2.88f, z), V(1.85f, 4.62f, 13.47f), .29f, .11f, Concrete);
            work.Box(x, -.54f, z, 1.69f, .61f, 12.63f, Carbon);
            for (int i = -3; i <= 3; i++)
            {
                float bay = z + i * 1.78f;
                work.Housing(V(bank * 8.79f, -2.68f, bay), V(.91f, 3.94f, .94f), .19f, .084f, Pier);
                work.Box(bank * 8.32f, -2.19f, bay, .18f, 2.31f, .46f, Steel);
                work.Box(bank * 8.25f, -1.34f, bay, .16f, .47f, .28f, Carbon);
                work.Box(bank * 8.13f, -1.34f, bay, .11f, .35f, .17f, Iron);
                work.Box(bank * 8.61f, -.92f, bay, .96f, .16f, 1.17f, Iron);
                work.Box(bank * 8.61f, -.74f, bay, .83f, .2f, .86f, Rubber);
                if (i == -3 || i == 2)
                {
                    // Recessed bay light with a metal shade and two guard bands.
                    work.Housing(V(bank * 8.10f, -2.30f, bay), V(.28f, .37f, .86f), .05f, .03f, Carbon);
                    work.Box(bank * 7.948f, -2.36f, bay, .088f, .114f, .69f, primary ? AmberLamp : PilotLamp);
                    work.Box(bank * 7.92f, -2.20f, bay, .26f, .065f, .94f, Iron);
                    foreach (float dz in new[] { -.215f, .215f })
                        work.Box(bank * 7.90f, -2.35f, bay + dz, .041f, .19f, .027f, Carbon);
                }
            }
            ExpansionJoint(work, bank, z, ValleyCollapse.HalfSteel);
        }

        private static void ExpansionJoint(ValleyMesh work, int bank, float z, float edge)
        {
            for (int i = 0; i < 21; i++)
            {
                // Interleaving expansion teeth recede into the road sill.
                float row = z + (i - 10) * .438f;
                work.Box(bank * (edge + .123f), .003f, row, .24f, .01f, .404f, Carbon);
                work.Box(bank * (edge + .104f), .011f, row, .21f, .013f, .167f, Iron);
            }
        }

        // Rest lane of the original flush plates. The surveyed road and
        // cable widths scale this kit, never the service equipment.
        internal const float SourceLane = 3.6f;

        // Public tidal surveys reserve the running lane, without the service
        // shoulders of a field crossing. Bring the walk grating to the rail
        // and use a vertical edge plate. All dimensions are kit metres until
        // the same transverse scale seats the fixed and moving parts.
        internal const float TidalLane = RailOffset - .06f;
        internal static float TidalScale(in RidgeMap.TidalSpan deck) =>
            deck.HalfWidth * .001f / TidalLane;

        private const float TidalWeb=.10f;
        private static void TidalEdge(ValleyMesh mesh,int first,int side)
        {
            // Keep the post centre, kick plate, utility pipes and top chord
            // together. The furthest pipe ends .474 m outside its centre
            // before fitting. Neither foot of the rail enters the lane.
            mesh.SeatBridgePart(first,TidalWeb,side*RailOffset*(1-TidalWeb));
        }

        internal const float SillRise = .005f; // above the neutral pavement
        internal const float SillCentre = (RidgeMap.ThirdHalf + RidgeLayout.Bank) * .0005f;

        // At an angle the inner corner of the last bay can still be above
        // water. Carry both service sides to the actual square shore seats.
        // One shared pair survives a breach. It adds no bridge collider.
        internal static ValleyMesh FieldSills()
        {
            const float reach = (RidgeLayout.Bank - RidgeMap.ThirdHalf) * .001f;
            const float half = RidgeMap.BridgeHalfWidth * .001f;
            var work = new ValleyMesh();
            for (int bank = -1; bank <= 1; bank += 2)
            {
                float x = bank * SillCentre;
                work.Box(x, -.085f, 0, reach, .17f, 2 * half, Iron);
                work.Housing(V(x, -.32f, 0), V(reach, .34f, 2 * half - .14f), .09f, .06f, Carbon);
                ExpansionJoint(work, bank, 0, RidgeMap.ThirdHalf * .001f);
                for (int side = -1; side <= 1; side += 2)
                {
                    float z = side * (half - .12f);
                    work.Box(x, -.125f, z, reach, .26f, .21f, Primer);
                    work.Box(x, .007f, z, reach * .65f, .012f, .082f, Ochre);
                    for (int end = -1; end <= 1; end += 2)
                        work.Drum(V(x + end * reach * .42f, .01f, z), .056f, .046f, .023f, Alloy, 8);
                }
            }
            return work;
        }

        private static void JackTower(ValleyMesh work, int bank, int rail, bool inside)
        {
            Vector3 Point(float x, float y, float offset = 0) => V(x * bank, y, (6.19f + offset) * rail);
            float height = rail > 0 ? 6.17f : 3.76f;
            Vector3 foot = Point(8.96f, .39f), crown = Point(7.67f, height);
            Vector3 drive = Point(7.44f, .67f);
            work.Housing(Point(8.81f, -1.44f), V(2.21f, 4.04f, 1.61f), .27f, .14f, Concrete);
            work.Housing(Point(8.81f, .31f), V(2.28f, .46f, 1.68f), .19f, .09f, Steel);
            work.Box(foot.x, .58f, foot.z, 1.79f, .25f, 1.34f, Carbon);
            work.Beam(foot, crown, .93f, .72f, Primer);
            work.Beam(Point(9.67f, .53f, .19f), Point(8.04f, height - .54f, .24f), .33f, .34f, Iron);
            foreach (int face in new[] { -1, 1 })
            {
                Vector3 web = V(0, 0, face * .46f);
                work.Beam(foot + web, crown + web, .22f, .91f, Oxide);
                work.Beam(foot + web * 1.24f, crown + web * 1.24f, .1f, .34f, Safety);
                for (int i = 0; i < 3; i++)
                {
                    Vector3 band = Vector3.Lerp(foot, crown, .26f + .243f * i) + web;
                    work.Box(band.x, band.y, band.z, 1.06f, .125f, .36f, i == 2 ? Ceramic : Primer);
                }
            }

            // Downstream ram and the fixed half of the folding trunnion.
            Vector3 clevis = Point(8.44f, height * .67f);
            Vector3 lug = Point(6.74f, .43f);
            Vector3 rod = Vector3.Lerp(clevis, lug, .59f);
            work.Pipe(clevis, rod, .226f, Carbon, 11);
            work.Pipe(rod, lug, .128f, Alloy, 10);
            work.Pipe(rod, Vector3.Lerp(rod, lug, .12f), .253f, Oxide, 11);
            work.Beam(drive, lug, .71f, .43f, Steel);
            work.Beam(Point(8.69f, -1.85f), lug, .46f, .53f, Primer);
            work.Beam(Point(8.63f, .32f), lug, .88f, .41f, Oxide);
            work.Pipe(Point(7.44f, .67f, -.58f), Point(7.44f, .67f, .78f), .49f, Carbon, 18);
            work.Pipe(Point(7.44f, .67f, .74f), Point(7.44f, .67f, .84f), .37f, Iron, 18);
            work.Pipe(Point(7.44f, .67f, .83f), Point(7.44f, .67f, .93f), .23f, Ochre, 10);
            work.Pipe(Point(7.44f, .67f, .92f), Point(7.44f, .67f, .97f), .115f, Steel, 8);
            work.Housing(Point(8.94f, .94f, .79f), V(1.24f, 1.08f, .68f), .092f, .038f, Steel);
            for (int i = 0; i < 5; i++)
                work.Box(8.94f * bank, .65f + i * .117f, rail * 7.34f, .96f, .066f, .073f, Rubber);

            // Hydraulic service loop, restraint cables and hooded floodlights.
            work.Cable(Point(8.81f, .71f, .71f), Point(7.53f, .61f, .76f), .37f, .064f, Rubber);
            work.Cable(Point(9.06f, 1.11f, .63f), Point(7.53f, .81f, .81f), .33f, .047f, Rubber);
            foreach (int side in new[] { -1, 1 })
            {
                Vector3 upper = Point(7.88f, height - .24f, .39f * side);
                Vector3 anchor = inside ? Point(9.56f + .21f * side, 1.19f, .05f) :
                    Point(9.56f + .21f * side, .38f, 2.34f);
                work.Pipe(upper, anchor, .047f, Steel, 6, 1, false);
                work.Pipe(anchor, Vector3.Lerp(anchor, upper, .22f), .108f, Alloy, 8);
            }
            // Seat the inner restraint on the existing steel plinth. Its
            // original ground anchor would project 8.85 m into the next lane.
            work.Housing(inside ? Point(9.55f, .95f) : Point(9.55f, .13f, 2.24f),
                V(.81f, .51f, .84f), .14f, .076f, Iron);
            work.Housing(crown, V(1.26f, .52f, 1.46f), .186f, .078f, Carbon);
            work.Housing(crown + Y(.29f), V(1.22f, .17f, 1.44f), .16f, .06f, Ceramic);
            work.Drum(crown + Y(.45f), .22f, .19f, .19f, Carbon, 12);
            work.Drum(crown + Y(.61f), .121f, .092f, .19f, AmberLamp, 12);
            for (int i = 0; i < 2; i++)
            {
                Vector3 lamp = Point(7.65f + (i - .5f) * .5f, height, -.73f);
                work.Box(lamp.x, lamp.y, lamp.z, .41f, .29f, .196f, Steel);
                work.Box(lamp.x, lamp.y, lamp.z - .108f * rail, .35f, .192f, .036f, Window);
            }
        }

        private static void CableTower(ValleyMesh work, int bank, int rail, float station)
        {
            float height = rail > 0 ? 5.76f : 3.88f;
            float z = station + rail * CableSeat;
            Vector3 tower = V(8.74f * bank, height, z);
            Vector3 shoe = V(9.23f * bank, .32f, z);
            Vector3 back = V(9.43f * bank, .32f, z + 1.92f * rail);
            work.Housing(shoe - Y(.31f), V(1.42f, 1.02f, 1.32f), .16f, .09f, Concrete);
            work.Housing(back - Y(.51f), V(.94f, 1.37f, .94f), .16f, .066f, Steel);
            work.Beam(shoe, tower, .72f, .54f, Alloy);
            work.Beam(back, tower, .37f, .31f, Steel);
            for (int i = 0; i < 4; i++)
            {
                float t = .13f + i * .21f;
                Vector3 knot = Vector3.Lerp(shoe, tower, t);
                work.Beam(knot, Vector3.Lerp(back, tower, t - .08f), .18f, .12f, Iron);
                work.Box(knot.x, knot.y, knot.z, .83f, .19f, .68f, Carbon);
            }
            work.Housing(tower, V(.96f, .74f, 1.07f), .168f, .054f, Steel);
            work.Box(tower.x, tower.y + .066f, z, .98f, .075f, 1.09f, PilotLamp);
            work.Drum(tower + Y(.48f), .12f, .09f, .21f, AmberLamp, 8);
        }

        private static void Inlet(ValleyMesh work, int bank)
        {
            // Each side has a drainage culvert at a different point between
            // the crossings. The drain and iron bars disappear below the lip.
            float z = bank > 0 ? 16.7f : 9.36f;
            Vector3 mouth = V(6.68f * bank, -1.93f, z);
            work.Housing(V(8.09f * bank, -2.84f, z), V(2.49f, 4.1f, 2.37f), .34f, .16f, Concrete);
            work.Pipe(mouth + Vector3.right * (.72f * bank), mouth, .844f, Iron, 18);
            work.Pipe(mouth, mouth - Vector3.right * (.12f * bank), .69f, Rubber, 18);
            for (int i = -3; i <= 3; i++)
            {
                float h = Mathf.Sqrt(.48f - i * i * .031f);
                work.Box(6.54f * bank, mouth.y, z + i * .176f, .073f, 2 * h, .043f, Steel);
            }
            for (int i = 0; i < 2; i++)
            {
                float y = -.49f - .24f * i;
                work.Pipe(V(bank * 8.4f, y, z - 1.6f), V(bank * 8.4f, y, z + 1.99f), .121f, Primer, 10);
            }
        }

        private static void Margin(ValleyMesh work, int bank, float route, int rail, int count)
        {
            float z = route + rail * 4.98f;
            // A few joints are missing from the precast curb. Break both
            // before the north turn, the staging pad, and the garrison door.
            for (int i = 0; i < count; i++)
            {
                float distance = 11.21f + i * 1.94f;
                if (distance > 14.3f && distance < 22.72f && rail * (13 - route) > 0) continue;
                if (route == 0 && rail < 0 && distance > 15.3f && distance < 39.8f) continue;
                if ((i + bank + rail) % 9 == 4) continue;
                float x = bank * distance;
                float level = .032f + .015f * Mathf.Sin(i + rail * 3.4f);
                work.Box(x, level - .051f, z, 1.901f, .102f, .24f, i % 3 == 0 ? Concrete : Pale);
                if (i % 4 == 0)
                {
                    work.Box(x, level + .011f, z, .36f, .026f, .19f, Carbon);
                    work.Box(x, level + .026f, z, .21f, .012f, .11f, Ochre);
                }
            }
        }

        public static ValleyMesh Span(int section, bool northern, bool flush=false)
        {
            var span = new ValleyMesh();
            Bay(span, section, northern, flush);
            if (northern && flush) DeckCourse(span);
            return span;
        }

        private static void Bay(ValleyMesh span, int section, bool northern, bool flush)
        {
            // Under the road skin, cross members and longitudinal box beams
            // keep their connection plates when a slab turns over in the fall.
            span.Box(0, -.225f, 0, 3.98f, .257f, PanelWidth, Carbon);
            foreach (int sign in new[] { -1, 1 })
            {
                float x = sign * 1.793f;
                span.Box(x, -.71f, 0, .158f, .91f, 10.23f, Steel);
                span.Box(x, -1.18f, 0, .41f, .093f, 10.26f, Carbon);
                for (int i = -2; i <= 2; i++)
                {
                    float z = i * 2.17f;
                    span.Box(0, -.61f, z + sign * .21f, 3.91f, .58f, .108f, Steel);
                    span.Box(0, -.92f, z + sign * .21f, 3.93f, .073f, .194f, Iron);
                }
                span.Beam(V(-1.76f, -1.06f, 0), V(1.73f, -1.06f, 4.6f * sign), .15f, .109f, Iron);
                span.Beam(V(1.76f, -1.06f, 0), V(-1.73f, -1.06f, 4.6f * sign), .15f, .109f, Iron);
                if (section % 2 != 0)
                {
                    span.Box(0, -1.17f, 4.08f * sign, 1.35f, .14f, .23f, Carbon);
                    span.Box(0, -1.255f, 4.08f * sign, 1.21f, .056f, .178f, northern ? PilotLamp : AmberLamp);
                }
                RoadSkin(span, section, sign, northern, flush);
                int first=span.BridgeStart;
                Bulwark(span, section, sign, northern);
                if(northern && flush) TidalEdge(span,first,sign);
            }
            if (!flush) span.Box(-.64f, .006f, 0, 2.38f, .01f, .077f, Pale);
        }

        // The underside and edge marks continue from the static arms onto
        // the five independently seated panels in the central opening.
        private static void DeckCourse(ValleyMesh span)
        {
            const float depth = RidgeMap.TidalSpan.Thickness * .001f;
            span.Box(0, -depth + .031f, 0, 4, .062f, 2 * TidalLane, Steel);
            for (int side = -1; side <= 1; side += 2)
                span.Box(0, .003f, side * (TidalLane-.095f), 3.89f, .006f, .07f, Ochre);
        }

        // One survey batch per crossing. Keep the tied arch continuous over
        // the moving leaf and fit whole bays to the two remaining distances.
        // The model's 4 m panels never stretch to the length of the river.
        internal static ValleyMesh Tributary(RidgeMap map, RidgeMap.TidalSpan deck)
        {
            int run = System.Math.Abs(deck.TX - deck.X) + System.Math.Abs(deck.TY - deck.Y);
            bool upstream=map.UpstreamSection(deck);
            const int panel=(int)(ValleyCollapse.HalfSteel*2000)/ValleyCollapse.Sections;
            int centre=upstream ? ValleyCollapse.Sections : 0;
            int arm=upstream ? map.SpanHalfLength(RidgeMap.Upstream)-panel*centre/2 : 0;
            if (upstream && (arm<=0 || deck.X!=map.UpstreamDeck.X || deck.TX!=map.UpstreamDeck.TX))
                throw new System.ArgumentException("Build the full upstream survey once, without the movable road.");
            int count=upstream ? System.Math.Max(1,(arm+panel/2)/panel) : 0;
            int bays=upstream ? count*2+centre : System.Math.Max(1,(run+panel/2)/panel);
            float Joint(int edge)
            {
                if(!upstream) return (float)edge/bays;
                if(edge<count) return ((float)arm/run)*edge/count;
                if(edge>count+centre) return 1-((float)arm/run)*(bays-edge)/count;
                return (arm+(edge-count)*panel)/(float)run;
            }
            var span = new ValleyMesh();
            for (int i = 0; i < bays; i++)
            {
                int first = span.BridgeStart;
                float start=Joint(i), end=Joint(i+1);
                if (i<count || i>=count+centre)
                {
                    int section = i == 0 ? 0 : i == bays - 1 ? 4 : 1 + (i - 1) % 3;
                    Bay(span, section, true, true);
                    DeckCourse(span);
                }
                if (run > 2 * RidgeLayout.Bank)
                    for (int side = -1; side <= 1; side += 2)
                    {
                        int rib=span.BridgeStart;
                        TiedRib(span,start,end,side,run);
                        TidalEdge(span,rib,side);
                    }
                if (i == 0) Landing(span, map, deck, -1);
                if (i == bays - 1) Landing(span, map, deck, 1);
                span.SeatTributaryBay(first, map, deck, start, end);
            }
            return span;
        }

        // Both seats are on land. Sink the toe into the lowest surveyed
        // shoulder, including the outboard feet. Never flatten the land or
        // fill the intervening channel to make room for bridge hardware.
        private static void Landing(ValleyMesh span, RidgeMap map, RidgeMap.TidalSpan deck, int end)
        {
            int x = end < 0 ? deck.X : deck.TX, y = end < 0 ? deck.Y : deck.TY;
            int surface = end < 0 ? deck.StartHeight : deck.EndHeight;
            int across = Mathf.CeilToInt(RailOffset*TidalScale(deck)*1000);
            int samples = 1 + across / RidgeMap.ReliefPitch;
            int toe = surface;
            for (int i = -samples; i <= samples; i++)
            {
                int offset = i * across / samples;
                toe = System.Math.Min(toe, deck.Y == deck.TY ? map.Grade(x, y + offset) : map.Grade(x + offset, y));
            }
            const float bearing = RidgeMap.TidalSpan.Thickness * .001f + .33f;
            float depth = System.Math.Max(bearing + .84f, (surface - toe) * .001f + .53f);
            float xSeat = end * 1.52f;
            const float width = 2 * RailOffset;
            span.Housing(V(xSeat, -(bearing + depth) * .5f, 0), V(.96f, depth - bearing, width), .13f, .08f, Concrete);
            span.Box(xSeat, -bearing + .06f, 0, .94f, .16f, width - .24f, Pier);
            for (int k = -2; k <= 2; k++)
            {
                float z = k * 2.16f;
                span.Box(xSeat, -bearing + .18f, z, .67f, .11f, .77f, Rubber);
                span.Box(xSeat, -bearing + .28f, z, .83f, .12f, .87f, Iron);
            }
        }

        // A longer clear reach needs more than the short passage girders.
        // A pair of tied steel arches loads the two bearing seats, with
        // hangers on the bay seams. Keep the channel and road unobstructed.
        private static void TiedRib(ValleyMesh span, float start, float end, int side, int run)
        {
            float rise = run * .00016f;
            float web = System.Math.Clamp(rise * .043f, .48f, 1.24f);
            float z = RailOffset * side;
            Vector3 Joint(float t, float x)
            {
                if (t == 0) x = -1.52f;
                if (t == 1) x = 1.52f;
                return V(x, .16f + 4 * rise * t * (1 - t), z);
            }
            Vector3 a = Joint(start, -2), b = Joint(end, 2);
            span.Beam(a, b, .49f, web, Steel);
            Vector3 flange = Y(web * .47f);
            span.Beam(a + flange, b + flange, .61f, .11f, Alloy);
            span.Box(a.x, a.y, z, .42f, web + .18f, .64f, Iron);
            if (end == 1) span.Box(b.x, b.y, z, .42f, web + .18f, .64f, Iron);
            if (start == 0) return;
            Vector3 shoe = V(a.x, .14f, z);
            span.Pipe(shoe, a, .058f, Carbon, 7);
            span.Pipe(shoe, shoe + Y(.9f), .113f, Steel, 8);
            span.Box(a.x, .38f, z, .33f, .58f, .49f, Alloy);
            span.Box(a.x, .82f, z, .26f, .11f, .29f, Ochre);
        }

        private static void RoadSkin(ValleyMesh span, int section, int side, bool northern, bool flush)
        {
            // Use flush inspection plates in the multiplayer machine lane.
            // The film builder's soles are smaller than the rescue deck gaps.
            if (flush)
                span.Box(0, -.041f, side*2.066f, 4, .081f, 4.132f, Iron);
            for (int i = 0; i < 2; i++)
            {
                float x = i * 2 - 1;
                float z = side * 2.069f;
                uint face = northern ? 0x697173U : ((i + section + side) % 3 == 0 ? 0x555e61U : 0x4c565bU);
                span.Housing(V(x, -.086f, z), V(1.994f, .172f, 4.12f), .077f, flush ? .003f : .021f, face);
                // Access panels have separate fasteners seated in a shadow gap.
                for (int j = 0; !flush && j < 2; j++)
                {
                    float bolt = x + (j == 0 ? -.82f : .82f);
                    span.Drum(V(bolt, .006f, side * 3.48f), .059f, .059f, .014f, Carbon, 8);
                    span.Drum(V(bolt, .013f, side * 3.48f), .033f, .031f, .012f, Alloy, 6);
                }
                // The tidal running surface includes the grating. Keep its
                // continuous bedding seated all the way out to the slim rail.
                if (northern && flush)
                    span.Box(x, -.055f, side * (.5f*(4.13f+RailOffset)), 1.99f, .098f, RailOffset-4.13f, Rubber);
                else span.Box(x, -.055f, side * 4.47f, 1.99f, .098f, .68f, Rubber);
                for (int j = 0; j < 10; j++)
                {
                    float slot = x - .91f + j * .201f;
                    span.Box(slot, -.025f, side * 4.465f, .119f, .057f, .538f, Iron);
                }
                span.Box(x, .006f, side * 4.177f, 1.969f, .012f, .087f, Steel);
                if (flush)
                {
                    // Angle irons hold the grating down outboard of the flush
                    // lane. Their narrow rim and washers catch the bank light.
                    float rim = side * 4.737f;
                    span.Box(x, .008f, rim, 1.965f, .016f, .052f, Steel);
                    for (int k = -1; k <= 1; k += 2)
                    {
                        float bolt = x + k * .79f;
                        span.Box(bolt, .016f, side * 4.258f, .096f, .014f, .223f, Iron);
                        span.Drum(V(bolt, .025f, side * 4.247f), .037f, .037f, .009f, Carbon, 8);
                        span.Drum(V(bolt, .035f, side * 4.247f), .026f, .024f, .014f, Alloy, 6);
                    }
                }
                if (!flush) span.Box(x, .008f, side * 3.941f, 1.965f, .013f, .095f, Pale);
                if (!flush) span.Box(x, .007f, side * 3.651f, 1.98f, .012f, .047f, Ochre);
            }

            if (!flush && section == 2)
            {
                for (int j = 0; j < 2; j++)
                {
                    float x = -.46f + j * .98f;
                    span.Box(x, .011f, 2.37f * side, 1.09f, .012f, .14f, Pale, side * 32);
                    span.Box(x, .011f, 1.81f * side, 1.09f, .012f, .14f, Pale, -side * 32);
                }
            }
            if (section != 0 && section != 4) return;
            float seam = section == 0 ? -1.77f : 1.77f;
            span.Box(seam, .003f, 2.1f * side, .303f, .012f, 4.08f, Steel);
            for (int i = 0; i < 7; i++)
                span.Box(seam, .012f, (.41f + .549f * i) * side, .311f, .009f, .088f, Carbon);
        }

        private const float RailOffset = 5.09f, PostStep = 1.68f, PostDepth = .672f;
        private const float FootLength = 3.96f, FootDepth = .57f, FootClip = .071f;

        // Work reaches the straight edge just inside the corner chamfer.
        // A warning escapes at the heavier shoe around each upright.
        internal static Vector3 RailContact(int span, int side, int end, int post)
        {
            float x = end == 0 ? post * PostStep : end * (FootLength * .5f - FootClip - .004f);
            float depth=(end == 0 ? PostDepth : FootDepth)*(span==RidgeMap.Upstream ? TidalWeb : 1);
            float z = RailOffset + .5f * depth;
            return V(x, .27f, side * (z + .003f));
        }

        private static void Bulwark(ValleyMesh span, int section, int side, bool northern)
        {
            uint paint = northern ? Alloy : section == 1 || section == 4 ? Oxide : Safety;
            uint seat = northern ? Steel : Primer;
            Vector3 Point(float x, float y, float offset = 0) => V(x, y, side * (RailOffset + offset));
            float z = RailOffset * side;
            span.Box(0, -.16f, z, 3.993f, .43f, .693f, seat);
            span.Box(0, -.92f, z, 3.97f, .96f, .198f, Carbon);
            span.Box(0, -1.39f, z, 3.99f, .16f, .696f, seat);
            span.Box(0, -1.49f, z, 3.88f, .064f, .54f, Iron);
            for (int i = 0; i < 4; i++)
            {
                float x = i - 1.5f;
                Vector3 a = Point(x - .49f, i % 2 == 0 ? -.29f : -1.39f, .23f);
                Vector3 b = Point(x + .49f, i % 2 == 0 ? -1.39f : -.29f, .23f);
                span.Beam(a, b, .18f, .184f, paint);
                span.Box(x, -.83f, side * 5.15f, .085f, 1.13f, .32f, Steel);
            }

            // A continuous steel kick plate keeps the wheel path clear and
            // carries a second, independently segmented rail behind it.
            float high = northern ? .72f : side > 0 ? .97f : .71f;
            span.Housing(Point(0, .16f), V(FootLength, .33f, FootDepth), FootClip, .04f, paint);
            span.Box(0, .294f, z, 3.93f, .068f, .5f, Carbon);
            span.Pipe(Point(-1.997f, high), Point(1.997f, high), .061f, Iron, 7);
            span.Pipe(Point(-1.997f, high * .68f), Point(1.997f, high * .68f), .031f, Steel, 6);
            span.Pipe(Point(-2, -.18f, .39f), Point(2, -.18f, .39f), .077f, Rubber, 8);
            span.Pipe(Point(-2, -.039f, .38f), Point(2, -.039f, .38f), .045f, Iron, 7);
            for (int i = 0; i < 3; i++)
            {
                float x = (i - 1) * PostStep;
                span.Box(x, high * .51f, z, .118f, high, .17f, Steel);
                span.Box(x, .231f, z, .21f, .477f, PostDepth, seat);
                span.Box(x, high, z, .167f, .152f, .173f, Alloy);
                span.Box(x, -.089f, side * 5.45f, .074f, .366f, .227f, Iron);
            }
            for (int i = 0; i < 2; i++)
            {
                float x = i == 0 ? -.85f : .85f;
                span.Box(x, .13f, 4.799f * side, 1.32f, .155f, .068f, Carbon);
                span.Box(x, .13f, 4.758f * side, 1.12f, .048f, .026f, northern ? PilotLamp : AmberLamp);
                span.Box(x, .122f, side * 5.397f, 1.36f, .126f, .052f, seat);
            }
            if (!northern)
            {
                span.Housing(Point(0, .18f, .28f), V(.48f, .57f, .47f), .046f, .026f, Steel);
                span.Pipe(Point(0, .21f, .48f), Point(0, .21f, .58f), .186f, Carbon, 12);
                span.Pipe(Point(0, .21f, .57f), Point(0, .21f, .61f), .119f, Ochre, 9);
            }
        }

        public static ValleyMesh Barricades()
        {
            var gate = new ValleyMesh();
            foreach (int side in new[] { -1, 1 })
            {
                float x = 9.68f * side;
                for (int bay = -3; bay <= 3; bay++)
                {
                    float z = RescueStation + bay * 1.358f;
                    gate.Housing(V(x, .16f, z), V(.88f, .33f, 1.299f), .119f, .094f, Steel);
                    gate.Housing(V(x, .716f, z), V(.51f, 1.13f, 1.253f), .114f, .083f, Carbon);
                    gate.Box(x, 1.28f, z, .56f, .094f, 1.19f, Oxide);
                    gate.Box(x, 1.358f, z, .39f, .076f, .93f, SignalRed);
                    gate.Prism(V(x, .762f, z), V(.547f, .87f, .3f), Safety, Quaternion.Euler(31, 0, 0));
                }
            }
            for (int i = 0; i < 2; i++)
            {
                gate.Box(0, .027f, RescueStation, 6.34f, .018f, .62f, Carbon, i == 0 ? 45 : -45);
                gate.Box(0, .046f, RescueStation, 5.93f, .022f, .29f, SignalRed, i == 0 ? 45 : -45);
            }
            return gate;
        }

        public static ValleyMesh Relay(ValleyMesh? windows = null)
        {
            // A concrete storm shelter under a glazed operations floor. The
            // western loading lock is recessed to the simulation's entry point.
            var relay = new ValleyMesh();
            relay.Housing(V(.36f, .012f, 0), V(7.84f, .246f, 7.26f), 1.79f, .087f, Concrete);
            relay.Housing(V(.22f, .221f, 0), V(7.52f, .21f, 6.95f), 1.52f, .059f, Carbon);
            relay.Housing(V(.67f, 1.147f, 0), V(5.76f, 1.77f, 6.28f), 1.07f, .119f, Iron);
            relay.Housing(V(.94f, 1.17f, 0), V(4.56f, 1.67f, 6.43f), .83f, .091f, Steel);
            LoadingLock(relay);
            Radiators(relay);
            Operations(relay, windows);
            Roof(relay);
            return relay;
        }

        private static void LoadingLock(ValleyMesh relay)
        {
            // A matte interior gives the rolling door depth at a low angle.
            relay.Box(-2.263f, 1.091f, 0, .14f, 2.158f, 3.3f, Rubber);
            relay.Box(-2.801f, 1.965f, 0, 1.94f, .15f, 3.53f, Carbon);
            relay.Box(-3.511f, 1.934f, 0, .69f, .191f, 3.86f, Steel);
            relay.Box(-3.871f, 1.898f, 0, .054f, .097f, 2.84f, Window);
            for (int i = 0; i < 3; i++)
                relay.Box(-3.765f, 1.878f - i * .090f, 0, .086f, .079f, 3.19f, Iron);
            foreach (int side in new[] { -1, 1 })
            {
                float z = side * 1.741f;
                relay.Housing(V(-2.59f, 1.104f, 2.02f * side), V(1.93f, 1.94f, 1.17f), .29f, .068f, Ceramic);
                relay.Housing(V(-3.62f, 1.024f, z), V(.62f, 2.04f, .465f), .09f, .061f, Primer);
                relay.Box(-3.928f, 1.101f, z, .094f, 1.867f, .279f, Oxide);
                relay.Box(-3.984f, 1.48f, z, .04f, .55f, .086f, AmberLamp);
                relay.Box(-3.991f, .58f, z, .046f, .639f, .157f, Carbon);
                relay.Box(-3.88f, 1.073f, z, .26f, .13f, .49f, Ceramic);
                relay.Box(-3.014f, .139f, side * 1.391f, 1.53f, .23f, .184f, Carbon);
                relay.Beam(V(-3.68f, .198f, z), V(-4.91f, .046f, z), .176f, .135f, Steel);
                relay.Beam(V(-3.68f, .267f, z), V(-4.91f, .108f, z), .099f, .046f, Ochre);
            }
            // Loading grating between spawn and dock. Avoid raised thresholds
            // across the simulated foot path, even at full formation width.
            relay.Box(-4.314f, -.022f, 0, 1.273f, .061f, 3.21f, Carbon);
            for (int i = 0; i < 12; i++)
                relay.Box(-4.898f + .105f * i, .014f, 0, .062f, .014f, 3.18f, Iron);
        }

        private static void Radiators(ValleyMesh relay)
        {
            foreach (int side in new[] { -1, 1 })
            {
                float z = 3.187f * side;
                for (int bay = 0; bay < 3; bay++)
                {
                    float x = -1.291f + bay * 1.26f;
                    relay.Housing(V(x, 1.14f, z), V(1.22f, 1.62f, .371f), .114f, .05f,
                                  bay == 0 ? Oxide : Ceramic);
                    relay.Box(x, 1.117f, z + side * .19f, .93f, 1.066f, .077f, Carbon);
                    if (bay == 0)
                    {
                        relay.Box(x, 1.123f, z + side * .23f, .74f, .89f, .072f, Safety);
                        relay.Box(x, 1.273f, z + side * .29f, .49f, .068f, .05f, Ceramic);
                        relay.Box(x, 1.079f, z + side * .288f, .078f, .437f, .052f, Ceramic);
                    }
                    else
                    {
                        for (int i = 0; i < 7; i++)
                        {
                            Vector3 pos = V(x, .71f + i * .135f, side * 3.456f);
                            relay.Prism(pos, V(.91f, .061f, .184f), Iron, Quaternion.Euler(27 * side, 0, 0));
                        }
                    }
                    relay.Box(x, .499f, z + side * .197f, .84f, .106f, .063f, Steel);
                }
                Vector3 pod = V(3.31f, 1.34f, 1.16f * side);
                relay.Housing(pod, V(1.063f, 2.16f, 1.88f), .21f, .121f, Carbon);
                relay.Housing(pod + Y(.15f), V(1.18f, 1.19f, 1.69f), .22f, .081f, Alloy);
                for (int i = 0; i < 3; i++)
                {
                    Vector3 a = V(3.196f + i * .17f, .48f + i * .19f, side * 1.97f);
                    Vector3 b = V(2.09f, .48f + i * .19f, side * 3.015f);
                    relay.Pipe(a, b, .091f, i == 1 ? Oxide : Iron, 8);
                    relay.Pipe(a, Vector3.Lerp(a, b, .143f), .12f, Carbon, 8);
                    relay.Pipe(b, Vector3.Lerp(b, a, .14f), .124f, Steel, 8);
                }
            }
        }

        private static void Operations(ValleyMesh relay, ValleyMesh? windows)
        {
            relay.Housing(V(.02f, 2.041f, 0), V(7.409f, .268f, 6.74f), 1.394f, .062f, Carbon);
            relay.Housing(V(-.096f, 2.201f, 0), V(7.807f, .188f, 6.96f), 1.537f, .043f, Ceramic);
            // The same clipped skin meets the old jambs and roof in both
            // modes. Only Ridge opens the recess behind it.
            (windows ?? relay).Housing(V(.018f, 2.649f, 0), V(6.59f, .751f, 5.71f), 1.22f, .061f, Glass);
            if (windows != null) WatchDesk(relay);
            relay.Housing(V(.027f, 3.073f, 0), V(7.044f, .214f, 6.27f), 1.285f, .047f, Steel);
            relay.Housing(V(.035f, 3.225f, 0), V(7.224f, .142f, 6.483f), 1.306f, .041f, Ceramic);
            relay.Housing(V(.035f, 3.316f, 0), V(6.779f, .082f, 5.892f), 1.325f, .031f, Carbon);
            foreach (int side in new[] { -1, 1 })
            {
                for (int i = -2; i <= 2; i++)
                {
                    float x = i * .827f;
                    relay.Box(x, 2.624f, side * 2.875f, .078f, .725f, .13f, Steel);
                    if (i == 2) continue;
                    relay.Box(x + .411f, 2.479f, side * 2.889f, .73f, .103f, .047f, GlassEdge);
                    relay.Box(x + .411f, 2.889f, side * (windows == null ? 2.89f : 2.779f), .697f, .043f, .063f,
                              (i + side) % 3 == 0 ? Window : GlassEdge);
                }
                for (int i = -1; i <= 1; i++)
                {
                    relay.Box(side * 3.315f, 2.628f, i * 1.09f, .146f, .74f, .084f, Steel);
                    if (i < 1)
                        relay.Box(side * 3.332f, 2.466f, i * 1.09f + .55f, .084f, .085f, 1, GlassEdge);
                }
                foreach (int edge in new[] { -1, 1 })
                {
                    Vector3 a = V(2.693f * edge, 2.205f, 2.35f * side);
                    Vector3 b = V(2.469f * edge, 3.195f, 2.327f * side);
                    relay.Beam(a, b, .453f, .42f, Oxide);
                    relay.Box(2.714f * edge, 2.229f, 2.36f * side, .46f, .18f, .57f, Steel, 45);
                }
            }
        }

        // CU-W01. A continuous dark core backs the observation band on
        // all sides. The 671 mm opening above the loading lock frames the
        // watch instruments and the logbook.
        private static void WatchDesk(ValleyMesh relay)
        {
            relay.Housing(V(.018f, 2.649f, 0), V(5.15f, .751f, 4.27f), .8f, .042f, Glass);

            // The register over the lock faces the bridge. Keep its bezel
            // and needle behind the steel at x = -3.315 m.
            relay.Box(-2.85f, 2.407f, 0, .61f, .224f, 2.16f, Carbon);
            relay.Box(-2.85f, 2.531f, 0, .636f, .024f, 2.18f, Iron);
            relay.Box(-2.593f, 2.718f, .43f, .088f, .33f, .8f, Steel);
            var face = V(-2.664f, 2.712f, .42f);
            relay.Pipe(face + Vector3.right * .035f, face, .147f, Alloy, 16);
            relay.Pipe(face, face - Vector3.right * .009f, .125f, 0x2effe2a6, 16);
            var hub = face - Vector3.right * .013f;
            relay.Beam(hub, hub + V(0, .078f, -.056f), .012f, .009f, Rubber);
            relay.Box(-2.721f, 2.915f, -.479f, .347f, .103f, .832f, Steel);
            relay.Box(-2.787f, 2.857f, -.479f, .145f, .018f, .736f, Window);

            // The dock log rests on its brass bar at the north counter.
            // Its sheet faces the apron. Keep the light under the hood.
            relay.Box(-.412f, 2.411f, 2.433f, 2.421f, .232f, .613f, Steel);
            relay.Box(-.412f, 2.54f, 2.433f, 2.462f, .026f, .634f, Ochre);
            relay.AddPlacement((parent, material) =>
            {
                var log = RidgeKit.Place(parent, "QuayDocket", V(-.412f, 2.568f, 2.612f), material);
                log.localRotation = Quaternion.Euler(0, 180, 0);
            });
            relay.Box(-.42f, 2.929f, 2.38f, 1.48f, .078f, .52f, Iron);
            relay.Box(-.42f, 2.88f, 2.543f, 1.327f, .021f, .121f, Window);
        }

        private static void Roof(ValleyMesh relay)
        {
            relay.Drum(Y(3.396f), 1.49f, 1.48f, .169f, Steel, 36);
            relay.Drum(Y(3.611f), 1.24f, .96f, .31f, Alloy, 32);
            relay.Drum(Y(3.831f), 1.071f, 1.071f, .199f, Carbon, 32);
            relay.Drum(Y(4.02f), .9f, .76f, .216f, Oxide, 28);
            relay.Drum(Y(4.252f), .62f, .62f, .311f, Iron, 28);
            // Cable duct and two unequal service packs keep the roof
            // accessible around the turning envelope of the dish.
            relay.Housing(V(-2.36f, 3.518f, .09f), V(.74f, .36f, 2.636f), .111f, .057f, Steel);
            for (int i = 0; i < 2; i++)
            {
                float z = -.59f + i * 1.31f;
                relay.Drum(V(-2.36f, 3.74f, z), .34f, .34f, .16f, Carbon, 16);
                relay.Drum(V(-2.36f, 3.828f, z), .068f, .068f, .043f, Alloy, 8);
                for (int j = 0; j < 8; j++)
                {
                    Vector3 arm = ValleyMesh.Radial(j * Mathf.PI / 4);
                    Vector3 start = V(-2.36f, 3.831f, z) + arm * .062f;
                    relay.Beam(start, start + arm * .237f, .07f, .018f, Iron);
                }
            }
            relay.Housing(V(2.34f, 3.451f, -.71f), V(.81f, .23f, 1.95f), .087f, .026f, Iron);
            for (int i = 0; i < 9; i++)
                relay.Box(2.34f, 3.569f, -1.42f + i * .17f, .59f, .024f, .114f, Carbon);

            // Three-leg secondary mast, tension braces, feed cable, obstruction light.
            Vector3 origin = V(2.674f, 3.342f, 1.68f);
            Vector3 cap = origin + Y(3.91f);
            for (int leg = 0; leg < 3; leg++)
            {
                Vector3 axis = ValleyMesh.Radial(leg * 2 * Mathf.PI / 3);
                Vector3 start = origin + axis * .291f;
                Vector3 end = cap + axis * .113f;
                relay.Pipe(start, end, .056f, Iron, 6);
                Vector3 next = ValleyMesh.Radial((leg + 1) * 2 * Mathf.PI / 3);
                for (int j = 0; j < 6; j++)
                {
                    float t = (j + 1) / 6f;
                    Vector3 other = Vector3.Lerp(origin + next * .291f, cap + next * .113f, t);
                    relay.Pipe(Vector3.Lerp(start, end, j / 6f), other, .019f, Steel, 4, 1, false);
                }
            }
            relay.Cable(origin - Vector3.right * .27f, cap, .67f, .029f, Rubber);
            relay.Housing(cap, V(.46f, .312f, .46f), .069f, .04f, Ceramic);
            relay.Pipe(cap, cap + Y(1.51f), .059f, Steel, 8, .39f);
            relay.Drum(cap + Y(1.51f), .075f, .063f, .133f, SignalRed, 8);
            relay.Box(cap.x + .268f, cap.y - .59f, cap.z, .158f, 1.31f, .266f, Ceramic);
            relay.Box(cap.x, cap.y - 1.31f, cap.z + .272f, .156f, .876f, .14f, Oxide);
        }

        public static ValleyMesh Aerial()
        {
            // A rotating offset-fed reflector, with independent front skin,
            // backing shell, rear ribs and an elevated receiver at the focus.
            var head = new ValleyMesh();
            head.Drum(Y(-.331f), .651f, .61f, .286f, Carbon, 24);
            head.Drum(Y(-.166f), .45f, .39f, .271f, Iron, 20);
            var pole = V(-.358f, .807f, -.47f).normalized;
            Quaternion tilt = Quaternion.FromToRotation(Vector3.up, pole);
            const int Segments = 36, Rings = 5;
            const float Radius = 2.37f;
            Vector3 pivot = Y(.07f);
            Vector3 Skin(int index, int ring, float inset = 0)
            {
                float r = (float)ring / Rings;
                Vector3 radial = ValleyMesh.Radial(index * 2 * Mathf.PI / Segments);
                return pivot + tilt * (radial * (r * Radius) + Y(.642f * r * r + inset));
            }
            Vector3 receiver = pivot + pole * 2.19f;
            for (int i = 0; i < Segments; i++)
            {
                uint pale = i % 6 == 0 ? 0xaaaeadU : i % 2 == 0 ? 0xd8d9d1U : 0xc7cbc5U;
                for (int ring = 0; ring < Rings; ring++)
                {
                    Vector3 a = Skin(i, ring), b = Skin(i + 1, ring);
                    Vector3 c = Skin(i + 1, ring + 1), d = Skin(i, ring + 1);
                    Vector3 back = pole * .087f;
                    if (ring == 0)
                    {
                        head.Triangle(a, c, d, pale);
                        head.Triangle(a - back, d - back, c - back, Steel);
                    }
                    else
                    {
                        head.Quad(a, b, c, d, pale);
                        head.Quad(d - back, c - back, b - back, a - back, Steel);
                    }
                    if (i % 3 == 0)
                        head.Beam(a - back, d - back, .06f, .146f, Iron);
                    if (ring == Rings - 1) head.Quad(d, c, c - back, d - back, Carbon);
                }
                Vector3 rim = Skin(i, Rings);
                head.Pipe(rim, Skin(i + 1, Rings), .049f, i % 9 == 0 ? Safety : Carbon, 6, 1, false);
                if (i % 12 != 0) continue;
                head.Pipe(rim, receiver, .036f, Steel, 6);
                head.Pipe(rim, Vector3.Lerp(rim, receiver, .164f), .062f, Primer, 6);
            }
            head.Pipe(receiver - pole * .213f, receiver + pole * .161f, .211f, Oxide, 14, .74f);
            head.Pipe(receiver + pole * .143f, receiver + pole * .25f, .142f, Carbon, 12);
            head.Pipe(receiver + pole * .25f, receiver + pole * .29f, .096f, PilotLamp, 12);
            return head;
        }

        public static ValleyMesh Halo()
        {
            var beacon = new ValleyMesh();
            for (int i = 0; i < 12; i++)
            {
                if (i == 5 || i == 6) continue;
                float angle = i * Mathf.PI / 6;
                beacon.Arc(Y(.043f), 4.88f, 4.956f, .038f, PilotLamp, angle + .033f, angle + .42f, 6);
            }
            beacon.Drum(Y(3.947f), .995f, .995f, .054f, PilotLamp, 32);
            foreach (int side in new[] { -1, 1 })
            {
                beacon.Box(-3.992f, 1.013f, side * 1.781f, .071f, 1.372f, .076f, PilotLamp);
                beacon.Box(.3f, 2.91f, side * 3.046f, 3.33f, .069f, .05f, PilotLamp);
                beacon.Box(3.937f, 1.76f, side * 1.18f, .082f, .097f, 1.18f, PilotLamp);
            }
            return beacon;
        }
    }
}
