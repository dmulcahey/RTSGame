#nullable enable
using UnityEngine;
using Random = System.Random;

namespace Crossing
{
    internal sealed partial class ValleyMesh
    {
        // CU-N01 / FS-N01. Stain the exposed rock once, before the first
        // upload. Later apron cuts interpolate this same finish. The dry
        // tail stores sediment data in RGB and must stay byte-identical.
        internal static void WeatherTidalStone(TidalBank bank)
        {
            var surface = bank.Surface;
            int count = surface.positions.Count - bank.Ground.positions.Count;
            const float lip = RidgeCoast.BankHeight * .001f - ValleyFall.Water;
            for (int i = 0; i < count; i++)
            {
                Vector4 edge = surface.edgeDistances[i];
                // Tag 21, face only. -1 is detached rock, [0,1] is the
                // shingle fraction on the cut. Exclude folded inlet walls.
                if (edge.w != 21 || edge.y != 0 || edge.z <= 0 ||
                    (edge.x != -1 && (edge.x < 0 || edge.x >= 1))) continue;
                float height = edge.z;
                float top = edge.x == -1 ? 1.72f : lip;
                if (height >= top) continue;

                // One dipping bed through neighbouring cuts and outcrops.
                // Local faults shift the damp line. Leave the shader's
                // lichen, roughness and immersion response in charge.
                Vector3 p = surface.positions[i];
                float vein = Mathf.PerlinNoise(17 + .19f*p.x + .09f*p.z,
                    53 + .22f*p.z - .36f*p.x + .37f*height);
                float chalk = Mathf.SmoothStep(0, 1, (vein - .32f)*2.9f);
                float dry = Mathf.SmoothStep(0, 1, (height - .08f - .21f*vein)*3.8f);
                float weight = (1 - Mathf.Max(0, edge.x))*Mathf.Clamp01((top - height)*6);
                Color32 c = surface.paints[i];
                c.r = Stain(c.r, .57f + .65f*chalk, 1.03f + .53f*chalk, dry, weight);
                c.g = Stain(c.g, .65f + .58f*chalk, .87f + .56f*chalk, dry, weight);
                c.b = Stain(c.b, .67f + .46f*chalk, .72f + .58f*chalk, dry, weight);
                surface.paints[i] = c;
            }

            static byte Stain(byte channel, float wet, float dry, float exposure, float weight)
            {
                float gain = Mathf.Lerp(1, Mathf.Lerp(wet, dry, exposure), weight);
                return (byte)Mathf.Min(255, Mathf.RoundToInt(channel * gain));
            }
        }
    }

    // Guide 1.0 CU-W01 waterside shelves and CW-W01 fractured terraces.
    // All stone shares the ravine's scanned material and the existing batch.
    // The two connected banks are traced before adding detached outcrops.
    internal sealed class RidgeBanks
    {
        private const float Water = ValleyFall.Water;
        private readonly ValleyMesh stone, leaves;
        private readonly Random random;
        private readonly RiverBanks? islands;
        private bool clearIntake;
        private RidgeMap? survey;
        private readonly Vector3[] rim = new Vector3[9];
        private readonly Vector3[] crown = new Vector3[9];
        private readonly Vector3[] foot = new Vector3[9];
        private readonly Vector3[] ledge = new Vector3[9];
        private readonly Vector3[] joint = new Vector3[9];
        private readonly Vector3[] planted = new Vector3[9];
        private readonly Random weather = new Random(21446);
        private float Weather(float a, float b) => Mathf.Lerp(a, b, (float)weather.NextDouble());

        private RidgeBanks(ValleyMesh stone, ValleyMesh leaves, int seed, RiverBanks? islands = null)
        {
            this.stone = stone;
            this.leaves = leaves;
            this.islands = islands;
            random = new Random(seed);
        }

        private float Range(float a, float b) => Mathf.Lerp(a, b, (float)random.NextDouble());
        private static float Span(float z) => Mathf.Min(Mathf.Abs(z), Mathf.Abs(z - 26));

        internal static void Dress(ValleyMesh cliffs, ValleyMesh leaves, bool districts = true, RidgeMap? survey = null)
        {
            var shelf = new RidgeBanks(cliffs, leaves, 81931) { clearIntake = districts, survey = survey };
            shelf.Bank(-1);
            shelf.Bank(1);
        }

        internal static void Bars(ValleyMesh cliffs, ValleyMesh leaves, RiverBanks banks,
                                  float mouth=float.PositiveInfinity,bool free=false,RidgeMap? survey=null)
        {
            var shelf = new RidgeBanks(cliffs, leaves, 31843, banks) { survey=survey };
            foreach (var bar in RiverBanks.BarsFor(free,survey))
                if (RiverBanks.KeepBar(bar.z,bar.radius,mouth))
                    shelf.Outcrop(bar.x,bar.z,bar.radius,(free || survey?.Relief==true) && RiverBanks.FollowsBend(bar.z,survey));
            // Former central skerry. Keep the crossing pool open, with
            // sunken shale on the low saddle rather than another whitecap.
            for (int i = 0; i < 27; i++)
            {
                float t = i / 26f;
                float x = Mathf.Lerp(-1.97f, .37f, t);
                float z = Mathf.Lerp(12.83f, 11.95f, t) + shelf.Range(-.55f, .58f);
                shelf.Pebble(x, z, ValleyTerrain.Shore(-1, z), ValleyTerrain.Shore(1, z));
            }
        }

        // Leave open runs between the silt fans. The shallow fans sit on
        // opposite banks in successive bends rather than facing one another.
        private static float Fan(int side, float z)
        {
            float phase = .287f * z + 1.33f * side + .65f * Mathf.Sin(.73f * z);
            return Mathf.SmoothStep(0, 1, .59f + .53f * Mathf.Sin(phase));
        }

        internal static float Depth(float x, float z, float west, float east,bool free=false)
        {
            float centre = .5f * (west + east);
            int side = x < centre ? -1 : 1;
            float shore = Mathf.Min(x - west, east - x);
            float fan = Fan(side, z);
            float grit = Mathf.PerlinNoise(x * .85f + 31, z * .72f + 9);
            float quiet = Mathf.SmoothStep(0, 1, (Span(z) - 4) / 4);
            float bar = quiet * (.44f + 1.45f * fan + .55f * grit);
            float shoal = .09f + .26f * grit + .21f * (1 - fan);
            float trench = 2.62f + 1.26f * Mathf.PerlinNoise(x * .27f + 54, z * .17f + 17);
            // The outside cut scours quickly to blue water. A shallow apron
            // extends from the low, planted inside of the turn.
            float scour=free ? Mathf.Clamp(side*centre*.19f,-1,1)*ValleyTerrain.UpperBend(z) : 0;
            float depth = Mathf.Lerp(shoal, trench, Mathf.SmoothStep(0, 1,
                (shore - bar * (.54f-.34f*scour)) / (3.57f-1.41f*scour)));
            // Extend the submerged saddle between the two exposures below
            // the upper bridge. No emergent rock or whitecap in this gap.
            float saddle = (x + .84f) * (x + .84f) * .15f + (z - 12.2f) * (z - 12.2f) * .47f;
            return Mathf.Min(depth, .34f + .32f * grit + saddle);
        }

        private float Lip(int side,float z,bool free=false) =>
            RiverBanks.Lip(side,z,float.PositiveInfinity,free,survey);

        private void Bank(int side)
        {
            float drain = side > 0 ? 16.7f : 9.36f;
            for (float z = -71; z <= 71; z += Range(1.19f, 2.77f))
            {
                if (Span(z) < 6.38f) continue;
                // Decide whether a placement draws from the fixed bank
                // stream before moving it to its surveyed position.
                float outer=ValleyTerrain.RiverX(side*10,z);
                float lip=ValleyTerrain.Shore(side,z);
                float run=side*(outer-lip)/ValleyTerrain.WetRun;
                if (run<.85f) continue;
                if (survey?.Relief==true)
                {
                    outer=ValleyTerrain.RiverToe(side,z,float.PositiveInfinity,false,survey);
                    lip=Lip(side,z);
                    run=side*(outer-lip)/ValleyTerrain.WetRun;
                }
                float bound = Span(z) - 5.69f;
                float pitch = Range(-.32f, .26f);
                float crest = .31f * Mathf.Sin(z * .74f + side);
                float feldspar = Range(.81f, 1.12f);
                float depth = Mathf.Min(Range(.73f, 1.95f), bound * .76f);
                float breadth = Mathf.Min(run * .43f, Range(.68f, 1.37f));
                // Jointed strata split back into the continuous wall. Leave
                // the drainage irons and the shadow in each throat exposed.
                if (Mathf.Abs(z - drain) > 1.31f + depth)
                {
                    float middle = outer - side * run * .92f;
                    float rise = -1.92f + crest + Range(-.24f, .19f);
                    Shelf(new Vector3(middle, rise, z), -4.22f, breadth, depth,
                          pitch, feldspar * .86f, .69f);
                    if (Range(0, 1) < .82f)
                    {
                        float top = Range(-.74f, .11f) + .44f * crest;
                        var centre = new Vector3(outer - side * run * .74f, top, z + .16f * depth);
                        Shelf(centre, rise - .32f, breadth * .97f, depth * .86f,
                              pitch + .12f, feldspar, Range(.14f, .64f));
                    }
                }

                float fan = Fan(side, z);
                if (fan < .21f && Range(0, 1) < .72f) continue;
                float inland = Range(.19f, .54f);
                float level = Range(.19f, .74f) + .46f * (1 - fan);
                Vector3 toe = new Vector3(lip + side * inland, Water + level, z);
                float reach = Mathf.Min(.74f + .75f * fan, breadth + .36f);
                toe = Shelf(toe, Water - .96f, reach, depth, pitch, 1.11f, fan);
                if (fan > .44f) crown.CopyTo(planted, 0);
                // The lower split of each outcrop is drowned at one end.
                int count = random.Next(1, 4);
                for (int i = 0; i < count; i++)
                {
                    float dz = Range(-.79f, .79f) * depth;
                    float size = Range(.21f, .62f);
                    float x = Lip(side, z + dz) - side * Range(.07f, reach * .53f);
                    Vector3 p = new Vector3(x, Water + Range(.09f, .36f), z + dz);
                    Shelf(p, Water - 1.12f, size, size * Range(.61f, 1.41f), pitch, feldspar, .83f);
                }
                if (fan > .44f)
                {
                    Sedges(toe, Range(.26f, .78f));
                    Shingle(side, z, depth);
                }
            }
        }

        private void Outcrop(float x, float z, float r,bool tail)
        {
            // A flat fractured crown, a lower lip and a tail of drowned
            // offcuts. Tilt the laminae together along the local strike.
            float turn = Range(-.35f, .37f);
            bool low = r < .86f;
            float height = r * (low ? .24f : Range(.34f, .63f));
            var cap = new Vector3(x, Water + height, z);
            float length = r * (low ? .47f : Range(.62f, .99f));
            if (tail)
            {
                // Stretch the silt bar along the local current. Keep the
                // rock's head at the registered bow of its standing wave.
                float X(float at) => .5f*(Lip(-1,at,true)+Lip(1,at,true));
                turn=turn*.27f-Mathf.Atan2(X(z+3)-X(z-3),6);
                length*=1.47f;
                height*=.73f;
                cap.y=Water+height;
            }
            cap = Shelf(cap, Water - 4.2f, r, length, turn, 1.17f, low ? .14f : .91f, bar:true);
            if (r >= .88f) crown.CopyTo(planted, 0);
            Vector3 strike = ValleyMesh.Radial(turn);
            Vector3 along = new Vector3(-strike.z, 0, strike.x);
            Vector3 chip = cap - along * length * .76f + strike * r * Range(-.38f, .42f);
            chip.y = Water + (low ? -.12f : height * .56f);
            Shelf(chip, Water - 4.2f, r * .71f, length * .57f, turn, 1.1f, low ? 0 : .55f, bar:true);
            if (r >= .88f)
                Sedges(cap, tail ? Mathf.Min(.92f,r*.51f) : Mathf.Min(.39f, r * .29f));
            if (Mathf.Abs(z) > 90) return;
            for (int i = 0; i < 6; i++)
            {
                float size = Range(.12f, .36f) * r;
                Vector3 p = chip - along * (length * i * .27f) + strike * Range(-.9f, .88f) * r;
                p.y = Water - .09f - i * .073f;
                Shelf(p, Water - 4.2f, size, size * Range(.49f, 1.23f), turn, 1.17f, 0, bar:true);
            }
        }

        // Build clipped and weathered corners. The near-horizontal cap and
        // recessed base are independent of height, even on deeply rooted bars.
        private Vector3 Shelf(Vector3 centre, float bottom, float width, float length,
                           float yaw, float light, float moss, bool bar = false)
        {
            Vector3 axis = ValleyMesh.Radial(yaw);
            Vector3 cross = new Vector3(-axis.z, 0, axis.x);
            float bevel = Mathf.Min(.18f, Mathf.Min((centre.y - bottom) * .29f, width * .34f));
            float tilt = Range(-.14f, .13f);
            float roll = Range(-.18f, .2f);
            bool exposed = centre.y > Water && bottom < Water;
            bool splitFace = islands == null && centre.y > Water + 1.38f && centre.y - bottom > 1.24f;
            bool bank = islands == null && centre.y > Water;
            float rise = exposed ? Mathf.Min(bevel, (centre.y - Water) * .34f) : bevel;
            if (centre.y < Water) rise = Mathf.Min(rise, (Water - centre.y) * .54f);
            Color shale = new Color(.53f, .49f, .42f, 0) * light;
            Color lichen = new Color(.32f, .47f, .089f, 0);
            if (bank)
            {
                // Cooler grey weathering beneath the ochre cap. Wet feet
                // retain their scanned specular response in ValleySurface.
                shale *= Color.Lerp(new Color(.48f, .64f, .78f), new Color(.83f, .89f, .94f),
                                    Mathf.PerlinNoise(37 + centre.z * .69f, 12 + centre.y * .94f));
                lichen = new Color(.28f, .46f, .054f, 0);
                moss = Mathf.Lerp(.55f, 1, moss);
            }
            for (int i = 0; i < rim.Length; i++)
            {
                float theta = (i + Range(-.18f, .18f)) * (2 * Mathf.PI / rim.Length);
                Vector3 p = ValleyMesh.Radial(theta);
                float cut = Range(.88f, 1.03f) / Mathf.Lerp(1, Mathf.Max(Mathf.Abs(p.x), Mathf.Abs(p.z)), .65f);
                Vector3 ray = (axis * (width * p.x) + cross * (length * p.z)) * cut;
                float tip = Mathf.Clamp(p.x * tilt * width + p.z * roll * length, -rise, rise);
                crown[i] = centre + ray * Range(.69f, .88f) + Vector3.up * tip;
                rim[i] = centre + ray;
                rim[i].y = exposed && islands != null ? Water : centre.y + tip - rise * Range(.89f, 1.52f);
                foot[i] = centre + ray * Range(1.04f, 1.15f);
                foot[i].y = bottom;
                if (bar)
                {
                    // Keep the surveyed crown and wake. Under the surface
                    // a broken shelf spreads over the bed before the buried
                    // keel. Each corner follows its own bedding plane.
                    float run = Mathf.Min(width,.98f);
                    float fault = Mathf.PerlinNoise(31 + rim[i].x*1.8f, 42 + rim[i].z*1.8f);
                    float strike = (.48f+.52f*p.z)*(.51f+.49f*fault);
                    float spread = run*(.30f+.47f*strike+.31f*fault);
                    var along = ray.normalized;
                    joint[i] = rim[i] + along*(spread*Weather(.09f,.41f))
                        - Vector3.up*(.08f+run*(.18f+.31f*fault));
                    ledge[i] = joint[i] + along*spread
                        - Vector3.up*(.13f+run*Weather(.49f,.93f));
                    // The drowned joint spreads into the bed. Returning
                    // to the dry core below it exposes an inverted lip.
                    var toe = ledge[i]+along*spread*.32f;
                    foot[i] = new Vector3(toe.x,bottom,toe.z);
                }
                else if (splitFace)
                {
                    // Keep the whole foot-to-ledge quad used in the water
                    // outline. Break back the dry section along inclined
                    // joints, letting some vanish into the face.
                    float level = .51f + .14f * Mathf.Sin(.71f * rim[i].z + .58f * rim[i].x);
                    ledge[i] = Vector3.Lerp(foot[i], rim[i], level);
                    float wear = Mathf.PerlinNoise(rim[i].x * 1.33f + 13, rim[i].z * 1.17f + 74);
                    float open = Mathf.SmoothStep(0, 1, (wear - .34f) * 2.56f);
                    joint[i] = ledge[i] - ray * (.013f + .27f * open)
                               + Vector3.up * (.03f + .19f * open);
                    float setback = Weather(.055f, .24f) + .16f * open;
                    float loss = Mathf.Min((rim[i].y - joint[i].y) * .57f,
                                           setback * (1.1f + .66f * p.z));
                    rim[i] -= ray * setback + Vector3.up * loss;
                    crown[i] -= ray * (.83f * setback) + Vector3.up * (loss * Weather(.33f, .92f));
                }
                else if (bank)
                {
                    // Low benches retain the original rim right down to
                    // the splash line. Vary only the dry bevel above it.
                    crown[i] -= ray * Weather(-.045f, .23f);
                    crown[i].y += Weather(-.25f, .89f) * (crown[i].y - rim[i].y);
                }
            }
            bool landing = bank && ValleyTerrain.PermitCut(centre.z, width + length, survey);
            if (landing || (clearIntake && bank && centre.x > 0 && Mathf.Abs(centre.z - ValleyTerrain.IntakeZ) < 6))
            {
                // Check the actual fractured rings after every original
                // random draw. Use the same dry cut under the surveyed
                // landing as under the stair. Detached bars stay untouched.
                var bounds = new Bounds(centre, Vector3.zero);
                for (int i = 0; i < rim.Length; i++)
                {
                    bounds.Encapsulate(foot[i]);
                    if (splitFace)
                    {
                        bounds.Encapsulate(ledge[i]);
                        bounds.Encapsulate(joint[i]);
                    }
                    bounds.Encapsulate(rim[i]);
                    bounds.Encapsulate(crown[i]);
                }
                float bed = landing ? ValleyTerrain.PermitBed : ValleyTerrain.IntakeBed;
                if (bounds.max.y > bed && (landing
                    ? ValleyTerrain.PermitCut(bounds.center.z, bounds.extents.z, survey)
                    : bounds.max.z >= ValleyTerrain.IntakeZ - ValleyTerrain.IntakeHalfWidth &&
                    bounds.min.z <= ValleyTerrain.IntakeZ + ValleyTerrain.IntakeHalfWidth &&
                    bounds.min.x <= ValleyTerrain.IntakeHead + .05f && bounds.max.x >= ValleyTerrain.IntakeHead - 3.85f))
                {
                    // The same affine map about the water plane on every
                    // point preserves the crossing of every submerged edge.
                    float scale = (bed - Water) / (bounds.max.y - Water);
                    float Cut(float y) => Water + scale * (y - Water);
                    centre.y = Cut(centre.y);
                    for (int i = 0; i < rim.Length; i++)
                    {
                        foot[i].y = Cut(foot[i].y);
                        if (splitFace)
                        {
                            ledge[i].y = Cut(ledge[i].y);
                            joint[i].y = Cut(joint[i].y);
                        }
                        rim[i].y = Cut(rim[i].y);
                        crown[i].y = Cut(crown[i].y);
                    }
                }
            }
            if (exposed) islands?.Island(rim);
            Color cap = Color.Lerp(shale, lichen, moss * .78f);
            int peak = stone.Add(centre, Vector3.up, cap);
            for (int i = 0; i < rim.Length; i++)
            {
                int j = (i + 1) % rim.Length;
                Vector3 a = rim[i], b = rim[j], c = crown[j], d = crown[i];
                Vector3 face = Vector3.Cross(a - foot[i], b - a).normalized;
                Vector3 normal = Vector3.Cross(d - a, b - a).normalized;
                float damp = Mathf.PerlinNoise(a.x * 1.7f + 31, a.z * 1.32f - a.y * .8f + 43);
                float patch = moss * Mathf.SmoothStep(0, 1, (damp - .25f) * 2.15f);
                Color flank = shale * Range(.66f, .97f);
                if (bank)
                {
                    patch = moss * Mathf.SmoothStep(0, 1, (damp - .23f) * 3.15f);
                    flank = Color.Lerp(flank, lichen, patch * .38f);
                }
                Color edge = Color.Lerp(shale, lichen, patch);
                Color split = flank * .43f;
                if (bar)
                {
                    // Split at the weathered edge. Keep the silt on top of
                    // the drowned shelves and the shadow below the lip.
                    int Drowned(Vector3 p,Vector3 n,Color color) =>
                        stone.Add(p,n,color,new Vector4(0,0,Water-p.y,22));
                    // Roll the submerged shoulder into the bed without
                    // the two extra hard lighting seams of a cut block.
                    // Adjacent sides share a normal and colour at each toe.
                    Vector3 Round(int k,float rise)
                    {
                        var ray = ledge[k]-centre;
                        ray.y = 0;
                        return (ray.normalized + Vector3.up*rise).normalized;
                    }
                    void Tier(Vector3[] lower,Vector3[] upper,Color toe,Color lip,float low,float high)
                    {
                        stone.Face(Drowned(lower[i],Round(i,low),toe),Drowned(upper[i],Round(i,high),lip),
                                   Drowned(upper[j],Round(j,high),lip),Drowned(lower[j],Round(j,low),toe));
                    }
                    Color grit = Color.Lerp(shale,new Color(.31f,.32f,.24f,0),.59f);
                    Tier(foot,ledge,grit*.53f,grit*.79f,.38f,.57f);
                    Tier(ledge,joint,grit*.79f,grit*.87f,.57f,.78f);
                    Tier(joint,rim,grit*.87f,flank,.78f,.18f);
                }
                else if (splitFace)
                {
                    Vector3 lowerNormal = Vector3.Cross(ledge[i] - foot[i], ledge[j] - ledge[i]).normalized;
                    Vector3 upperNormal = Vector3.Cross(a - joint[i], b - a).normalized;
                    int lower = stone.Add(ledge[i], lowerNormal, Color.Lerp(flank, edge, .57f));
                    int lowerEnd = stone.Add(ledge[j], lowerNormal, flank);
                    int inside = stone.Add(joint[i], upperNormal, split);
                    int insideEnd = stone.Add(joint[j], upperNormal, split);
                    stone.Face(stone.Add(foot[i], lowerNormal, split), lower, lowerEnd,
                               stone.Add(foot[j], lowerNormal, split));
                    stone.Face(lower, inside, insideEnd, lowerEnd);
                    stone.Face(inside, stone.Add(a, upperNormal, flank), stone.Add(b, upperNormal, flank), insideEnd);
                    Seam(ledge[i], ledge[j], centre, edge, flank);
                }
                else
                    stone.Face(stone.Add(foot[i], face, split), stone.Add(a, face, flank),
                               stone.Add(b, face, flank), stone.Add(foot[j], face, split));
                Vector3 up = Vector3.Lerp(normal, Vector3.up, .78f).normalized;
                int start = stone.Add(a, normal, Color.Lerp(flank, edge, .45f));
                int high = stone.Add(d, up, edge);
                int next = stone.Add(c, up, edge);
                int end = stone.Add(b, normal, Color.Lerp(flank, edge, .45f));
                stone.Face(start, high, next, end);
                stone.Face(peak, next, high);
                if (bank && width > .48f) Seam(a, b, centre, edge, flank);
            }
            return centre;
        }

        // Broken stone wedged into a seam. Each piece encloses a point on
        // an actual exposed edge. A second seed isolates this detail from
        // the bank layout, submerged stones and flow field.
        private void Seam(Vector3 a, Vector3 b, Vector3 centre, Color edge, Color flank)
        {
            if (centre.z < -26 || centre.z > 45) return;
            Vector3 outside = (a + b) * .5f - centre;
            outside.y = 0;
            outside.Normalize();
            if (outside.x * Mathf.Sign(centre.x) > -.09f) return;
            Vector3 direction = b - a;
            float length = direction.magnitude;
            if (length < .19f) return;
            float seep = Mathf.PerlinNoise(44 + a.z * 1.26f, 23 + a.y * 1.75f);
            if (seep < .27f) return;
            Vector3 tangent = direction / length;
            float reach = Mathf.Min(.45f, .52f * length);
            float patch = Mathf.SmoothStep(0, 1, (seep - .32f) * 3.68f);
            Color moss = Color.Lerp(edge, new Color(.24f, .39f, .047f, 0), patch);
            int fragments = weather.Next(2, 6);
            for (int i = 0; i < fragments; i++)
            {
                float t = (i + Weather(.08f, .93f)) / fragments;
                Vector3 anchor = Vector3.Lerp(a, b, t);
                float size = reach * Weather(.37f, 1.12f);
                size = Mathf.Min(size, (anchor.y - Water - .075f) * .72f);
                float drain = anchor.x > 0 ? 16.7f : 9.36f;
                if (size < .054f || Span(anchor.z) < 5.73f + size ||
                    Mathf.Abs(anchor.z - drain) < 1.15f + size) continue;
                Vector3 run = tangent * size;
                Vector3 face = outside * size * Weather(.45f, 1.03f);
                Vector3 tip = anchor + Vector3.up * size * Weather(.14f, .58f)
                                     + run * Weather(-.28f, .41f);
                Vector3 toe = anchor - Vector3.up * size * Weather(.55f, 1.06f) - face * .23f;
                int top = stone.Add(tip, Vector3.up, moss);
                int basePoint = stone.Add(toe, outside, flank * .48f);
                int first = -1, previous = -1;
                Vector3 front = anchor;
                for (int k = 0; k < 7; k++)
                {
                    float angle = k * Mathf.PI * (2f / 7);
                    Vector3 delta = (face * Mathf.Cos(angle) + run * Mathf.Sin(angle)) * Weather(.67f, 1.15f);
                    Vector3 point = anchor + delta + Vector3.up * Weather(-.3f, .04f) * size;
                    point.y = Mathf.Max(Water + .065f, point.y);
                    Vector3 n = (delta.normalized + Vector3.up * Weather(.07f, .49f)).normalized;
                    int next = stone.Add(point, n, Color.Lerp(flank, moss, Weather(.09f, .76f)));
                    if (k == 0) { first = next; front = point; }
                    else
                    {
                        stone.Face(top, next, previous);
                        stone.Face(basePoint, previous, next);
                    }
                    previous = next;
                }
                stone.Face(top, first, previous);
                stone.Face(basePoint, previous, first);
                if (patch < .22f || Weather(0, 1) > .74f || size < .11f) continue;
                // Roots start inside a solid chip along its top-to-front
                // edge, with short pinned leaves leaning over the lip.
                for (int blade = 0; blade < 13; blade++)
                {
                    Vector3 root = Vector3.Lerp(Vector3.Lerp(tip, front, Weather(.18f, .87f)), anchor, .14f);
                    Vector3 bend = outside * Weather(.03f, .16f) + tangent * Weather(-.12f, .12f);
                    float high = Weather(.071f, .26f);
                    leaves.Blade(root, root + bend * .37f + Vector3.up * (high * .82f),
                        tangent * Weather(.004f, .011f), root + bend + Vector3.up * high,
                        0x465029, blade < 3 ? 0xb2a363u : 0x8da347u, .16f);
                }
            }
        }

        private void Shingle(int side, float z, float scatter)
        {
            int count = random.Next(9, 21);
            for (int i = 0; i < count; i++)
            {
                float row = z + Range(-.89f, .58f) * scatter;
                float west = Lip(-1, row), east = Lip(1, row);
                float x = (side < 0 ? west : east) - side * Range(.49f, 1.86f);
                Pebble(x, row, west, east);
            }
        }

        private void Pebble(float x, float z, float west, float east)
        {
            float radius = Range(.058f, .22f);
            float height = Water - Depth(x, z, west, east);
            var p = new Vector3(x, Mathf.Min(Water - .06f, height + .47f * radius), z);
            Shelf(p, height - .29f, radius, radius * Range(.43f, .97f),
                  Range(-.59f, .31f), Range(.8f, 1.36f), 0);
        }

        private void Sedges(Vector3 cap, float height)
        {
            // Tucked under the lip to keep roots firmly planted. Wind comes
            // from the existing wind-break shader, with less flex at the base.
            int tufts = random.Next(4, 11);
            for (int i = 0; i < tufts; i++)
            {
                // Use a point on the final cap triangle even on the sloping
                // skerries. Keep the two layout draws so downstream shelves,
                // shoreline samples and channel obstacles do not change.
                int sector = islands == null ? (cap.x > 0 ? 3 : 8) + i % 3 : 4 * i;
                Vector3 edge = Vector3.Lerp(planted[sector % planted.Length],
                    planted[(sector + 1) % planted.Length], Range(.08f, .92f));
                Vector3 root = Vector3.Lerp(cap, edge, Range(.23f, .78f)) - Vector3.up * .051f;
                float high = height * Range(.57f, 1.14f);
                for (int j = 0; j < 8; j++)
                {
                    Vector3 axis = ValleyMesh.Radial(Range(0, 6.28f));
                    Vector3 half = new Vector3(-axis.z, 0, axis.x) * Range(.009f, .024f);
                    if (islands == null) half *= .54f;
                    Vector3 bend = axis * (high * Range(.18f, .85f));
                    Vector3 up = Vector3.up * (.12f + high * Range(.43f, 1.03f));
                    Vector3 mid = root + up * .69f + bend * .34f;
                    leaves.Blade(root, mid, half, root + up + bend, 0x3b4925,
                                 j < 2 ? 0xcab766u : 0x9bb85du, .27f);
                }
            }
        }
    }
}
