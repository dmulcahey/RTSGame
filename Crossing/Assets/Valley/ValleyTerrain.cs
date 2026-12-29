#nullable enable
using System.Collections.Generic;
using UnityEngine;
using Random = System.Random;

namespace Crossing
{
    // The channel follows the inside seam. Only the stone outcrops support
    // walkers on the outcrops. Tree crowns do not affect elevation.
    internal static partial class ValleyTerrain
    {
        internal const float Extent = 6200;
        private const float Bank = RidgeMap.ThirdHalf*.001f;
        private const int TileDepth = 50, GridPitch = RidgeMap.ReliefPitch / 1000, TerraceBlend = 36;
        private const int WestEdge = 88, SouthEdge = -48, NorthEdge = 68;

        // Only surveyed field reaches require a prepared lip. The public
        // upstream crossing carries individual bearings on measured ground.
        internal const float PermitBed = -.89f;
        internal static bool PermitCut(float z, float margin = 0, RidgeMap? survey = null)
        {
            const float steel = RidgeMap.BridgeHalfWidth*.001f;
            if (survey != null)
            {
                if (survey.FreePlacement)
                {
                    // Enclose the last legal landing at each side of the
                    // reach, including the row bracketing an odd-metre end.
                    var lower = survey.BridgeShores[0];
                    return z + margin >= (survey.MainY-lower.Max)*.001f - GridPitch*.5f &&
                           z - margin <= (survey.MainY-lower.Min)*.001f + GridPitch*.5f;
                }
                bool Covers((int Min, int Max) band) =>
                    z + margin >= (survey.MainY - band.Max)*.001f - steel &&
                    z - margin <= (survey.MainY - band.Min)*.001f + steel;
                if (Covers(survey.BridgeBand(RidgeMap.NorthSite)) ||
                    Covers(survey.BridgeBand(RidgeMap.SouthSite)) ||
                    Covers(survey.BridgeBand(2))) return true;
            }
            return survey!=null && Mathf.Abs(z)<=steel+margin;
        }

        public readonly struct Outcrop
        {
            public readonly string Name;
            public readonly ValleyMesh Stone;
            public readonly ValleyMesh Canopy;

            public Outcrop(string name, ValleyMesh stone, ValleyMesh canopy)
            {
                Name = name;
                Stone = stone;
                Canopy = canopy;
            }
        }

        private readonly struct Site
        {
            public readonly string Name;
            public readonly float X, Z, Width, Depth, Height;
            public readonly int Trees;
            public Site(string name, float x, float z, float width, float depth, float height, int trees)
            {
                Name = name;
                X = x;
                Z = z;
                Width = width;
                Depth = depth;
                Height = height;
                Trees = trees;
            }
        }

        // Leave the east exit, reserve lanes and both approaches clear.
        // Layer the two flanks at different depths beyond the relay.
        private static readonly Site[] Sites =
        {
            new Site("West spur", -50, -19.6f, 6.1f, 4.5f, 3.1f, 5),
            new Site("Broken shelf", -25, -20.2f, 8.1f, 3.8f, 2.2f, 4),
            new Site("East cut", 18, -18.1f, 5.6f, 4.2f, 2.5f, 3),
            new Site("Fir stand", 46, -20.5f, 10, 5.5f, 3.5f, 7),
            new Site("Drift", -54, 12.3f, 6.5f, 4.4f, 2.6f, 5),
            new Site("Old scar", 56, 11, 5.6f, 5.5f, 2, 4),
            new Site("Northwest bluff", -36, 42, 18.2f, 8.4f, 6.3f, 14),
            new Site("Switchback", 24.5f, 42, 10.5f, 7.7f, 4.2f, 9),
            new Site("West moraine", -105, 44, 25, 34, 14, 17),
            new Site("East moraine", 97, -32, 19, 31, 10, 15),
            new Site("Cutting", 76, 14, 11, 6, 4.3f, 8),
            new Site("Fir hollow", 57, 51, 21, 13, 12, 24),
            new Site("Relay shoulder", 97, 63, 24, 25, 17, 35),
            new Site("Upper valley", 60, 107, 43, 42, 31, 24),
            new Site("Talus", 118, 2, 15, 19, 14, 21),
            new Site("East divide", 164, 49, 39, 85, 37, 29),
            new Site("North saddle", 135, 119, 56, 43, 42, 14)
        };

        // Only the sites vary. Reuse the outcrop and canopy builders from
        // the bridge approach inside the survey's inflated obstacle footprint.
        // The lasting break and the observed spall meet on this cut face.
        internal static float StumpHeight(float height) => Mathf.Clamp(height * .083f, .26f, .54f);

        // Metres in the same frame as the former tree. The caller supplies
        // a surveyed socket and the local supporting plane. The bark on a
        // live tree and this cut both use the field-works bark channel.
        internal static class Slash
        {
            private static float Draw(int key,int i) =>
                (PlantMix(unchecked((uint)key),i)>>8)*(1f/16777216);

            // A flake has a snapped heel, two different shoulders and a
            // tapered end. Shared construction for wood, needles and clods.
            private static void Flake(ValleyMesh mesh,Vector3 heel,Vector3 tip,Vector3 wing,
                Vector3 crest,uint light,uint dark)
            {
                var a=Vector3.Lerp(heel,tip,.26f)+wing;
                var b=Vector3.Lerp(heel,tip,.48f)-wing*.74f;
                var c=Vector3.Lerp(heel,tip,.36f)+crest;
                mesh.Triangle(heel,c,a,light);
                mesh.Triangle(a,c,tip,light);
                mesh.Triangle(tip,c,b,dark);
                mesh.Triangle(b,c,heel,dark);
            }

            internal static void Stump(ValleyMesh mesh,Vector3 root,Vector3 up,
                Vector3 fall,float height,int key,bool near)
            {
                float rise=Mathf.Min(StumpHeight(height),height*.22f);
                float bark=Mathf.Min(rise*.65f,Mathf.Clamp(height*.024f,.061f,.32f));
                var top=root+Vector3.up*rise;
                var forward=new Vector3(fall.x,0,fall.z).normalized;
                var across=Vector3.Cross(Vector3.up,forward);
                if(near)
                    RidgeGrove.Limb(mesh,root-Vector3.up*bark,top,bark,.79f,key);
                else
                    mesh.Pipe(root-Vector3.up*bark,top,bark*1.22f,0x03695239u,7,.61f,false);

                // The cut is level. Only the foot of the flare follows
                // the slope, so a bank does not turn the stump sideways.
                int feet=near ? 5 : 3;
                for(int j=0;j<feet;j++)
                {
                    float t=(j+.55f*Draw(key,10+j))*2*Mathf.PI/feet;
                    var direction=forward*Mathf.Cos(t)+across*Mathf.Sin(t);
                    var offset=direction*bark*(1.54f+1.47f*Draw(key,20+j));
                    offset.y=-Vector3.Dot(up,offset)/up.y;
                    mesh.Pipe(Vector3.Lerp(root,top,.43f+.30f*Draw(key,j)),root+offset-.055f*up,
                        bark*.53f,j%2==0 ? 0x03523c2bu : 0x03776146u,near ? 6 : 4,.17f,false);
                }

                // A narrow dark cambium encloses fresh sapwood. Successive
                // eccentric growth rings tighten on the compression side.
                int sides=near ? 16 : 7;
                int rings=near ? 7 : 2;
                var centre=top+Vector3.up*.004f;
                Color32 Grain(byte r,byte g,byte b) => ((Color)new Color32(r,g,b,0)).linear;
                int heart=mesh.Add(centre+forward*(bark*.113f),Vector3.up,Grain(130,78,43));
                for(int band=1;band<=rings;band++)
                {
                    float f=band/(float)rings;
                    float width=bark*.741f*f;
                    var tint=band==rings ? Grain(100,64,41) :
                        band==rings-1 ? Grain(239,199,136) :
                        band%2==0 ? Grain(165,106,58) : Grain(215,162,93);
                    int first=mesh.VertexCount;
                    for(int k=0;k<sides;k++)
                    {
                        float a=k*2*Mathf.PI/sides;
                        var radial=forward*Mathf.Cos(a)+across*Mathf.Sin(a);
                        var p=centre+forward*(bark*.113f*(1-f))+
                            radial*(width*(.954f+.066f*Draw(key,42+k)));
                        int at=mesh.Add(p,Vector3.up,tint);
                        int next=first+(k+1)%sides;
                        if(band==1) mesh.Face(heart,at,next);
                        else mesh.Face(at-sides,at,next,next-sides);
                    }
                }
                if(!near) return;
                // The torn hinge belongs on the back of the cut. Keep
                // small splinters largely below the width of the stump.
                for(int k=-1;k<=1;k++)
                {
                    var p=centre+bark*(across*(k*.247f)-forward*.57f);
                    mesh.Pipe(p-Vector3.up*(bark*.29f),
                        p+bark*(Vector3.up*(.22f+.65f*Draw(key,61+k))-forward*.24f),
                        bark*.127f,k==0 ? 0xdaa868u : 0xb17842u,4,.13f);
                }
                var start=centre+Vector3.up*.002f;
                var lip=start+forward*(bark*.69f);
                mesh.Triangle(lip+across*(bark*.039f),start+forward*(bark*.071f),
                    lip-across*(bark*.023f),0x603d28u);
            }

            // The older end beds into disturbed earth. Resolve both ends
            // on the surface before drawing a broken limb across the slope.
            internal static void Windrow(ValleyMesh mesh,Vector3 start,Vector3 end,
                Vector3 up,int key,bool limb,bool near)
            {
                Vector3 delta=end-start;
                float length=delta.magnitude;
                var along=delta/length;
                var across=Vector3.Cross(up,along).normalized;
                float width=Mathf.Min(.31f,length*.28f)*(.72f+.35f*Draw(key,71));
                // Torn sod on the shoulder exposes dark loam and curls a
                // lighter fringe of roots into the scatter. Low uneven
                // pieces leave the actual tread visible between them.
                for(int k=0;k<3;k++)
                {
                    float t=.09f+.21f*k;
                    var heel=start+delta*t+across*width*(Draw(key,79+k)-.5f);
                    Flake(mesh,heel-.024f*up,heel+delta*.42f-up*.017f,across*width,
                        up*(.039f+.044f*Draw(key,86+k)),k==1 ? 0x694731u : 0x533d2cu,0x382b25u);
                }
                if(limb)
                {
                    float r=Mathf.Min(.088f,.058f*length);
                    var a=start+up*(.68f*r);
                    var b=end+up*(.32f*r);
                    var joint=Vector3.Lerp(a,b,.52f)+across*(.075f*length)+up*(r*.71f);
                    mesh.Pipe(a,joint,r,0x0368513du,near ? 7 : 5,.75f);
                    mesh.Pipe(joint,b,r*.73f,0x03583c2bu,near ? 7 : 5,.22f);
                    mesh.Pipe(joint,joint+length*(along*.29f+across*.26f)-up*(r*.33f),
                        r*.46f,0x0372583eu,5,.16f);
                    if(near)
                        mesh.Pipe(a-along*.007f,a,r*.79f,0xd9a86du,7);
                }
                int pieces=near ? 18 : 5;
                for(int k=0;k<pieces;k++)
                {
                    bool needle=k>=10;
                    float t=Draw(key,94+k);
                    var p=start+delta*(.1f+.72f*t)+across*width*(Draw(key,117+k)*2.37f-1.16f);
                    float l=(needle ? .064f : .079f)+Draw(key,140+k)*(needle ? .051f : .16f);
                    var axis=(along+across*(4*Draw(key,161+k)-2)).normalized;
                    var wing=Vector3.Cross(up,axis).normalized*(l*(needle ? .055f : .185f));
                    uint chip=k%3==0 ? 0xdead6du : k%3==1 ? 0xa67341u : 0xc18d55u;
                    Flake(mesh,p-up*.007f,p+axis*l,wing,up*(needle ? .020f : .034f),
                        needle ? 0x797340u : chip,needle ? 0x4f4d30u : 0x795537u);
                }
            }
        }

        public static Outcrop Approach(RidgeMap map, int seat, int index)
        {
            var centre=map.Cover(seat,index);
            int seed=map.Dress(seat)+index*7517;
            var site=new Site($"Bank {seat} | cut {index}",(centre.X-RidgeLayout.OriginX)*.001f,
                (map.MainY-centre.Y)*.001f,(centre.Width-1150)*.00082f,(centre.Depth-1150)*.00084f,
                2.4f+Mathf.Abs(seed%17)*.092f,5+Mathf.Abs(seed%7));
            // Cutting removes the entire canopy. Only rock and the low root flare remain.
            var crop=new Landscape(new ValleyMesh(),seed,true).Ridge(site,linkedTrees:true);
            crop.Stone.ConformToShelf(map);
            crop.Canopy.ConformToShelf(map);
            return crop;
        }

        // The paired meshes keep their authored scale and LOD pivots.
        internal static void Crown(ValleyMesh wood, ValleyMesh leaves, Vector3 foot,
                                  int type, float height, float angle, float spread)
        {
            var (name, original, _) = RidgeEast.TreeDesign(type);
            var pose = Matrix4x4.TRS(foot,Quaternion.Euler(0,angle,0),
                new Vector3(spread,1,spread)*(height/original));
            wood.AddStand(name+"Wood",pose);
            leaves.AddStand(name+"Leaf",pose);
        }

        // The same seeded wet hollows that tint open meadow polygons inform
        // the planted clusters. Coordinates are local metres, never seat intel.
        private static float Hollow(int seed, float x, float z) =>
            Mathf.PerlinNoise(87 + (seed % 173) + .033f*x + .019f*z,
                              42 + (seed % 257) + .044f*z - .028f*x);

        // A patch owns eight by eight existing holdings on one bank, numbered
        // outwards and northwards from the survey grid origin, in millimetres.
        private const int HoldingPitch=4200, VergeSpan=8*HoldingPitch;

        // Patch ownership follows the seed cell. A clump may cross its cell edge.
        // Seed zero reproduces the full map contribution from these cells.
        public static ValleyMesh Verges(RidgeMap map, Habitat habitat,
            (int Bank,int Column,int Row,int Seed)? patch=null)
        {
            int origin=RidgeLayout.SouthY-map.Bottom;
            int limit=map.NorthEnd;
            if (patch is { } area)
            {
                if ((uint)area.Bank>=RidgeMap.Banks ||
                    (uint)area.Column>(map.LandMargin-RidgeMap.ReliefShoe-1)/VergeSpan ||
                    (uint)area.Row>(limit-origin-1)/VergeSpan)
                    throw new System.ArgumentOutOfRangeException(nameof(patch));
                // Discard mutable occupation, damage and seat knowledge.
                map=map.FreePlacement ? map.Survey.WithSites(System.Array.Empty<RidgeSite>()) : map.Survey;
            }
            var leaves = new ValleyMesh();
            for (int bank = 0; bank < RidgeMap.Banks; bank++)
            {
                if (patch.HasValue && bank!=patch.Value.Bank) continue;
                // Sow from soil, shade and exposure across both slopes.
                var lawn=new FieldPlan(map,bank,habitat);
                SowMeadow(map,bank,leaves,lawn,patch);
            }
            // The full terrain owns this shadowed stand. Repainting an
            // individual patch must not seed the same watershed again.
            if (!patch.HasValue) RidgeGrove.HighlandStand(map.Survey,leaves);
            return leaves;
        }

        // Open ground has a lower, wind-pruned rim around a sheltered heart.
        // Use the shorter stock patrol as a public art reference, independent
        // of the occupying side, live units, player or camera. The plants are
        // authored at different heights, so compare their full LOD envelopes.
        private static readonly float MeadowRise = Mathf.Min(
            RidgeScale.For(Side.Custodians,Hull.Patrol).HeightM,
            RidgeScale.For(Side.FarShore,Hull.Patrol).HeightM);

        internal static Vector3 MeadowCrown(string key,Vector3 size,float shelter)
        {
            float rise=PlantEnvelope(key).Rise*size.y;
            float room=MeadowRise*(.5f+.5f*shelter);
            if (rise+rise<=room) return size;
            // Roll off above half height without clipping the tops to a
            // single plane. Taper area with height to avoid flattened fans.
            float ratio=room/(rise+rise);
            float gain=ratio*(2-ratio);
            float span=Mathf.Sqrt(gain);
            return new Vector3(size.x*span,size.y*gain,size.z*span);
        }

        public static IEnumerable<Outcrop> Outcrops(bool ridge = false)
        {
            for (int i = 0; i < Sites.Length; i++)
            {
                Site site = Sites[i];
                // Ridge housing occupies the former mounds and the approaches
                // need uninterrupted walkable ground. Keep the two flanking spurs.
                if (ridge && site.Name != "Drift" && site.Name != "Old scar") continue;
                if (ridge && site.Name == "Old scar")
                    site = new Site(site.Name, 53, 12, 4, 4, 2, 4);
                var grove = new Landscape(new ValleyMesh(), 7237 + i * 911);
                yield return grove.Ridge(site);
            }
        }

        // Both the fine bank and the coarse divide end on this radial
        // lattice. Keep the join inside the surveyed water on each side.
        private const int DividePitch = 4*GridPitch;
        internal static int FlankLimit(RidgeMap? map)
        {
            if (map==null) return EstuaryFlank;
            const int pitch = DividePitch*1000;
            return map.Margin-(map.Margin-RidgeMap.ThirdHalf)%pitch;
        }

        // The two inner 80 m tiles carry the channel and its approaches.
        // Continue in 160 m strips, shortening the last at the divide.
        private const int InnerWidth=40*GridPitch;
        private static int StripStart(int column) =>
            RidgeMap.ThirdHalf/1000 + InnerWidth*(column<2 ? column : 2*(column-1));

        // Keep the signed station through the last, possibly partial tile.
        // ShelfTop derives from NorthEnd, including the full Inlet basin.
        private static int SurveyReach(RidgeMap map) => map.MainY-map.ShelfTop;

        // Every tile follows the same live survey, including the gorge
        // south of the crossing. Keep the upper tiles in their original
        // order and append the lower gorge to the same landscape lifetime.
        public static IEnumerable<Outcrop> Hinterland(RidgeMap shelf)
        {
            Outcrop Tile(int side,int column,int row)
            {
                var land=new Landscape(new ValleyMesh(),21743+side*701+row*31+column*537,true);
                return land.Foothills(side,column,row,shelf);
            }
            const int step=TileDepth*GridPitch;
            const int rearRows=(int)DivideReach/step;
            int frontRows=(SurveyReach(shelf)+step*1000-1)/(step*1000);
            foreach(int side in new[]{-1,1})
            for(int column=0;StripStart(column)*1000<FlankLimit(shelf);column++)
            for(int row=column<2 ? 0 : -rearRows;row<frontRows;row++)
            {
                if(StripStart(column)*1000>=shelf.LandMargin && row*step*1000>=shelf.MainY-shelf.Bottom)
                    continue;
                yield return Tile(side,column,row);
            }
            foreach(int side in new[]{-1,1})
            for(int column=0;column<2;column++)
            for(int row=-rearRows;row<0;row++)
                yield return Tile(side,column,row);
        }

        // These grades feed the rendered floor and its picking collider.
        // At a full blend the rated height must survive bit for bit, even
        // when subtracting the natural height would discard low bits.
        internal static float BlendHeight(float natural, float target, float grade) =>
            grade <= 0 ? natural : grade >= 1 ? target :
            (float)(natural + ((double)target - natural) * grade);

        private static float Smooth(float lo, float hi, float value)
        {
            float t = Mathf.Clamp01((value - lo) / (hi - lo));
            return t * t * (3 - 2 * t);
        }

        private static float RescueRoad(float z) =>
            Mathf.Min(Mathf.Abs(z),Mathf.Abs(z-ValleyWorks.RescueStation));

        // Match the inset strips of paving in the material. The verge follows
        // the actual alignments, including the off-center staging and relay pads.
        private static float Verge(float x, float z)
        {
            float east = Mathf.Abs(x);
            float bend = Mathf.Max(0, east - 51);
            float road = RescueRoad(z - bend * bend * .0038f) - 4.85f;
            float bypass = Mathf.Max(Mathf.Abs(east - 18.5f) - 3.35f, Mathf.Abs(z - 13) - 13);
            float k = Mathf.Clamp01(.5f + (road - bypass) / 6);
            float merge = Mathf.Lerp(road, bypass, k) - 3 * k * (1 - k);
            float apron = new Vector2(.83f * (x + 25), z + 4).magnitude - 6.4f;
            float depot = new Vector2(x - 32, z + 7).magnitude - 6.5f;
            return Mathf.Min(merge, Mathf.Min(apron, depot));
        }

        private static float Meadow(float x, float z)
        {
            float sweep = Mathf.PerlinNoise(37 + .071f * x, 41 + .069f * z);
            float broad = Mathf.PerlinNoise(54 + .052f * x + sweep * .28f, 18 + .13f * z + sweep);
            float fine = Mathf.PerlinNoise(127 + .35f * x, 83 + .43f * z);
            return Smooth(.28f, .677f, broad * .86f + fine * .14f);
        }

        private static Color32 ApronTint(float x, float z)
        {
            float edge = Verge(x, z);
            float moisture = Meadow(x, z);
            // Lichen and fines collect in slivers between the pavement and
            // exposed granite. This mask modulates the scan in linear space.
            var dry = new Color(.97f, .858f, .77f, 0);
            var moss = new Color(.35f, .673f, .562f, 0);
            var wet = new Color(.47f, .555f, .592f, 0);
            Color soil = Color.Lerp(dry, moss, moisture);
            soil = Color.Lerp(soil, wet, 1 - Smooth(.3f, 4.1f, Mathf.Abs(x) - Bank));
            float occlusion = .71f + .29f * Smooth(-.18f, 1.52f, Mathf.Abs(edge));
            occlusion *= 1 - .21f * moisture * Smooth(.11f, .93f, edge);
            for (int i = 0; i < Sites.Length; i++)
            {
                Site s = Sites[i];
                if (s.Height > 9) continue;
                float dx = (x - s.X) / s.Width, dz = (z - s.Z) / s.Depth;
                occlusion *= .63f + .37f * Smooth(.28f, 1.58f, dx * dx + dz * dz);
            }
            Color tint = Color.Lerp(new Color(1, 1, 1, 0), soil, Smooth(-.41f, .57f, edge)) * occlusion;
            float fade = Mathf.Min(WestEdge - Mathf.Abs(x), Mathf.Min(z - SouthEdge, NorthEdge - z));
            return Color.Lerp(new Color(1, 1, 1, 0), tint, Smooth(0, 9, fade));
        }

        // Continue the same drowned valleys across the last two-metre
        // tile and the coarser divide. Positive distance runs up the bank.
        private const int SoundPitch=2*GridPitch;
        private static float RearBreak(RidgeMap map,float x,float z)
        {
            float end=(map.MainY-map.Bottom)*.001f;
            float twist=Mathf.PerlinNoise(51+x*.012f,69+z*.009f);
            float pocket=Mathf.PerlinNoise(12+.031f*x+twist,43+.017f*z-.006f*x);
            float arch=Mathf.PerlinNoise(25+.073f*x,31+.044f*z);
            return end-z-(8+27*twist+17*(pocket-.41f)+6*(arch-.5f));
        }
        private static float TidalReturn(RidgeMap map,float x,float z)
        {
            // Resolve the divide's exact edge on the denser adjoining tile.
            float Profile(float p)
            {
                float s=RearBreak(map,x,p);
                float vein=Mathf.PerlinNoise(37+x*.039f,46+.026f*p);
                float shelf=Mathf.PerlinNoise(16+.081f*x,52+.107f*p);
                float rock=Smooth(.22f,.82f,vein+.27f*(shelf-.5f));
                float shore=ValleyFall.Water+Mathf.Clamp(s,-29,25)*(.24f+.32f*rock);
                shore+=(3+9*rock)*Smooth(1,20,s)+2*(shelf-.5f)*Smooth(0,7,s);
                float away=(map.MainY-map.Bottom)*.001f-p;
                return BlendHeight(shore,ValleyFall.Water-17,Smooth(0,18,away));
            }
            float start=SoundPitch*Mathf.Floor(z/SoundPitch);
            return Mathf.Lerp(Profile(start),Profile(start+SoundPitch),(z-start)/SoundPitch);
        }

        // Beyond the surveyed edge, carry the last cross-section of
        // each headland into the sound along the local strike. The inner
        // tie stays on the surveyed terrace. Outward, channels retreat
        // into the rock and exposed ribs survive as separate low fingers.
        private static float ReturnShelf(RidgeMap map,float x,float z,float terrace,float d,float flank)
        {
            float r=Mathf.Abs(x),edge=map.LandMargin*.001f;
            if(r<=edge)return terrace;
            var strike=map.Geology;
            float reach=r-edge;
            float dip=strike.East*x+strike.North*z+strike.Along;
            float cross=strike.North*x-strike.East*z+strike.Across;
            float fold=Mathf.PerlinNoise(42+.009f*dip,33+.005f*cross);
            float joint=Mathf.PerlinNoise(15+.029f*dip,57+.012f*cross);
            float rib=Smooth(.22f,.79f,fold+.55f*(joint-.5f));
            float lag=Smooth(0,26,d);
            float sweep=d*lag*(.18f+.22f*Mathf.Sign(x)*strike.North+.31f*(fold-.5f));
            int station=RidgeLayout.OriginX+Mathf.RoundToInt(Mathf.Sign(x)*
                Mathf.Clamp(r+sweep,edge,flank)*1000);
            float grade=map.Coast.Bed(station,map.Bottom)*.001f;
            float exposed=Mathf.Max(0,grade-ValleyFall.Water);
            float reachEnd=37+71*rib+Mathf.Min(27,.75f*exposed)+16*(joint-.5f);
            float cut=Smooth(5,reachEnd,d);
            float ruin=lag*Smooth(0,9,exposed)*(5*(joint-.5f)+3*(fold-.5f));
            float shelf=BlendHeight(grade+ruin,ValleyFall.Water-11,cut);
            shelf=BlendHeight(shelf,TidalReturn(map,x,z),Smooth(flank-15,flank,r));
            return BlendHeight(terrace,shelf,Smooth(0,lag*(28+32*rib)+.5f,reach));
        }

        // Keep the lower river toe flush. A constant extension of the
        // survey's last row would extrude two parallel causeways down the
        // valley, even after clipping its middle to the moving current.
        private static float AlluvialBank(RidgeMap map,float x,float z,float terrace,float d)
        {
            float r=Mathf.Abs(x);
            if(r>=144)return terrace;
            float meander=RiverX(0,z);
            float distance=Mathf.Abs(x-meander);
            var stone=map.Geology;
            float along=stone.East*x+stone.North*z+stone.Along;
            float across=stone.North*x-stone.East*z+stone.Across;
            float bar=Mathf.PerlinNoise(36+.011f*along,54+.018f*across);
            float fold=Mathf.PerlinNoise(77+.041f*along,18+.022f*across);
            float fan=Smooth(22,58,distance);
            float outer=1-Smooth(SoundSpine+8,144,r);
            float shoal=fan*(3+12*bar+3*(fold-.5f));
            // Narrow scours can enter the surveyed tide sheet, never
            // pierce the dry shoulder that joins it to the wake mesh.
            float scour=Smooth(SoundSpine+GridPitch,83,r)*
                (1-Smooth(.21f,.59f,bar+.21f*(fold-.5f)));
            float h=BlendHeight(shoal,ValleyFall.Water-3,scour);
            return BlendHeight(terrace,h,outer*Smooth(0,58,d));
        }

        // Follow a fault between two displaced ends. Beyond the ends,
        // round off the bedding instead of extending an infinite contour.
        private static float TidalBar(float x,float y,float ax,float ay,float bx,float by,
            float root,float tip,float bow)
        {
            float dx=bx-ax,dy=by-ay,u=x-ax,v=y-ay;
            float t=Mathf.Clamp01((u*dx+v*dy)/(dx*dx+dy*dy));
            float bend=4*bow*t*(1-t);
            u-=dx*t;
            v-=dy*t+bend;
            return Mathf.Lerp(root,tip,t)-Mathf.Sqrt(u*u+v*v);
        }

        // A wave-cut bench crosses a much older, oblique rock mass.
        // Change the thickness and dip of that mass along the strike.
        // Only the washed foot follows the coast. A beach at the same
        // distance inland as a bluff must not acquire the same staircase.
        private static float RockSteps(RidgeMap.Bedrock rock,float x,float z,float bank,
            float relief,float fold,float joint,float chip,float strength)
        {
            if(strength<=0 || relief<=0 || bank<=0 || bank>=450)return relief;
            float along=x*rock.East+z*rock.North+rock.Along;
            float across=x*rock.North-z*rock.East+rock.Across;
            float s=along+92*(fold-.5f);
            float t=across+68*(fold-.5f)+24*(joint-.5f);
            float bedding=Mathf.PerlinNoise(61+.00176f*s-.00083f*t,113+.0043f*t);
            float crossing=Mathf.PerlinNoise(17+.00335f*s+.0012f*t,93+.00184f*t-.00055f*s);
            return ExposedBed(bank,relief,fold,joint,chip,bedding,crossing,strength);
        }

        // All heights and distances are metres above the tide. Erosion
        // acts on dry rock only, preserving the exact wet contact.
        private static float ExposedBed(float bank,float relief,float fold,float joint,
            float chip,float bedding,float crossing,float strength)
        {
            float resistance=.65f*bedding+.35f*crossing+.24f*(fold-.5f);
            float rock=Smooth(.32f,.73f,resistance);
            float glen=1-Smooth(.24f,.56f,crossing+.19f*(fold-.5f));
            float run=46+33*glen+19*(1-rock)+17*(fold-.5f);
            float bench=Smooth(1,run,bank);
            float bed=bank+113*(bedding-.48f)+53*(crossing-.49f)+18*(joint-.5f);
            float toe=Smooth(2,37+18*fold,bed);
            float strike=.74f*bedding+.26f*fold+.083f*(joint-.5f);
            float scarp=Smooth(.43f,.64f,strike+.21f*(crossing-.5f));
            float split=1-Smooth(.07f,.29f,Mathf.Abs(2*joint-.94f+.21f*(chip-.5f)));
            float exposure=Smooth(.38f,.74f,.61f*crossing+.39f*fold);
            float rib=Smooth(.52f,.74f,strike+.18f*(joint-.5f));
            float uplift=(10+31*exposure)*scarp+(13+36*rock)*rib;
            float shelf=toe*(4+12*rock+5*exposure);
            float talus=(6*(joint-.5f)+2.8f*(chip-.5f))*(.33f+.67f*rock);
            float shoulder=relief*(.73f+.16f*exposure-.28f*glen);
            shoulder+=shelf+uplift*(1-.27f*split)+talus;
            float h=Mathf.Max(Mathf.Min(relief,.088f*bank),shoulder);
            return BlendHeight(relief,h,strength*bench*(1-Smooth(188,450,bank)));
        }

        // The central meander stays on its own surveyed water strip.
        // Even at maximum bend the toe lies inside the two relief shoes.
        internal const int SoundSpine=2*RidgeMap.ReliefShoe/1000;
        internal const int SoundEnd=(int)DivideReach*4;
        internal const int OutletReach=76;
        internal static float OutletSpread(float z)=>Smooth(0,OutletReach,RiverBanks.Outlet-z);
        internal static float SouthernSound(RidgeMap map,float x,float z,float natural)
        {
            float rear=(map.MainY-map.Bottom)*.001f;
            float r=Mathf.Abs(x),d=rear-z;
            float flank=FlankLimit(map)/1000f;
            if(d<=0 || z<=-SoundEnd || r>=flank+460)return natural;
            float overhang=48+54*Smooth(62,160,-z)+358*Smooth(246,434,-z);
            if(r>=flank+overhang)return natural;
            float inland=map.LandMargin*.001f;
            // Preserve the actual surveyed shore and its first alluvial
            // terraces. Only far outside the chart does the sound take over.
            const float skirt=RidgeMap.TidalSkirt*.001f;
            if(d<skirt && r<flank)
            {
                float ground=map.Terrace(x,z);
                ground=r>inland ? ReturnShelf(map,x,z,ground,d,flank) :
                    AlluvialBank(map,x,z,ground,d);
                // Let the terrain beneath the meander resume gradually
                // where the off-chart survey ends, even at the inner toe
                // where the intertidal bank has no weight.
                natural=BlendHeight(ground,natural,Smooth(skirt-40,skirt,d));
            }
            if(d<=48)return natural;

            // The outlying bars continue the public watershed. A change
            // to the inner mesh split must not drag them towards the mouth.
            float edge=map.WatershedMargin*.001f;
            // Tidal bars follow one oblique fold. A long narrow arm runs
            // out from the mainland on one side. A staggered, eroded return
            // reaches back from the range on the other. Neither geometry nor
            // height is mirrored across the channel.
            int key=map.Dress(0)*31+map.Dress(1);
            float phase=31+(key%173)*.319f;
            float along=(key&1)==0 ? x : -x;
            float fold=Mathf.PerlinNoise(phase+along*.0034f,47+d*.0047f);
            float warp=Mathf.PerlinNoise(61+.0054f*along+.0027f*d,phase+.0073f*d);
            float u=along+93*(warp-.5f)+41*(fold-.5f);
            float v=d+78*(fold-.5f)+27*(warp-.5f);
            float joint=Mathf.PerlinNoise(phase+.013f*u,83+.021f*v+.004f*u);
            float chip=Mathf.PerlinNoise(58+.046f*u+.018f*v,17+.051f*v);
            // The same oblique fracture reaches the bank and its outlying
            // blocks. Drown different parts of the ridge on each survey.
            // Inputs are metres relative to the outlet, in exposed-bank space.
            var strike=map.Geology;
            float sheer=strike.North,fall=strike.East;
            float dip=strike.Along/975f,fault=strike.Across/975f;
            float rake=1+.29f*sheer-.12f*fall;
            float tide=Mathf.Clamp01((dip+.55f*fault+1.1f)*.46f);
            float trough=.43f+.16f*sheer;
            float cape=.74f+.12f*fall;
            float rise=302+142*fault;
            float outer=424+151*dip;
            // Break the exposed curtain behind a fork rather than lining up
            // a series of separate low bars parallel to the chart boundary.
            float bars=TidalBar(u,v,-(.13f+.071f*fall)*edge,50,-trough*edge,rise,119+38*dip,42,-79*sheer);
            bars=Mathf.Max(bars,TidalBar(u,v,-trough*edge,rise,-(trough+.14f)*edge,outer,
                63+39*fall,14+9*tide,42*dip));
            bars=Mathf.Max(bars,TidalBar(u,v,-.88f*edge,48,-cape*edge,191*rake,107-67*tide,27,-48));
            bars=Mathf.Max(bars,TidalBar(u,v,cape*edge,93+43*sheer,.52f*edge,264-85*fault,
                116-47*dip,22+27*fall,77*sheer));
            // Extend the exposed divide into one long sound, with the
            // near spur either calved off or still joined at the saddle.
            // A staggered counter-ridge comes down from the other side.
            float nose=(.24f+.17f*fall+.064f*fault)*edge;
            float low=536+101*dip-63*sheer;
            float jaw=(.73f+.14f*fault)*edge;
            float bar=TidalBar(u,v,nose,low,jaw,outer-71,158+47*sheer,67+43*tide,-118+81*fault);
            float rift=TidalBar(u,v,nose+(.13f+.12f*sheer)*edge,low-317,
                jaw-192,outer+81,65+42*fault,17+41*tide,76*dip);
            bars=Mathf.Max(bars,Mathf.Min(bar,-rift+31*(joint-.5f)));
            bars=Mathf.Max(bars,TidalBar(u,v,-(.94f-.08f*dip)*edge,562+134*fall,
                -(.69f+.13f*sheer)*edge,417-115*fault,146+71*sheer,48+37*fall,-85*tide));
            // An eroded saddle carries a tidal scour cut through the most
            // exposed beds, reaching back toward the promontory at high water.
            float chute=TidalBar(u,v,-(.24f+.11f*dip)*edge,9,-(.58f-.09f*sheer)*edge,431,13,71+27*dip,75*fault);
            bars=Mathf.Min(bars,-chute+29*(joint-.5f));
            bars=Mathf.Max(bars,TidalBar(u,v,-.68f*edge,1130,-(.17f+.12f*dip)*edge,
                721+135*fault,227,69+44*sheer,137*fall));
            bars=Mathf.Max(bars,TidalBar(u,v,.83f*edge,855,.54f*edge,686+140*sheer,
                137,49+28*fall,85*dip));
            bars=Mathf.Max(bars,TidalBar(u,v,1.09f*edge,490,.87f*edge,168,92,28,-61));
            // A second, discontinuous ridge runs across the drowned foot
            // of the great spur. Leave a sound behind its broken fingers.
            float foot=(-.58f+.09f*fall)*edge;
            float heel=(-.81f+.06f*sheer)*edge;
            float ledgeEnd=548+104*dip;
            float skerry=TidalBar(u,v,heel,ledgeEnd+106,foot,349+116*fault,63+15*sheer,29,55*fall);
            float block=TidalBar(u,v,foot+83,441+132*fault,foot+.13f*edge,ledgeEnd+46,
                71+21*dip,32+15*fall,-73*sheer);
            float cleft=TidalBar(u,v,heel-51,399,foot+62,572,32,61+22*sheer,68*dip);
            float stack=Mathf.Min(Mathf.Max(skerry,block),-cleft+21*(chip-.5f));
            bars=Mathf.Max(bars,stack);
            float fan=OutletSpread(z);
            // At the last wake row the river shoulder still has to meet the
            // central strip. Beyond it, stagger the exposed bar and the
            // sheltering spit instead of sinking a whole row in one sweep.
            float runout=RiverBanks.Outlet-z;
            float bankSide=Smooth(-43,54,along+27*(joint-.5f));
            float tail=OutletReach*(.52f+1.04f*bankSide+.18f*(warp-.5f)+.14f*fall);
            float centre=Smooth(0,Mathf.Min(OutletReach,tail),runout);
            float outwash=Mathf.Lerp(centre,Smooth(0,tail,runout),Smooth(35,56,r));
            float retreat=Mathf.Lerp(fan,outwash,1-Smooth(117,361,r));
            float bend=(79+55*tide)*Smooth(54,204,v)*(1-Smooth(203,389,v));
            // Splay the natural levee into intertidal fingers. Hold the
            // surveyed central throat through the last active wake row.
            float fanAxis=along-bend+27*(joint-.5f);
            float flare=Smooth(51,219,d);
            float levee=58+26*warp+27*fold-Mathf.Abs(fanAxis)+flare*(17+24*fall);
            levee-=retreat*(169+41*fold+34*warp);
            float delta=TidalBar(u,v,67+62*tide,112,.33f*edge,268+104*sheer,68,32+13*fall,68*dip);
            float creek=TidalBar(u,v,302,56,88+214*tide,360,8,63,-46*fault);
            delta=Mathf.Min(delta,-creek);
            float margin=Mathf.Max(bars,Mathf.Max(levee,delta));
            margin+=46*(joint-.5f)+14*(chip-.5f);
            // Interleaved salt pans, gravel and short fractured headwalls.
            // Keep the central tongue low enough to read as a river valley.
            float rib=Smooth(.26f,.79f,.67f*warp+.47f*joint+.19f*(chip-.5f));
            float bluff=Smooth(.26f,.76f,.82f*joint+.34f*fold-.37f*warp);
            float weathered=Smooth(-4,39,bars+14*(chip-.5f));
            float high=weathered*Mathf.Lerp(Smooth(82,215,r),1,fan)*(.31f+.69f*rib);
            float flat=Smooth(-42,6,Mathf.Max(levee,delta))*(1-high);
            float relief=Mathf.Clamp(margin,-93,122)*(.071f+.082f*rib+.14f*high);
            relief+=Smooth(-6,23,margin)*(3.6f*(chip-.5f)+8*high);
            // A bed exposed to the tide breaks into a long scarp. Grade
            // the sheltered flank into talus and broad forested benches.
            float ledge=margin+26*(joint-.5f)+8*(chip-.5f);
            relief+=Smooth(4+9*warp,21+16*warp,ledge)*high*(5+17*bluff);
            relief+=Smooth(14,77,margin)*high*(9+21*fold+14*(joint-.5f));
            float torn=.48f*(chip-.5f)+2.9f*(joint-.5f)+4.3f*(warp-.5f);
            relief=Mathf.Lerp(relief,.067f*margin+torn,.61f*flat);
            // The two lower spits used to keep their entire tidal
            // surface flat. Thicken the dry core into sheltered knolls
            // and low shelves behind their exposed tips. Keep the wet
            // sand, the full surveyed handoff and the wake unchanged.
            float ridgeWeight=Smooth(skirt,skirt+83,d)*Smooth(SoundSpine+8,175,r);
            float deltaBank=Mathf.Min(margin,Mathf.Max(delta,levee));
            if(deltaBank>0 && ridgeWeight>0 && relief>0)
            {
                float salt=Smooth(0,2.6f,relief)*Smooth(2,36,deltaBank);
                float knob=Smooth(.28f,.74f,.61f*fold+.27f*warp+.12f*joint);
                float knoll=knob*(9+10*bluff)+3.1f+1.7f*(chip-.5f);
                relief+=ridgeWeight*salt*(1-high)*knoll;
            }
            float spineWeight=Smooth(-19,35,bars);
            float outcrop=Mathf.Min(Mathf.Max(bars,deltaBank),margin);
            relief=RockSteps(strike,x,z,outcrop,relief,fold,joint,chip,
                ridgeWeight*(.28f+.72f*spineWeight));
            // At the last wake row a low dry shoulder separates the tide
            // from the river. Let its two sides break at different rates
            // as the continuous bed descends into the open channel.
            float spread=retreat*(139+61*warp+39*fold+Mathf.Clamp(along,-45,45));
            float toe=SoundSpine+GridPitch+Smooth(.31f,.76f,joint)*(12+27*fold);
            relief=Mathf.Max(relief,(toe-r-spread)*.16f);
            // The fixed-width strip is a mesh join at the final wake,
            // not a fault cutting the whole offshore range. Follow the
            // downdip side of the ridge, then lose the channel in the gulf.
            float turn=Smooth(OutletReach,OutletReach*5,runout);
            float axis=along+turn*((.18f+.085f*dip)*edge+112*(warp-.5f)+63*(fold-.5f));
            float width=SoundSpine+Smooth(0,OutletReach*3,runout)*
                (98+89*tide+75*(warp-.5f)+47*(joint-.5f));
            float bed=Mathf.Max(-14,(Mathf.Abs(axis)-width)*(.14f+.055f*fold));
            // Fade the incision into the actual seafloor; raising a
            // flat cutting plane here would replace the slit with a sill.
            float release=Smooth(OutletReach*3+122*warp,OutletReach*8+96*fold,runout);
            float scour=BlendHeight(relief,Mathf.Min(relief,bed),retreat);
            relief=BlendHeight(scour,relief,release);
            float sound=ValleyFall.Water+relief;
            float weight=Smooth(48+19*warp,skirt-8-19*fold,d);
            // The last bend's eastern toe passes x=28 m. Keep the whole
            // inner toe flush with the crest, then lower both together.
            weight*=Mathf.Lerp(Smooth(35,57,r),1,retreat)*(1-Smooth(flank,flank+overhang,r));
            if(runout>=0 && retreat<1 && r<SoundSpine)
                sound=Mathf.Min(sound,Smooth(35,SoundSpine,r)*96);
            // The wake mesh fades into this bed over the final bend.
            // Continue its surveyed meander through the eroded shoulders:
            // a dry shoulder must never become a sill across the current.
            if(runout>0 && runout<OutletReach*1.5f && r<SoundSpine)
            {
                float channel=Mathf.Abs(x-RiverX(0,z));
                float pool=(1-Smooth(4+3*fan,14+8*fan,channel))*
                    Smooth(0,.42f*OutletReach,runout)*(1-Smooth(OutletReach,1.5f*OutletReach,runout));
                sound=BlendHeight(sound,Mathf.Min(sound,ValleyFall.Water-3-2*fan),pool);
                weight=Mathf.Lerp(weight,1,pool);
            }
            float strait=Smooth(-.65f,.22f,along/edge+.6f*(warp-.5f));
            weight*=1-Smooth(728+238*strait+156*fold,SoundEnd-5,-z);
            return BlendHeight(natural,sound,weight);
        }

        // Rounded saddles where two weathered fronts meet. Beyond the
        // talus width the original signed distances remain exact.
        private static float Saddle(float first,float second,float width)
        {
            float overlap=Mathf.Max(0,width-Mathf.Abs(first-second));
            return Mathf.Max(first,second)+overlap*overlap/(4*width);
        }

        // Two plunging spurs and their flooded valley on each return.
        // Work in metres across and along the flank. The two sides have
        // different divides, saddles and erosion depths. The fjord cuts a
        // way inland irrespective of the radius of the survey rectangle.
        private static float CoastalSpurs(float side,float z,float far,float sign,
            float tilt,float pitch,float slip,float massif,float cut,float fold,float shore,
            out float backing,out float hollow)
        {
            backing=0;hollow=0;
            float reach=Smooth(125,376,z)*(1-Smooth(far-30,far+238,z));
            if(reach<=0 || side<=0 || side>=1220)return shore;
            float u=side+154*(massif-.5f)-92*(cut-.5f)+36*(fold-.5f);
            float v=z+127*(cut-.5f)+49*(fold-.5f);
            float mouth=far*(.575f+sign*(.077f+.063f*pitch)+.042f*slip);
            float depth=468+125*tilt*sign+82*slip;
            float col=mouth+sign*(181+111*slip);
            float north=mouth+229+77*tilt;
            float south=mouth-187+54*pitch;
            float first=TidalBar(u,v,803,south+204*sign,102+59*tilt,south,
                219+31*slip,47+21*sign,-97*pitch);
            float rim=TidalBar(u,v,743,north-153*sign,48+28*slip,north+76*sign,
                263-59*tilt,31+21*pitch,94*slip);
            float saddle=TidalBar(u,v,-120,mouth-77*sign,depth,col,
                151+42*tilt,21+9*pitch,-91*sign);
            float branch=TidalBar(u,v,depth*.64f,mouth+34*sign,
                depth+152,mouth-103*sign,53,14,79*pitch);
            float shoulder=Saddle(first,rim,79);
            float valley=Saddle(saddle,branch,37);
            float foreshore=43+38*(1-fold)+23*(1+sign*slip);
            float weight=reach*Smooth(0,foreshore,side)*(1-Smooth(830,1220,side));
            backing=weight*Smooth(-94,157,shoulder);
            hollow=weight*Smooth(-134,37,valley);
            float lip=-Saddle(-Saddle(shore,shoulder,68),valley,54);
            return BlendHeight(shore,lip,weight);
        }

        // The shoulder opposing the long lateral sound is cleaved by
        // a hanging valley. Break the other headland down into a broad
        // low shelf and one detached finger. The inland and offshore
        // summits therefore sit in different planes from either approach.
        private static float UpperInlet(float u,float v,float flank,float dip,float slip,
            float strike,float capes,out float glen,out float shelf)
        {
            glen=0;shelf=0;
            if(v<0 || v>=962)return capes;
            float blend=Smooth(0,97,v)*(1-Smooth(736,962,v));
            float upper=641+126*dip;
            float spur=-(.72f+.098f*slip)*flank;
            float inlet=TidalBar(u,v,-(.91f-.041f*dip)*flank,68,spur,upper,
                103+32*strike,29+11*slip,64*dip);
            float hanging=TidalBar(u,v,spur-.066f*flank,327,spur+.16f*flank,
                upper-130,63,13,-57*strike);
            float trough=Saddle(inlet,hanging,55);
            float lip=(.74f+.082f*strike)*flank;
            float foot=TidalBar(u,v,lip+169,347,lip,96+39*slip,117,43,49*strike);
            float bar=TidalBar(u,v,lip-44,183+22*dip,lip-.15f*flank,60,
                57+16*strike,19,41*slip);
            float cut=TidalBar(u,v,lip-121,49,lip-62,244,21,45,22*dip);
            float toe=-Saddle(-Saddle(foot,bar,38),cut,26);
            glen=blend*Smooth(-141,43,trough);
            shelf=blend*Smooth(-81,82,toe);
            float mouth=-Saddle(-Saddle(capes,toe,43),trough,64);
            return BlendHeight(capes,mouth,blend);
        }

        // Erode two branching sounds into the back of the gulf. Work in
        // signed metres throughout. A narrow fault moves its own shoreline,
        // never the full height of a distant mountain. The two submerged
        // forks share a sill, with a broken ridge projecting between them.
        private static float GulfHead(float u,float v,float flank,float dip,float slip,
            float north,float rock,float fold,out float hollow)
        {
            float bend=(.16f*slip-.12f*north)*flank;
            float head=bend+(.13f+.16f*dip)*flank;
            float rear=957+186*slip;
            float front=v-(457+157*dip+217*(rock-.5f)+87*(fold-.5f))+.099f*north*u;
            float glen=TidalBar(u,v,bend-.17f*flank,92,head,rear,
                .40f*flank,114+44*dip,-132*north);
            float west=TidalBar(u,v,bend-.09f*flank,488,head-.40f*flank,rear+151*dip,
                254,55+24*north,-124-75*slip);
            float east=TidalBar(u,v,head-.04f*flank,rear-297,head+.245f*flank,
                rear+199-161*dip,140+61*slip,51,96*north);
            float ice=Saddle(glen,Saddle(west,east,66),125);
            hollow=Smooth(-305,21,ice);
            float coast=-Saddle(-front,ice,67);
            float rib=TidalBar(u,v,head-.176f*flank,rear+58,head-.26f*flank,
                417+113*slip,165+44*dip,52+24*north,91*dip);
            float notch=TidalBar(u,v,head-.38f*flank,505,head-.10f*flank,
                701+117*slip,47,18,72*slip);
            return Saddle(coast,-Saddle(-rib,notch,31),53);
        }

        // One drowned mountain system, joining the two sounds to the upper
        // gulf. The earlier coast raised the seabed and carved another cut
        // through it, leaving a thin, almost closed ribbon around each bay.
        // Compose the capes in plan first. Lift the rock only once, using
        // distance inland, bed resistance and the drainage of the slopes.
        private static float SoundProfile(RidgeMap map,float x,float z,float far,float flank,
            float natural,float fold,float shelf,float ridge,float detail,float gully,
            float strike,float phase,RidgeMap.Bedrock stone,out float habitat,out float fines)
        {
            float r=Mathf.Abs(x),side=r-map.Margin*.001f,head=z-far;
            float gap=Mathf.Max(side,head);
            habitat=0;fines=detail;
            if(gap>2390 || z<=-DivideReach)return natural;
            float a=strike*x;
            float massif=Mathf.PerlinNoise(phase+.00167f*a+.00084f*z,87+.00143f*z);
            float cut=Mathf.PerlinNoise(31+.0032f*a-.0019f*z,phase+.0042f*z+.0011f*a);
            float joint=Mathf.PerlinNoise(66+.011f*a+.006f*z,phase+.019f*z-.004f*a);
            float crease=Mathf.PerlinNoise(phase+.032f*a-.009f*z,75+.047f*z+.017f*a);
            float shoulder=Smooth(.18f,.83f,.64f*massif+.36f*fold);
            float wash=Smooth(.25f,.80f,.76f*cut+.24f*shelf);
            float ledge=Smooth(.15f,.75f,.57f*fold+.16f*joint+.27f*ridge);
            // The public strike runs under the drowned side valleys.
            // Its dip offsets the arms, shifting both the great bay and
            // the side on which the exposed shoulder reaches the water.
            float dip=stone.Along/975f,slip=stone.Across/975f;
            float arm=Smooth(61,353,z+53*Mathf.Sign(a));
            float opening=Smooth(far-528,far+203,z);
            float grazing=Smooth(.19f,.78f,cut-.26f*(massif-.5f));
            float reach=Smooth(.17f,.85f,shoulder+.31f*stone.East*Mathf.Sign(a));
            float recess=31+arm*(34+grazing*(87+124*reach))+opening*(51+124*(1-shoulder));
            float shore=CoastalSpurs(side,z,far,Mathf.Sign(a),stone.East,dip,slip,
                massif,cut,fold,side-recess,out float backing,out float hollow);
            if(head>0)
            {
                // The grid widens inland. Carry the same low folds through
                // both render layers and lose short joints before they alias.
                float nearby=1-Smooth(271,861,head);
                float u=a+208*(massif-.5f)+91*(fold-.5f)+nearby*37*(shelf-.5f);
                float v=head+(147*(cut-.5f)+69*(fold-.5f))*Smooth(0,245,head);
                float mass=GulfHead(u,v,flank,dip,slip,stone.North,massif,fold,out float valley);
                hollow=Mathf.Max(hollow,valley*Smooth(143,403,head));
                // The last long spurs are backed by one high saddle.
                // A submerged cross-fault can detach a weathered toe.
                float left=(-.51f+.19f*dip)*flank;
                float right=(.29f+.19f*slip)*flank;
                float shelfEnd=207+101*stone.North;
                float west=TidalBar(u,v,-1.11f*flank,605,left,shelfEnd,332,81+43*slip,102*dip);
                float branch=TidalBar(u,v,-.79f*flank,435,left+.15f*flank,
                    shelfEnd+120*slip,126,44+31*stone.East,-76*stone.North);
                mass=Mathf.Max(mass,Mathf.Max(west,branch));
                // A low shoulder follows the same fracture across the bay.
                // Shallow water splits its seaward beds into stacks; the
                // landward return can stay connected on the exposed side.
                float reachEnd=left+(.28f+.074f*stone.North)*flank;
                float spurEnd=121+58*stone.East;
                float arc=TidalBar(u,v,left-.08f*flank,shelfEnd+72,
                    reachEnd,spurEnd,102+41*dip,44+27*slip,-62*stone.North);
                float slot=TidalBar(u,v,left+.03f*flank,41,
                    reachEnd-.08f*flank,361,26+11*slip,68,77*stone.East);
                arc=Mathf.Min(arc,-slot+19*(crease-.5f));
                mass=Mathf.Max(mass,arc);
                float east=TidalBar(u,v,1.06f*flank,647,right,262-116*dip,335,141-53*slip,-103*stone.East);
                float spur=TidalBar(u,v,.75f*flank,401,right+.15f*flank,
                    157-111*stone.North,171,55+31*dip,55*slip);
                float cleft=TidalBar(u,v,right-.06f*flank,72,right+.24f*flank,
                    419+112*slip,57+36*stone.North,19,-91*dip);
                east=Mathf.Min(Mathf.Max(east,spur),-cleft+42*(joint-.5f));
                float capes=UpperInlet(u,v,flank,dip,slip,stone.North,Saddle(mass,east,73),
                    out float inlet,out float terraceWing);
                hollow=Mathf.Max(hollow,Mathf.Max(inlet,.71f*terraceWing));
                shore=BlendHeight(shore,Saddle(shore,capes,78),Smooth(0,61,head));
            }
            // Southern outfalls and the service ward retain their bank.
            // Water washes across shallow beds instead of cutting every
            // mountain off at the same distance from the chart rectangle.
            float breakage=1-Smooth(340,962,gap);
            shore+=(.49f+.51f*arm)*(28*(shelf-.5f)+23*(joint-.5f)+10*(crease-.5f))*breakage;
            float lee=Smooth(.18f,.76f,.69f*massif+.31f*cut);
            float shallows=Smooth(86,332,z)*Smooth(0,137,gap);
            float coastLimit=gap-(7+9*joint+12*crease+shallows*(31+47*lee+36*(fold-.5f)));
            shore=Mathf.Min(shore,coastLimit);
            float bank=Mathf.Max(0,shore);
            float foot=Smooth(1,78,bank);
            float incision=Mathf.Clamp01(.62f*wash+.34f*hollow+.12f*gully-.24f*backing);
            float crag=Smooth(.26f,.84f,.61f*shoulder+.34f*ledge+.38f*backing-.48f*incision);
            // Deeply incised valley floors weather to a broad low bench.
            // A different ridge carries each headland inland. Do not
            // extrude the high range from the edge of the water mesh.
            float h=ValleyFall.Water+Mathf.Max(-20,Mathf.Min(0,shore)*(.26f+.27f*ledge));
            float rise=bank/(bank+193+157*incision);
            float shoulderHeight=39+97*shoulder+39*ledge+49*backing-33*incision;
            float hill=rise*shoulderHeight;
            float terrace=bank+(22*(joint-.5f)+9*(crease-.5f))*foot;
            hill+=Smooth(0,24,bank)*(1.8f+3.5f*crag+1.3f*(crease-.5f));
            hill+=crag*(9+14*ledge)*Smooth(8+43*wash,72+61*wash,terrace);
            hill+=foot*(2.6f*(crease-.5f)+5*(detail-.5f)+6*(joint-.5f))*(.27f+.73f*crag);
            hill*=1-.47f*hollow;
            float rockWeight=Smooth(25,160,gap)*Smooth(77,309,z)*(1-.73f*incision);
            if(rockWeight>0 && bank>0 && bank<450)
                hill=RockSteps(stone,x,z,bank,hill,fold,joint,crease,rockWeight);
            h+=hill;
            // Carry sheltered glens inland as low foothills. Do not
            // multiply the height of a whole snowfield by narrow wash
            // patterns on the last widely spaced rows.
            float transition=Smooth(104+102*hollow,875+159*hollow,bank);
            transition=Mathf.Max(transition,Smooth(2048,2390,gap));
            h=BlendHeight(h,natural,transition);
            if(z<0) h=BlendHeight(natural,h,Smooth(-DivideReach,-63,z));
            float shelter=.26f*fold+.21f*joint+.18f*detail+.36f*wash+
                .31f*incision-.23f*crag+.11f*(crease-.5f);
            fines=Mathf.Clamp01(.24f*detail+.38f*wash+.33f*joint+.22f*(crease-.5f)
                +.11f*incision-.12f*crag);
            habitat=Smooth(.21f,.79f,shelter);
            habitat=Mathf.Lerp(habitat,.56f*shelf+.41f*detail,transition);
            if(z<0 && r<flank+50)
                h=BlendHeight(h,TidalReturn(map,x,z),1-Smooth(flank,flank+50,r));
            float begin=WardBank(map);
            float bench=Smooth(begin-22,begin-6,r)*(1-Smooth(begin+26,begin+47,r))*
                (1-Smooth(44,91,Mathf.Abs(z)));
            return Mathf.Lerp(h,RidgeLayout.Level(begin),bench);
        }

        // The outer mesh keeps 8 m columns but its rows open to tens
        // of metres across the watershed. Build relief along the strike
        // of the public rock in metres. Long folds carry the snow line.
        // Short ribs lose amplitude with sample spacing, including in
        // the reflected divide. This field never grades the playable map.
        private static float Highland(float x,float z,float gap,float east,float north,
            float along,float across,float fold,float shelf,float detail)
        {
            float s=east*x+north*z+along;
            float t=north*x-east*z+across;
            float rise=Smooth(0,62,gap)*(1-Mathf.Exp(-.0023f*gap));
            float swell=Mathf.PerlinNoise(47+.00063f*s,19+.00087f*t);
            float belt=Mathf.PerlinNoise(83+.00087f*t+.00029f*s,56-.00052f*s);
            float u=s+327*(belt-.5f);
            float v=t+416*(swell-.5f);
            float spine=Mathf.PerlinNoise(29+.00084f*u,74+.00136f*v+.00028f*u);
            float cut=Mathf.PerlinNoise(61+.00145f*u-.00063f*v,32+.00083f*v);
            float cleft=1-Smooth(.019f,.245f,Mathf.Abs(cut-.45f));
            float crest=1-Smooth(.016f,.341f,Mathf.Abs(spine-.47f));
            float mass=Smooth(.16f,.83f,.66f*swell+.34f*belt);
            float axis=gap+Smooth(120,608,gap)*(347*(swell-.5f)+195*(belt-.5f));
            float snow=Smooth(223,1358,axis);
            float uplift=(138+267*mass)*(.42f+.69f*crest)+115*belt;
            float upland=uplift*(1-.34f*cleft);
            float outer=1-Smooth(633,1968,gap);
            float near=1-Smooth(268,843,gap);
            float ridge=Mathf.PerlinNoise(37+.0026f*u+.00093f*v,67+.0031f*v-.00157f*u);
            float spur=1-Smooth(.017f,.337f,Mathf.Abs(ridge-.52f));
            float folds=outer*((61+43*crest)*(spur-.55f)+48*(fold-.48f));
            float shoulder=93+58*(belt-.5f)+41*crest-19*cleft;
            float weathering=near*(23*(shelf-.5f)+13*(detail-.5f));
            return rise*(shoulder+folds+weathering)+snow*upland;
        }

        private readonly struct DividePoint
        {
            internal readonly int Index;
            internal readonly Vector3 Position;
            internal readonly float Cover;
            internal DividePoint(int index,Vector3 position,float cover)
                => (Index,Position,Cover)=(index,position,cover);
        }
        // The last radial column shares the coarser divide's actual
        // chords. Include the first off-chart row stitched in Estuary.
        private static float DivideSeam(RidgeMap map,float x,float z)
        {
            int pitch=z>=-96 ? SoundPitch : DividePitch;
            float lo=pitch*Mathf.Floor(z/pitch);
            float Height(float at)=>SouthernSound(map,x,at,TidalReturn(map,x,at));
            return Mathf.Lerp(Height(lo),Height(lo+pitch),(z-lo)/pitch);
        }

        internal const float DivideReach = 4*TileDepth*GridPitch;
        private static ValleyMesh Divide(float north, RidgeMap? survey, bool reflected,
            ValleyMesh? forest, SkylineFootprints? skylineSites)
        {
            float flank = FlankLimit(survey)/1000f;
            const float reach = DivideReach;
            bool tidal = north < Extent;
            float far = tidal ? north + RidgeCoast.Reach/1000f + EstuaryFade : reach;
            var mesh = new ValleyMesh { SmoothSharedVertices = true };

            // Denser on the seams, widely spaced once the folds reach the haze.
            void Beyond(List<float> marks, float edge, float offset=0)
            {
                float span = 6;
                while (edge < Extent)
                {
                    edge = Mathf.Min(Extent,edge+span);
                    marks.Add(edge);
                    // Resolve the profile of the first two ridges seen
                    // against open sky. Widen the strips beyond them.
                    // The near return is shared down to the last sample.
                    // Beyond it, ripple filtering hides the difference.
                    float range=edge-offset;
                    float rate=reflected && range>505 ? 1.119f : range<1300 ? 1.024f : 1.082f;
                    span = Mathf.Min(span*rate,280);
                }
            }
            var radii = new List<float> { 0, Bank*.37f, Bank*.72f };
            for (float r=Bank; r<=flank; r+=DividePitch) radii.Add(r);
            // Resolve the returning shore and the reflected silhouette
            // at the same scale before widening towards the high range.
            bool sound=survey!=null;
            var stone=survey?.Geology ?? default;
            if(sound)
                for(float r=flank+SoundPitch;r<=flank+256;r+=SoundPitch)radii.Add(r);
            float extension=DivideExtension(survey);
            int key=survey==null ? 0 : 31*survey.Dress(0)+survey.Dress(1);
            float strike=(key&1)==0 ? 1 : -1;
            float phase=31+(key%173)*.319f;
            Beyond(radii,radii[radii.Count-1],extension);
            var lines = new List<float>();
            Beyond(lines,reach);
            lines.Reverse();
            for (int j=0; j<lines.Count; j++) lines[j] = -lines[j];
            float head=tidal ? north : reach;
            float advance=Mathf.Max(0,head-reach);
            for (float z=-reach; z<head-.0005f; z+=sound && z>=-96 ? SoundPitch : DividePitch) lines.Add(z);
            lines.Add(head);
            if (tidal)
            {
                // Follow the public flanks beyond both ends of the shelf.
                // The sea and its soundings still own the whole reach.
                int pitch=sound ? SoundPitch : 8;
                for (float z=north+pitch; z<far-.0005f; z+=pitch) lines.Add(z);
                lines.Add(far);
            }
            Beyond(lines,far,advance);

            // The same erosion channels cross both halves. At the far ends
            // the water continues under alternating spurs and a high saddle.
            // Keep those spurs outside the upper and lower terrain seams.
            DividePoint Point(float x,float z)
            {
                float r = Mathf.Abs(x);
                float throat = Mathf.Max(-z-reach, z-far);
                float lateral=Mathf.Max(0,r-flank);
                float axial=Mathf.Max(0,throat);
                float gap=Mathf.Sqrt(lateral*lateral+axial*axial);
                float fold = Mathf.PerlinNoise(34+x*.0039f,71+z*.0037f);
                float along = .83f*x+.54f*z + 104*(fold-.5f)+stone.Along;
                float seam = .83f*z-.54f*x+stone.Across;
                float ridge = Mathf.Abs(.97f-2*Mathf.PerlinNoise(57+.0034f*along,16+.0021f*seam));
                float detail = Mathf.PerlinNoise(49+.017f*along,127+.009f*seam);
                // Blunt the knife edge of the divide where the two
                // weathered slopes meet. Vary the outcrop in the direction
                // of the strike, carrying it continuously over tile edges.
                float crown = Mathf.Sqrt(ridge*ridge+.0144f)-.12f;
                float shelf = Mathf.PerlinNoise(29+along*.014f,83+seam*.0067f);
                float h=Highland(x,z,gap,sound ? stone.East : .83f,sound ? stone.North : .54f,
                    stone.Along,stone.Across,fold,shelf,detail);
                if (!sound && throat>=0)
                {
                    float mouth = 1-Smooth(24,232,throat);
                    float bend = 5.5f*Smooth(0,38,throat)*Mathf.Sin(throat*.069f+.003f*z);
                    float bank = 1-Mathf.Clamp01(r/Bank);
                    if (bank>0 && throat<18)
                    {
                        // Start with the nearly vertical lip of the old bank.
                        float narrow = Mathf.Sign(x)*Bank*Mathf.Pow(r/Bank,.065f);
                        x = Mathf.Lerp(narrow,x,Smooth(0,18,throat));
                    }
                    x += bend*bank*mouth;
                    float bowl = Smooth(0,1,bank)*mouth;
                    h *= 1-mouth*(1-Smooth(5,71,r));
                    h -= 17*bowl;
                }
                // A cirque opens between the coastal settlements. Two
                // eroded spurs come down on either side of the aqueduct.
                // Let the back range catch the light above the river haze.
                float ridgeRadius=r-extension;
                float valley = 1-Smooth(83,229,Mathf.Abs(z-30+.12f*(ridgeRadius-540)));
                float pass = Smooth(438,509,ridgeRadius)*(1-Smooth(670,822,ridgeRadius))*valley;
                float outcrop = Mathf.PerlinNoise(13+along*.025f,84+seam*.012f);
                h = Mathf.Lerp(h,Mathf.Min(h,7+16*detail+20*crown+9*shelf),pass);
                float spur=Smooth(68,201,gap)*(1-Smooth(250,480,gap));
                h+=spur*(1-pass)*(.4f+1.22f*crown)*((outcrop-.52f)*22+11*(shelf-.26f));
                float gully=1-Smooth(.09f,.43f,shelf+.21f*ridge+.27f*(fold-.5f));
                float habitat=0,fines=detail;
                bool rim=sound && (r>=flank || z>=far);
                if(rim)h=SoundProfile(survey!,x,z,far,flank,h,fold,shelf,ridge,detail,gully,
                    strike,phase,stone,out habitat,out fines);
                if(sound && z<0) h=SouthernSound(survey!,x,z,h);
                // One public terrace follows the power line on both banks.
                // It crosses the backs of all possible wards whether anyone
                // occupies them or not. Bind to the land, never to a camera.
                float reserve=survey!=null ? r-ServiceRoad(survey,z) : 1024;
                float cutting=survey!=null ? ServiceReach(z) : 0;
                if (cutting>0 && Mathf.Abs(reserve)<118)
                {
                    float grade=ServiceGrade(survey!,z);
                    float approach=RoadShoulder(reserve,r-survey!.Margin*.001f,fold,detail);
                    float drift=7*(shelf-.4f)+4*(detail-.5f);
                    float farm=(1-Smooth(48,118,Mathf.Abs(reserve)))*cutting;
                    farm*=Smooth(survey!.Margin*.001f+58,survey.Margin*.001f+98,r);
                    h=Mathf.Lerp(h,grade+drift,farm*.31f);
                    h=Mathf.Lerp(h,grade,approach*cutting);
                }
                if(rim && skylineSites!=null)
                    h=skylineSites.Headland(x,z,h,phase,reserve,shelf,detail,ref habitat,ref fines);
                Color wood = Color.Lerp(new Color(.12f,.24f,.16f,0),new Color(.37f,.44f,.25f,0),detail);
                Color shale = Color.Lerp(new Color(.23f,.28f,.31f,0),new Color(.50f,.48f,.44f,0),fold);
                Color tint = Color.Lerp(wood,shale,Smooth(28,112,h+ridge*19));
                tint = Color.Lerp(new Color(.5f,.5f,.5f,0),tint,Smooth(0,38,gap));
                // On the first range use the same sheltering folds as the
                // shore. A broken fringe can reach the tide between rock faces.
                float woods=Smooth(.32f,.63f,.73f*shelf+.41f*detail-.13f*crown);
                if(rim && z> -reach)
                {
                    float belt=Mathf.Max(r-flank,z-far);
                    woods=Mathf.Lerp(habitat,woods,Smooth(491,1050,belt));
                    float treeline=18*(fines-.5f)+27*(fold-.5f);
                    woods*=Smooth(ValleyFall.Water+.8f,5,h)*(1-Smooth(88,169,h-treeline));
                    float ward=Mathf.Abs(r-WardBank(survey!));
                    woods*=1-(1-Smooth(14,30,ward))*(1-Smooth(41,84,Mathf.Abs(z)));
                }
                else if(sound && z<=-reach)
                {
                    // Below the southern divide, broken uplands emerge
                    // from the same folds as the returning tide. Let
                    // woodland follow the wet benches, with bare stone
                    // on resistant faces. Keep Timber's slope test.
                    float ledge=Smooth(.23f,.81f,.59f*shelf+.63f*crown-.25f*detail);
                    float catchment=Smooth(.21f,.69f,.47f*fold+.54f*detail+.21f*gully-.16f*ledge);
                    float near=1-Smooth(442,946,gap);
                    fines=Mathf.Lerp(fines,Mathf.Clamp01(detail+.39f*(catchment-ledge)),near);
                    woods=Mathf.Lerp(woods,.17f+.68f*catchment-.12f*ledge,near);
                    woods*=Smooth(ValleyFall.Water+.9f,4,h)*(1-Smooth(84,168,h));
                }
                else woods*=Smooth(2,10,h)*(1-Smooth(84,168,h))*Smooth(26,81,gap);
                float turnoff=Mathf.Abs(reserve);
                woods*=1-cutting*(1-Smooth(7,23,turnoff));
                tint=Color.Lerp(tint,new Color(.063f,.122f,.074f,0),.84f*woods);
                var position=new Vector3(x,h,z);
                int index=mesh.Add(position,Vector3.up,tint,
                    new Vector4(woods,fines,reserve,reflected ? -5 : -4));
                return new DividePoint(index,position,woods);
            }

            // The shared diagonal used here also grounds every near tree.
            var channel = new DividePoint[lines.Count];
            foreach (int side in new[]{-1,1})
            {
                var prior = new DividePoint[radii.Count];
                var row = new DividePoint[radii.Count];
                for (int j=0; j<lines.Count; j++)
                {
                    float z = lines[j];
                    for (int i=0; i<radii.Count; i++)
                    {
                        float x = radii[i];
                        if (x<flank && z> -reach && z<far) continue;
                        row[i] = i==0 && side>0 ? channel[j] : Point(x*side,z);
                        if (i==0) channel[j] = row[i];
                        if (i==0 || j==0 || x<=flank && z> -reach && lines[j-1]<far) continue;
                        var a=prior[i-1]; var b=row[i-1]; var c=row[i]; var d=prior[i];
                        if (side>0) mesh.Face(a.Index,b.Index,c.Index,d.Index);
                        else mesh.Face(a.Index,d.Index,c.Index,b.Index);
                        if(forest==null || survey==null || x>=1450+extension || z<=-1500 || z>=1500+advance)continue;
                        float back=Mathf.Max(x-survey.Margin*.001f,Mathf.Max(-z-reach,z-far));
                        if(back<5 || back>=1070)continue;
                        float cover=(a.Cover+b.Cover+c.Cover+d.Cover)*.25f*(1-Smooth(610,1070,back));
                        // The last strip can be much nearer in the north
                        // than the high saddle. Taper over actual terrain
                        // distance before the stand budget stops.
                        float remaining=Mathf.Min(1450+extension-x,Mathf.Min(z+1500,1500+advance-z));
                        cover*=Smooth(0,227,remaining);
                        if(cover>.12f)Timber(forest,a.Position,b.Position,c.Position,d.Position,
                            cover,back,skylineSites);
                    }
                    (prior,row) = (row,prior);
                }
            }
            return mesh;
        }

        // The original off-board ward keeps its own terrace beyond the new
        // sound. The intervening water cannot drive roads through the map.
        // The distribution lines and trees use separate public
        // batches, so they cast no additional local or reflected shadows.
        private static float RoadShoulder(float reserve,float side,float fold,float detail) =>
            Smooth(2,61,side)*(1-Smooth(8,41+37*fold+9*detail,Mathf.Abs(reserve)));

        // The final pole is at 423 m. Grade only the actual road and
        // its runout, matching the feeder band in ValleySurface. A wider
        // catchment must not extend a raised road under untouched cliffs.
        private static float ServiceReach(float z) =>
            Smooth(-206,-119,z)*(1-Smooth(460,650,z));
        private static float ServiceRoad(RidgeMap map,float z)
        {
            // One arc skirts the ward, a second climbs into the orchards.
            float bend=Smooth(38,188,z)+.89f*Smooth(137,267,z);
            return WardBank(map)+32+56*bend+29*Smooth(31,153,-z)+
                (14*Mathf.Sin(z*.023f)+8*Mathf.Sin(z*.051f))*Smooth(54,134,Mathf.Abs(z));
        }
        private static float ServiceGrade(RidgeMap map,float z) =>
            RidgeLayout.Level(WardBank(map))+16*Smooth(38,170,z)+
                20*Smooth(176,372,z)+11*Smooth(43,188,-z);

        internal static ValleyMesh UtilityLines(RidgeMap map,int side)
        {
            // Span lengths and sag are site dependent. Bake the two feeders,
            // ties and field fences as one small static batch per bank.
            var land=new ValleyMesh();
            const uint pole=0x384142, brace=0x787a6b, cable=0x20211d, ceramic=0x879d98;
            Vector3 Post(float z,float curb) =>
                new Vector3(side*(ServiceRoad(map,z)+curb),ServiceGrade(map,z),z);
            Vector3 up=Vector3.up, across=side*Vector3.right;
            Vector3 previous=default;
            for (int i=0;i<=15;i++)
            {
                float z=-117+36*i;
                Vector3 root=Post(z,6.5f);
                Vector3 top=root+10.6f*up;
                land.Pipe(root-3*up,top+.32f*up,.155f,pole,5);
                land.Beam(top-1.94f*across,top+1.94f*across,.19f,.22f,brace);
                foreach (int bank in new[]{-1,1})
                {
                    Vector3 arm=across*(bank*1.64f), seat=top+arm;
                    land.Beam(seat,top-1.26f*up,.104f,.107f,pole);
                    land.Pipe(seat,seat+.42f*up,.152f,ceramic,5);
                    if (i>0) land.Cable(previous+arm+.42f*up,seat+.42f*up,
                        1.64f+.2f*bank,.047f,cable,5);
                }
                previous=top;
            }
            for (int plot=0;plot<4;plot++)
            {
                for(int i=0;i<=10;i++)
                {
                    var p=Post(51+78*plot+i*5.3f,-5.4f);
                    land.Beam(p-1.76f*up,p+1.37f*up,.16f,.16f,brace);
                    if(i>0)
                    {
                        land.Beam(previous+.96f*up,p+.96f*up,.15f,.165f,pole);
                        land.Beam(previous+.52f*up,p+.52f*up,.11f,.12f,brace);
                    }
                    previous=p;
                }
            }
            return land;
        }
        private static void Timber(ValleyMesh forest,Vector3 a,Vector3 b,Vector3 c,Vector3 d,
            float shade,float back,SkylineFootprints? skylineSites)
        {
            float x=(a.x+c.x)*.5f,z=(a.z+c.z)*.5f;
            const float margin=15;
            if (skylineSites!=null)
                foreach (var lot in skylineSites)
                    if (x>lot.xMin-margin && x<lot.xMax+margin &&
                        z>lot.yMin-margin && z<lot.yMax+margin) return;
            int seed=unchecked(Mathf.RoundToInt(x*71)*8191 ^ Mathf.RoundToInt(z*73)*16777619);
            uint k=unchecked((uint)seed);
            float Draw()
            {
                k=unchecked(k*1664525u+1013904223u);
                return (k>>8)*(1/16777216f);
            }
            // Density follows exposed ground area, not tessellation. Reject
            // the tilted toes where a whole copse would hang above the face.
            float run=Mathf.Abs(d.x-a.x),span=b.z-a.z;
            float area=run*span;
            if(area<=0)return;
            float slope=Mathf.Max(Mathf.Max(Mathf.Abs(b.y-a.y),Mathf.Abs(c.y-d.y))/span,
                Mathf.Max(Mathf.Abs(c.y-b.y),Mathf.Abs(d.y-a.y))/run);
            // Thin the stand across the talus, keeping the same rooted
            // locations on sheltered grades and the original upper bound.
            float footing=1-Smooth(.54f,1.13f,slope);
            if(footing<=0 || Draw()>Mathf.Min(1,area/33)*(.16f+.83f*shade)*footing)return;
            bool copse=slope<.39f && Draw()<Smooth(48,146,back);
            float size=(copse ? 7.4f : 4.9f)+7.1f*shade+Draw()*3.7f;
            int count=copse ? 1 : 1+(int)(3.8f*shade*Draw());
            for(int i=0;i<count;i++)
            {
                float u=.08f+.84f*Draw(),v=.08f+.84f*Draw();
                var p=u>v ? a*(1-u)+d*(u-v)+c*v : a*(1-v)+b*(v-u)+c*u;
                if(p.y<ValleyFall.Water+1.1f)continue;
                bool scrub=!copse && (slope>.72f || p.y<0 || i>0 && Draw()<.32f);
                string key=copse ? "UplandCopse" : scrub ? "NurseryGreen" :
                    Draw()<.27f ? "LarchWide" : "FirWide";
                float height=copse ? size : scrub ? .72f+1.85f*Draw() : size*(.47f+.64f*Draw());
                p.y-=(scrub ? .14f : .06f)*height;
                forest.AddStand(key,Matrix4x4.TRS(p,Quaternion.Euler(0,360*Draw(),0),Vector3.one*height));
            }
        }

        internal static float WardBank(RidgeMap map) => map.Margin*.001f+48;
        // The distant service ward across the sound has a fixed terrace.
        internal static float WardHeight(RidgeMap map) =>
            RidgeLayout.Level(map.LandMargin*.001f);

        public static ValleyMesh Aprons(bool ridge = false, float north = Extent, RidgeMap? survey = null,
            bool reflected = false, ValleyMesh? forest = null, SkylineFootprints? skylineSites = null)
        {
            if (ridge) return Divide(north,survey,reflected,forest,skylineSites);
            var ground = new ValleyMesh();
            foreach (int side in new[] { -1, 1 })
            {
                int stride = NorthEdge - SouthEdge + 1;
                for (int x = (int)Bank; x <= WestEdge; x++)
                {
                    for (int z = SouthEdge; z <= NorthEdge; z++)
                    {
                        int p = ground.Add(new Vector3(side * x, 0, z), Vector3.up, ApronTint(side * x, z));
                        if (x == (int)Bank || z == SouthEdge) continue;
                        int a = p - stride - 1;
                        if (side > 0) ground.Face(a, a + 1, p, p - 1);
                        else ground.Face(a, p - 1, p, a + 1);
                    }
                }
                Plane(ground, side * WestEdge, side * Extent, -Extent, Extent, 0);
                Plane(ground, side * Bank, side * WestEdge, -Extent, SouthEdge, 0);
                Plane(ground, side * Bank, side * WestEdge, NorthEdge, Extent, 0);
            }
            return ground;
        }

        private static void Plane(ValleyMesh mesh, float a, float b, float z0, float z1, float y)
        {
            float left = Mathf.Min(a, b), right = Mathf.Max(a, b);
            mesh.Quad(new Vector3(left, y, z0), new Vector3(left, y, z1),
                      new Vector3(right, y, z1), new Vector3(right, y, z0), 0xffffff);
        }

        // The two upper bridge shoes are immovable. Cut the channel *below*
        // them. A wide sloping point bar gives way to a short, steep cut bank
        // on the opposite side. The centre and width vary independently, with
        // only the outside of the turn constrained by the twenty-metre slot.
        // Cover every station, including the last odd-metre shelf row.
        // Leave the north intake's platform upstream of the lower landing.
        private const float IntakeEnd=(RidgeMap.OldNorth+RidgeMap.MaxStation)*.001f+7;
        private const float UpperStart=(RidgeMap.ShelfEntry-RidgeMap.MaxStation)*.001f-1;
        private const float UpperEnd=(RidgeMap.BasinEnd+RidgeMap.MaxStation)*.001f+1;
        internal static float UpperBend(float z) =>
            Smooth(IntakeEnd,UpperStart,z) * (1-Smooth(UpperEnd,UpperEnd+60,z));

        private static float Terrace(int side,float z,out float reach)
        {
            float phase=.082f*z+.61f*Mathf.Sin(.046f*z+.94f)+.24f*Mathf.Sin(.147f*z);
            float course=5.23f*Mathf.Sin(phase)+.34f*Mathf.Cos(.212f*z);
            float cut=.51f+.14f*Mathf.Sin(.28f*z)+.08f*Mathf.Cos(.71f*z);
            float half=Mathf.Min(Bank-cut-Mathf.Abs(course),
                5.74f+1.08f*Mathf.Sin(phase*1.68f-.42f)+.49f*Mathf.Cos(.267f*z));
            float spread=Bank-half-side*course;
            // Break the bedrock back from the silty toe. Shore and the actual
            // water-intersection ring both consume the remaining horizontal run.
            float ledge=spread*(.47f+.10f*Mathf.Sin(.321f*z+side)+.06f*Mathf.Cos(.77f*z));
            reach=(spread-ledge)/WetRun;
            return ledge;
        }

        internal const float WetRun=1.21f;

        // CU-W01: rock spits and sheltered pools between the two approaches.
        // The bridges retain their original cross sections. Widen only into
        // the 5 m setback in town. Outside town let the entire channel move.
        // Taper each bank linearly so neighbouring terrain cells never fold.
        public static float RiverX(float x, float z, bool free = false)
        {
            float d = Mathf.Abs(z), r = Mathf.Abs(x);
            if (r >= 65 || d <= 10 || d >= 400) return x;
            float side = Mathf.Clamp(x / Bank, -1, 1);
            float weight=free ? UpperBend(z) : 0;
            float shelf=x;
            if (weight>0)
            {
                float ledge=Terrace(x<0 ? -1 : 1,z,out _);
                shelf-=side*ledge*Mathf.Clamp01((65-r)/(65-Bank));
                if (weight==1) return shelf;
            }
            float far = Smooth(76, 116, d);
            float inlet = Smooth(10, 26, z > 0 ? z - 26 : -z);
            float bay = .5f + .5f * Mathf.Sin(.131f * z + .78f * Mathf.Sin(.058f * z));
            float cove = inlet * (1 - far) * Mathf.Clamp01((15 - r) / 5);
            float valley = far * (1 - Smooth(326, 400, d)) * Mathf.Clamp01((65 - r) / 55);
            float bend = 13 * Mathf.Sin(.041f * z + .54f) + 4 * Mathf.Sin(.089f * z - .38f);
            // CW-W01. The viaduct crosses a broad pool. Ease back just the
            // eastern fold, sharing the exact contour with the bed and water.
            // On 10..65, the far term has slope >= 1-(17+8+12)/55.
            // Its near counterpart is >= 1-(1.34+1.15+1.08)/5.
            float pool = 12 * Smooth(90, 117, z) * (1 - Smooth(122, 152, z)) * Mathf.Max(0, side);
            float edge = x + cove * (1.34f * Mathf.Sin(.091f * z) + side * (1.15f + 1.08f * bay))
                     + valley * (bend + side * (3.2f + 4.8f * bay) + pool);
            return Mathf.Lerp(edge,shelf,weight);
        }

        // One shared join for the current, its bed and both abutments. The
        // surveyed shelf mouth is straight even when the old reach meanders.
        internal const float CoastTaper = RidgeMap.RiverTaper;
        internal static float CoastX(float x,float z,float mouth,bool free=false) =>
            z<=mouth-CoastTaper ? RiverX(x,z,free) : Mathf.Lerp(RiverX(x,z,free),x,Smooth(mouth-CoastTaper,mouth,z));

        // A single lower edge joins the ravine, the exposed wall, the
        // submerged bed and the outer (covered) edge of the water mesh.
        internal static float RiverToe(int side,float z,float mouth,bool free,RidgeMap? survey)
        {
            var edge=survey?.RiverAt(side,z) ?? default;
            if(edge.Blend==1) return edge.Toe;
            return Mathf.Lerp(CoastX(side*Bank,z,mouth,free),edge.Toe,edge.Blend);
        }

        public static ValleyMesh Cliffs(ValleyMesh foliage, bool ridge = false,
            Outcrop? bankPines = null, Outcrop? innerPines = null, RidgeMap? survey = null)
        {
            var land = new Landscape(foliage, 731, ridge);
            land.Channel(-1, ridge, bankPines, innerPines, survey);
            land.Channel(1, ridge, bankPines, innerPines, survey);
            land.Scree(ridge);
            return land.Rock;
        }

        public static float Shore(int side, float z, bool free=false) =>
            RiverX(side * Bank, z,free) - side * WetRun * Landscape.Reach(z, side, true,free);

        // RidgeEast.Embankment: thirteen .2925 m treads at Edge(56),
        // z ±1.985 m. The last tread finishes at .38 - 13*.17 = -1.83.
        internal const float IntakeZ = -56;
        internal static readonly float IntakeHead = RiverX(Bank, IntakeZ) - 1.36f;

        // The riverbank follows the bent stem at each site. Reuse the folded
        // conifer spray for both the outer forks and the hanging inner growth.
        private static void PineSpray(ValleyMesh leaves, Vector3 start, Vector3 reach, Vector3 wing,
                                      float drop, float bias, uint heart, uint tip, bool forks)
        {
            Vector3 Up(float y) => new Vector3(0, y, 0);
            Vector3 tilt = Up(wing.magnitude * (.31f + 2 * bias));
            RidgeGrove.Spray(leaves,start,reach,wing + tilt,drop,heart,tip,.37f,2);
            if (!forks) return;
            for (int s = -1; s <= 1; s += 2)
            {
                // Join the actual middle vertex of the folded spray.
                Vector3 knot = start + reach * .5f - Up(drop * .25f);
                Vector3 twig = reach * (.44f - s * bias) + wing * (s * .87f);
                Vector3 cross = Vector3.Cross(twig,Vector3.up) * .37f + tilt * (.58f * s);
                RidgeGrove.Spray(leaves,knot,twig,cross,drop * (.52f - s * bias),heart,tip,.31f,2);
            }
        }

        private sealed partial class Landscape
        {
            public readonly ValleyMesh Rock;
            private readonly ValleyMesh leaves;
            private readonly Random random;
            private readonly bool grove;
            private readonly Vector3[] baseRing = new Vector3[9];
            private readonly Vector3[] fractured = new Vector3[9];
            private readonly Vector3[] shoulder = new Vector3[9];
            private readonly Vector3[] crown = new Vector3[9];
            private readonly Vector3[] ledge = new Vector3[9];
            private readonly Vector3[] joint = new Vector3[9];
            private readonly Vector3[] overhang = new Vector3[9];
            private readonly float[] opening = new float[9];
            private readonly int[] rimA = new int[9], rimB = new int[9];

            public Landscape(ValleyMesh foliage, int seed, bool grove = false, ValleyMesh? stone = null)
            {
                Rock = stone ?? new ValleyMesh();
                leaves = foliage;
                random = new Random(seed);
                this.grove = grove;
            }

            private float Unit() => (float)random.NextDouble();
            private float Range(float a, float b) => a + Unit() * (b - a);
            private static Vector3 Up(float y) => new Vector3(0, y, 0);
            private static Vector3 Radial(float angle) => ValleyMesh.Radial(angle);
            private static uint Granite(int key) => (key % 6) switch
            {
                0 => 0xc3bbaaU, 1 => 0xaea99dU, 2 => 0x998e80U, 3 => 0x89939aU,
                4 => 0xbcb3a6U, _ => 0xabb0b1U
            };

            private static float Spur(float z, int side)
            {
                float crest = side < 0 ? 15.2f : 10.4f;
                float knuckle = 1 - Smooth(.3f, 6.7f, Mathf.Abs(z - crest));
                float south = 1 - Smooth(1, 8.6f, Mathf.Abs(z + (side < 0 ? 16.4f : 11.7f)));
                float north = 1 - Smooth(1, 10, Mathf.Abs(z - (side < 0 ? 36.3f : 42.1f)));
                return Mathf.Max(knuckle, Mathf.Max(south, north));
            }

            // The banks between landings meet the same bars in the scanned
            // water texture and in the less densely sampled outer current.
            private static float LowerBend(float z) =>
                Smooth(.9f,8.3f,Mathf.Abs(z-50.6f))-Smooth(.6f,7.6f,Mathf.Abs(z+31.8f));

            public static float Reach(float z, int side, bool ridge, bool free=false)
            {
                float weight=free ? UpperBend(z) : 0;
                float apron=0;
                if (weight>0)
                {
                    Terrace(side,z,out apron);
                    if (weight==1) return apron;
                }
                float bend = Mathf.PerlinNoise(28 + side * 7.4f, 24 + z * .118f);
                float tooth = Mathf.PerlinNoise(16 + side * 2.36f, 38 + z * .516f);
                float open = Smooth(5.42f, 8.22f, ridge ? Mathf.Abs(z) : RescueRoad(z));
                float local = open * (1.13f + 1.65f * bend + tooth + 1.52f * Spur(z, side));
                if (!ridge) return local;
                float swing = 1.62f * Mathf.Sin(z * .066f + .62f * Mathf.Sin(z * .119f))
                            + 1.09f * Mathf.Sin(z * .176f);
                float notch = 1.2f * Mathf.Cos(z * .158f + .85f * side);
                float headland = Mathf.Clamp(local * .68f + 1.39f + side * swing + notch, .84f, 6.04f);
                float reach=Mathf.Lerp(local, headland, Smooth(8, 24, Mathf.Abs(z - 13)) * open)
                       * (1 - Smooth(374, 400, Mathf.Abs(z)));
                // Turn around the intake and the fixed waterfront fittings.
                float offset=side*LowerBend(z);
                if (offset!=0)
                {
                    float run=side*RiverX(side*Bank,z);
                    float radius=offset>0 ? 2.04f+.41f*tooth : 9.14f+.42f*bend;
                    reach=Mathf.Lerp(reach,Mathf.Max(.85f,(run-radius)/WetRun),Mathf.Abs(offset));
                }
                return Mathf.Lerp(reach,apron,weight);
            }

            private static float Lip(float z, int side) =>
                .07f + .47f * Spur(z, side) + .26f * Mathf.PerlinNoise(76 + z * .29f, side + 13.7f);

            private static Color LinearTint(uint paint)
            {
                Color rgb = new Color32((byte)(paint >> 16), (byte)(paint >> 8), (byte)paint, 0);
                return rgb.linear;
            }

            // The material supplies the actual wet response. Iron and algae
            // stain the splash zone. Moss takes hold on sheltered shelves.
            // Use world coordinates so adjacent fragments share the pattern.
            private static Color Weather(Vector3 p, Vector3 normal, Color stone, float light)
            {
                float seep = Mathf.PerlinNoise(37 + .61f * p.x + .26f * p.y, 55 + .72f * p.z - .27f * p.y);
                float above = p.y - ValleyFall.Water;
                if (above < 1.72f)
                {
                    float line = .29f + .96f * seep;
                    float iron = 1 - Smooth(line - .32f, line + .44f, above);
                    stone = Color.Lerp(stone, new Color(.258f, .194f, .118f, 0), iron * .56f);
                }
                float moss = Smooth(.37f, .75f, seep + .16f * normal.y) * Smooth(.48f, 1.52f, above);
                Color lichen = new Color(.26f, .316f, .109f, 0);
                return Color.Lerp(stone, lichen, moss * (.34f + .57f * Mathf.Max(0, normal.y)))
                       * (light * (.78f + .39f * seep));
            }

            // CU-W01. Broad willow patches colonise the head of a gravel
            // bar. Smaller shoots reach down the slips between tilted plates.
            // Anchor to the generated section, clear of all upper girders.
            private void BarGrowth(Vector3[] previous, Vector3[] current, int side)
            {
                float z=current[0].z;
                if (z<IntakeEnd)
                {
                    // The low landings need a full open deck. Even the
                    // tallest tuft here grows from the splash ledge below it.
                    Vector3 foot=Vector3.Lerp(previous[4],current[4],Range(.16f,.84f))-Up(.09f);
                    if (Unit()<.49f) Bush(foot,Range(.74f,1.05f),Unit()<.17f);
                    else Sedge(foot,Range(.56f,.93f),Unit()<.24f,10);
                    return;
                }
                float width=Bank-side*current[4].x;
                if (width<2.1f) return;
                float stand=.5f+.5f*Mathf.Sin(.37f*z+.91f*side+Mathf.Sin(.14f*z));
                if (stand<.19f) return;
                Vector3 along=current[0]-previous[0];
                float yaw=Mathf.Atan2(along.z,along.x);
                float cover=Smooth(2.1f,8,width);
                for (int j=0;j<3;j++)
                {
                    if (Unit()>.43f+.53f*stand) continue;
                    Vector3 root=Vector3.Lerp(previous[j],current[j],Range(.11f,.86f));
                    float rise=Range(.41f,.84f)+.38f*cover;
                    if (j!=1 && Unit()<.55f)
                    {
                        Slab(root-Up(.71f*rise),Range(.83f,1.74f),rise,Range(.44f,.95f),
                            yaw+Range(-.28f,.28f),Granite(random.Next(6)),7);
                        root=crown[3];
                    }
                    float height=Range(.54f,1.05f)+cover*.65f;
                    if (j==2 || stand<.34f) Sedge(root-Up(.08f),height*.86f,Unit()<.31f,10);
                    else Bush(root-Up(.11f),height,Unit()<.16f);
                }
            }

            public void Channel(int side, bool ridge, Outcrop? bankPines, Outcrop? innerPines,
                                RidgeMap? survey)
            {
                float mouth=survey!=null ? SurveyReach(survey)*.001f : float.PositiveInfinity;
                // A stitched bank descends in steps to the waterline. The wave
                // cut, split along the bedding plane and dry cap meander at
                // different wavelengths, leaving pockets of deep blue water.
                if (!ridge)
                    Rock.Box(side * 10.39f, -3.012f, 0, .78f, 6, Extent * 2, 0x847c74);
                else if(survey==null)
                    foreach (int end in new[] { -1, 1 })
                    {
                        Rock.Box(side * 10.39f, -3, end * (Extent + DivideReach) * .5f, .78f, 6, Extent - DivideReach, 0x847c74);
                    }
                var row = new Vector3[6];
                var last = new Vector3[6];
                // The same two mesh batches, with a separate stream so the
                // new reaches cannot reseed the playable river or its trees.
                bool free=survey?.FreePlacement==true;
                var bars=free ? new Landscape(leaves,7183+side*823,true,Rock) : null;
                float Section(float z,out float edge)
                {
                    edge=ridge ? RiverToe(side,z,mouth,free,survey) : side*Bank;
                    var profile=survey?.RiverAt(side,z) ?? default;
                    float run=side*(profile.Toe-profile.Wet)/WetRun;
                    if(profile.Blend==1) return run;
                    float reach=Reach(z,side,ridge,free);
                    float taper=free ? CoastTaper : 6;
                    if(z>mouth-taper) reach*=1-Smooth(mouth-taper,mouth,z);
                    return Mathf.Lerp(reach,run,profile.Blend);
                }
                int[] lower = rimA, upper = rimB;
                Color bedrock = LinearTint(0xaaa59b);
                bool first = true;
                float Pitch(float v) => ridge ? (v >= -76 && v < 76 ? .5f : GridPitch) :
                    Mathf.Abs(v) < 66 ? Range(.36f, .87f) : Range(1.2f, 3.2f);
                // Follow the complete survey, including the final clipped station.
                float lastZ=ridge && survey!=null ? RiverBanks.SurveyJoin : DivideReach;
                for (float z = ridge ? -DivideReach : -210; ridge ? z <= lastZ : z < 210;
                    z = ridge ? Mathf.Min(lastZ,z+Pitch(z)) : z+Pitch(z))
                {
                    if (z >= mouth-.0005f) z=mouth;
                    float reach=Section(z,out float toe);
                    float bank=side*toe;
                    float top = Lip(z, side) * Smooth(0, 1.5f, reach);
                    row[0] = new Vector3(side * bank, 0, z);
                    row[1] = new Vector3(side * (bank - .31f * reach), top, z);
                    row[2] = new Vector3(side * (bank - .72f * reach), top - Range(.17f, .57f), z);
                    row[3] = new Vector3(side * (bank - .95f * reach), Range(-1.83f, -.6f), z);
                    row[4] = new Vector3(side * (bank - reach * Range(.83f, 1.12f)), Range(-3.2f, -2.3f), z);
                    row[5] = new Vector3(side * (bank - reach * 1.31f), -4.47f, z);
                    float point=ridge ? side*LowerBend(z) : 0;
                    if (point>0)
                    {
                        // Settle the widened spit into an inclined ledge
                        // before its toe breaks through the foam line.
                        row[3].y=Mathf.Lerp(row[3].y,-2.17f,point);
                        row[4]=Vector3.Lerp(row[4],new Vector3(side*(bank-1.08f*reach),-3.28f,z),point);
                    }
                    float surveyed=survey?.RiverAt(side,z).Blend ?? 0;
                    if (free && z>IntakeEnd || surveyed>0)
                    {
                        // Gravel slopes out into a quiet tail. Cut directly
                        // through mean water at the same lip as the flow mesh.
                        float mix=Mathf.Max(surveyed,free ? UpperBend(z) : 0);
                        float low=Smooth(1,5,reach);
                        row[1].y=Mathf.Lerp(row[1].y,-.33f-1.06f*low,mix);
                        row[2].y=Mathf.Lerp(row[2].y,-1.74f-1.12f*low,mix);
                        row[3].y=Mathf.Lerp(row[3].y,-2.83f-.82f*low,mix);
                        row[4]=Vector3.Lerp(row[4],new Vector3(side*(bank-WetRun*reach),ValleyFall.Water,z),mix);
                        row[5].y-=mix*1.4f;
                    }
                    if (ridge)
                    {
                        // Lower only the dry crest. Keep the paved edge at
                        // zero and the two water-intersection rings unchanged.
                        if (PermitCut(z, 0, survey))
                        {
                            row[1].y = -.66f;
                            row[2].y = PermitBed;
                        }
                        // Apron vertices and backing fill meet on the same
                        // two-metre seam even where the cliff samples are finer.
                        float start = Mathf.Floor(z/GridPitch)*GridPitch;
                        row[0].x = z>=mouth ? side*Bank : Mathf.Lerp(RiverToe(side,start,mouth,free,survey),
                            RiverToe(side,start+GridPitch,mouth,free,survey), (z-start)/GridPitch);
                        // The tributary cuts through the cliff as well as
                        // the dry tile. Lower the backing and all six rings
                        // together, leaving the actual bridge seats intact.
                        float floor=RiverBanks.ForkFloor(survey,side,z);
                        if(survey!=null && z<RiverBanks.Outlet)
                            floor=Mathf.Min(floor,SouthernSound(survey,row[0].x,z,0));
                        if(floor<0)
                            for(int j=0;j<row.Length;j++)row[j].y=Mathf.Min(floor,row[j].y);
                        if (!first)
                        {
                            Vector3 a = last[0], b = row[0];
                            if (side < 0) (a, b) = (b, a);
                            Rock.Quad(a, a - Up(6), b - Up(6), b, 0x847c74);
                            // The meandering edge may be landward of a straight
                            // bridge foot. Cap the dry gap at grade, sharing each
                            // interpolated rim edge. Keep wet triangles unchanged.
                            if (survey != null && PermitCut(z, 1, survey))
                            {
                                Vector3 LipAt(Vector3 edge) => PermitCut(edge.z, 0, survey)
                                    ? new Vector3(side * Mathf.Min(Bank, side * edge.x), 0, edge.z) : edge;
                                Vector3 u = LipAt(a), v = LipAt(b);
                                if (survey.FreePlacement)
                                {
                                    // Extend the real pavement UVs around
                                    // the bend instead of a strip of blank
                                    // cliff stone at the end of each deck.
                                    int Top(Vector3 p)
                                    {
                                        float lane=Road(p.x,p.z);
                                        return Rock.Add(p,Vector3.up,new Color32(128,128,128,0),
                                            new Vector4(lane,0,0,-2));
                                    }
                                    if (u != a) Rock.Face(Top(u),Top(b),Top(a));
                                    if (v != b) Rock.Face(Top(u),Top(v),Top(b));
                                }
                                else
                                {
                                    if (u != a) Rock.Triangle(u, b, a, 0x998e80);
                                    if (v != b) Rock.Triangle(u, v, b, 0x998e80);
                                }
                                if (u != a || v != b)
                                    Rock.Quad(u, u + Up(PermitBed), v + Up(PermitBed), v, 0x847c74);
                            }
                        }
                    }
                    // Share the cross-section between adjacent strips. Keep the
                    // original diagonals used to intersect the water plane.
                    for (int j = 0; j < row.Length; j++)
                    {
                        Vector3 down = row[Mathf.Min(j + 1, 5)] - row[Mathf.Max(j - 1, 0)];
                        Vector3 along = first ? Vector3.forward : row[j] - last[j];
                        Vector3 n = Vector3.Cross(down, along).normalized * side;
                        if (n.sqrMagnitude < .1f) n = Vector3.up;
                        float light = j == 0 || j == 3 ? .67f : .87f;
                        upper[j] = Rock.Add(row[j], n, Weather(row[j], n, bedrock, light));
                    }
                    if (!first && reach + Mathf.Abs(last[1].x - last[0].x) > .001f)
                    {
                        for (int j = 0; j < 5; j++)
                        {
                            int a = lower[j], b = lower[j + 1], c = upper[j + 1], d = upper[j];
                            if (side > 0) Rock.Face(a, b, c, d);
                            else Rock.Face(d, c, b, a);
                        }
                        if (last[0].y>=0 && row[0].y>=0 &&
                            (point>.46f || z>UpperStart && z<mouth-4))
                            bars?.BarGrowth(last,row,side);
                    }
                    first = false;
                    (last, row) = (row, last);
                    (lower, upper) = (upper, lower);
                    if (ridge && z>=lastZ || z>=mouth) break;
                }

                for (float z = -121; z < 130; z += Range(.56f, 1.39f))
                {
                    // Keep the original west/east draw schedule. Changing
                    // which rocks consume a draw upstream would reseed the
                    // opposite bank in the shared crossing wake grid.
                    if ((ridge ? Mathf.Abs(z) : RescueRoad(z))<6.1f || Reach(z,side,ridge,free)<.53f) continue;
                    float reach=Section(z,out float edge);
                    float radius = Range(.58f, 1.48f);
                    float high = Lip(z, side);
                    bool cutting = ridge && PermitCut(z, .55f, survey);
                    Vector3 Origin(float depth, float y, float offset = 0)
                    {
                        // Replant along the lowered ledge, preserving the
                        // original stream of random draws for both banks.
                        if (cutting && y > -3) return new Vector3(edge - side * reach * .31f, -.73f, z + offset);
                        float x = edge - side * reach * depth;
                        return new Vector3(x, y, z + offset);
                    }
                    // The inhabited Ridge banks have their own courses of
                    // exposed rock. Keep the original fill farther upriver.
                    if (!ridge || Mathf.Abs(z) > 72)
                    {
                        bool opening=ridge && (RiverBanks.ForkFloor(survey,side,z)<0 ||
                            survey!=null && z+radius*1.4f>=RiverBanks.SurveyJoin);
                        // Free surveys can extend beyond the dressed central
                        // reach. Compress those slabs around the original
                        // waterline as well, leaving their submerged roots.
                        bool landing=survey?.FreePlacement==true && PermitCut(z,radius*2,survey);
                        Slab(Origin(.71f, -3.9f), Mathf.Min(reach * .45f, radius),
                             3.79f + high * Range(.8f, 2.35f), radius * 1.26f, Range(-.26f, .29f),
                             Granite(random.Next(6)),
                             landing: landing, omit: opening);
                        Slab(Origin(1.06f, -4.48f), radius * .86f, Range(.81f, 2.16f), radius,
                             Range(-.64f, .43f), Granite(random.Next(6)), omit: opening);
                    }
                    if (Mathf.Abs(z) > 72) continue;
                    for (int j = 0; !ridge && j < 4; j++)
                    {
                        float size = Range(.25f, 1);
                        Vector3 foot = Origin(Range(1, 1.46f), -4.19f, Range(-.69f, .87f));
                        Slab(foot, size, Range(.46f, 1.21f), size * Range(.65f, 1.19f), Range(-.6f, .76f),
                             Granite(j), 5);
                    }
                    // Keep the low growth below the surveyed landing.
                    float growth = cutting ? .16f : 1;
                    for (int j = 0; j < 6; j++)
                    {
                        Vector3 tuft = Origin(Range(.09f, .43f), high * .56f - .08f, Range(-.49f, .49f));
                        Sedge(tuft, growth * Range(.33f, .78f), j % 2 == 0, 7);
                    }
                    if (Unit() < .44f)
                        Bush(Origin(.29f, high * .51f), growth * Range(.35f, 1.15f), Unit() < .28f);
                }

                // Offset the twin headlands instead of mirroring their foliage.
                // The southern trees are deliberately lower than the north.
                float[] roots = side < 0
                    ? new[] { -37.2f, -25.9f, -20.8f, -15.7f, -12.1f, 14.9f, 17.4f, 34.4f, 36.2f, 39.6f }
                    : new[] { -31.1f, -19.8f, -11.3f, -9.6f, 9.8f, 12.8f, 15.3f, 35.8f, 41.3f, 42.9f };
                // Keep the working landings and their sightlines clear. Retain the
                // original height draws so moving a tree cannot reseed the next bank.
                float[] berths = !ridge ? roots : side < 0
                    ? new[] { -37.2f, -25.9f, -20.8f, -31.3f, -34.1f, -41.6f, -43.9f, 48.6f, 51.6f, 56.1f }
                    : new[] { -31.1f, -35.4f, -25.4f, -28.3f, -38.4f, -41.2f, -44.5f, 50.7f, 54.2f, 57.9f };
                for (int tree = 0; tree < roots.Length; tree++)
                {
                    float z = berths[tree];
                    float reach=Section(z,out float edge);
                    float high = Lip(z, side);
                    float h = roots[tree] > 32 ? Range(4.9f, 9.4f) : roots[tree] < -13 ? Range(3.1f, 5.8f) : Range(1.88f, 3.55f);
                    var p = new Vector3(edge - side * reach * .28f, high - .14f, z);
                    // Coppice the lip below the pit stair. Keep both stems
                    // and the same seed sequence on either side of the cut.
                    float rise = ridge && side < 0 && z > 48 ? h * .22f : h;
                    // Reuse the inactive bank batch for the whole displaced
                    // tree. Consume its draws so neither riverbank is reseeded.
                    var hidden = survey != null && PermitCut(z, 3, survey) ? innerPines : null;
                    Pine(p, rise, h > 6 ? 40 : 29, Unit() < .16f, ridge, hidden);
                    if (h > 4) Pine(p + new Vector3(-side * .51f, -.11f, 1.26f), rise * .61f, 17, false, ridge, hidden);
                }
                for (float z = 46; z < 160; z += Range(3, 10))
                {
                    foreach (int sign in new[] { -1, 1 })
                    {
                        float root = ridge && sign > 0 ? 61 + (z - 46) * (99f / 114) : sign * z;
                        float reach=Section(root,out float edge);
                        // Preserve the random stream even for excluded quay pines.
                        var pine = new Vector3(edge - side * reach * .31f, -.07f, root);
                        bool upstream = root > (RidgeMap.ShelfEntry-RidgeMap.MaxStation)*.001f - 8;
                        bool behindQuay = upstream && side*pine.x > RidgeMap.ShelfNear*.001f - 6;
                        // The newer inner lane can also cover the remaining
                        // river pines. Its own roots follow the displaced bank.
                        bool dryCut = survey?.FreePlacement == true && PermitCut(root,4,survey);
                        Pine(pine, Range(3.1f, 7.6f), 13, false, ridge,
                            behindQuay ? bankPines : upstream || dryCut ? innerPines : null);
                    }
                }
                var log = new Vector3(side * 8.91f, .4f, side < 0 ? (ridge ? -30 : -13) : 14);
                if (ridge && survey?.FreePlacement == true)
                {
                    float z = (survey.MainY-survey.BridgeShores[0].Max)*.001f - 9;
                    log = new Vector3(RiverX(side*Bank,z) - side*.31f*Reach(z,side,true), Lip(z,side)-.04f,z);
                }
                else if (ridge && side > 0)
                {
                    // Seat the displaced timber on the crest of a dry reach.
                    const float z = -34;
                    log = new Vector3(RiverX(Bank,z) - .31f * Reach(z,side,true), Lip(z,side) - .04f, z);
                }
                Fallen(log, side);
            }

            // Form the original contact rings first. A ring may be reshaped
            // only where every face touching it clears the water plane.
            private void Slab(Vector3 foot, float width, float height, float depth, float yaw,
                              uint paint, int sides = 8, bool landing = false,
                              bool tidal = false, bool omit = false)
            {
                Vector3 along = Radial(yaw);
                Vector3 across = new Vector3(-along.z, 0, along.x);
                Vector3 shift = along * (width * Range(-.18f, .14f)) + across * (depth * Range(-.09f, .13f));
                float phase = Range(0, .7f);
                float tilt = Range(-.17f, .22f);
                float crossTilt = Range(-.12f, .12f);
                float rim = Range(.54f, .83f);
                float split = Range(.23f, .51f);
                Vector3 apex = foot + Up(height) + shift;
                bool tall = height >= .52f;
                bool dryBase = true, drySplit = true, dryShoulder = true, dryTop = apex.y > ValleyFall.Water;
                float narrowest = height;
                for (int i = 0; i < sides; i++)
                {
                    float angle = phase + (i + Range(-.16f, .16f)) * 2 * Mathf.PI / sides;
                    float x = Mathf.Cos(angle), z = Mathf.Sin(angle);
                    float reach = Range(.83f, 1.03f) / Mathf.Lerp(1, Mathf.Max(Mathf.Abs(x), Mathf.Abs(z)), .63f);
                    Vector3 delta = (along * (x * width) + across * (z * depth)) * reach;
                    float y = height * (x * tilt + z * crossTilt);
                    baseRing[i] = foot + delta * 1.08f - Up(.08f + height * .24f);
                    fractured[i] = foot + delta * Range(.92f, 1.14f) + Up(height * split + y * .34f);
                    shoulder[i] = foot + delta * Range(.79f, .99f) + Up(height * Range(.65f, .88f) + y * .68f)
                                  + shift * .8f;
                    crown[i] = apex + delta * (rim * Range(.78f, 1.04f)) + Up(y);
                    dryBase &= baseRing[i].y > ValleyFall.Water;
                    drySplit &= fractured[i].y > ValleyFall.Water;
                    dryShoulder &= shoulder[i].y > ValleyFall.Water;
                    dryTop &= crown[i].y > ValleyFall.Water;
                    narrowest = Mathf.Min(narrowest, shoulder[i].y - fractured[i].y);
                }
                // A new mouth removes the slab without advancing the next
                // bank's random sequence by a different number of draws.
                if(omit)return;
                bool shapeTop = dryShoulder && dryTop;
                bool shapeShoulder = shapeTop && (tall ? drySplit : dryBase);
                bool fissure = shapeShoulder && height > 1.38f && Mathf.Abs(foot.z) < 53 &&
                               narrowest > .16f && (phase < .49f || height > 3);
                float smallRadius = Mathf.Min(width, depth);
                // Vary the degree and direction of abrasion. A windward face
                // can retain a steep wall while its lee side crumbles away.
                for (int i = 0; i < sides; i++)
                {
                    Vector3 p = shoulder[i];
                    Vector3 outward = p - foot;
                    outward.y = 0;
                    float grains = Mathf.PerlinNoise(26 + p.x * .96f, 19 + p.z * .83f);
                    float sweep = Vector3.Dot(outward.normalized, along);
                    float wear = Mathf.Clamp01(.09f + grains * .76f + sweep * (.27f - phase));
                    if (shapeShoulder)
                        shoulder[i] -= outward * (.037f + wear * wear * .26f);
                    if (shapeTop)
                    {
                        Vector3 crest = Vector3.Lerp(crown[i], apex, .12f + .52f * wear);
                        crest.y = Mathf.Max(shoulder[i].y + .028f * height,
                                            crest.y - height * (.034f + .154f * wear));
                        crown[i] = crest;
                    }
                    if (!fissure) continue;
                    // Water exploits inclined joints. A thin dark recess under
                    // the broken lip catches a shadow in grazing light.
                    float drift = .21f * Mathf.Sin(.63f * p.z + .47f * p.x) + .19f * (grains - .5f);
                    float bed = .51f + drift;
                    float gap = shoulder[i].y - fractured[i].y;
                    // The river exposes one continuous bedding plane across
                    // neighbouring blocks. Let it run out at the margins.
                    if (foot.y < -3) bed = (-1.48f + 1.34f * drift - fractured[i].y) / gap;
                    opening[i] = Smooth(.19f, .61f, grains) * Smooth(.01f, .26f, Mathf.Min(bed, 1 - bed));
                    bed = Mathf.Clamp(bed, .12f, .89f);
                    float notch = Mathf.Min(.18f, smallRadius * .18f) * opening[i];
                    Vector3 cut = notch * outward.normalized;
                    ledge[i] = Vector3.Lerp(fractured[i], shoulder[i], bed - .075f) + .17f * cut;
                    joint[i] = Vector3.Lerp(fractured[i], shoulder[i], bed) - cut;
                    overhang[i] = Vector3.Lerp(fractured[i], shoulder[i], bed + .058f) + .43f * cut;
                }

                // Compress each exposed outcrop around the water plane. This
                // leaves the original intersection on every edge unchanged.
                if (landing)
                {
                    float scale = 1;
                    float peakY=apex.y;
                    for (int i=0; i<sides; i++) peakY=Mathf.Max(peakY,Mathf.Max(shoulder[i].y,crown[i].y));
                    if (peakY > PermitBed) scale=(PermitBed-ValleyFall.Water)/(peakY-ValleyFall.Water);
                    float Low(float y) => ValleyFall.Water + (y - ValleyFall.Water) * scale;
                    apex.y = Low(apex.y);
                    tilt *= scale;
                    crossTilt *= scale;
                    for (int i = 0; i < sides; i++)
                    {
                        baseRing[i].y = Low(baseRing[i].y);
                        fractured[i].y = Low(fractured[i].y);
                        shoulder[i].y = Low(shoulder[i].y);
                        crown[i].y = Low(crown[i].y);
                    }
                }

                // One vertex per joint around a ring. Blend adjacent slopes
                // using their directions, so a long face doesn't flatten a lip.
                Color tint = LinearTint(paint);
                int[] prior = rimA, next = rimB;
                int Point(Vector3 p,Vector3 n,float light)
                {
                    var color=Weather(p,n,tint,light);
                    if (!tidal) return Rock.Add(p,n,color);
                    // Follow the adjacent wet cut up the rock. A negative
                    // setback denotes rock, never a dry road receiver.
                    return Rock.Add(p,n,Color.Lerp(new Color(.59f,.55f,.47f,0)*light,color,.38f),
                        new Vector4(-1,0,p.y-ValleyFall.Water,21));
                }
                void Ring(Vector3[] points, Vector3[]? below, Vector3[]? above, float exposure)
                {
                    for (int i = 0; i < sides; i++)
                    {
                        Vector3 p = points[i];
                        Vector3 arc = points[(i + 1) % sides] - points[(i + sides - 1) % sides];
                        Vector3 slope = ((above == null ? apex : above[i]) - p).normalized;
                        if (below != null) slope += (p - below[i]).normalized;
                        Vector3 n = Vector3.Cross(slope, arc).normalized;
                        if (n.sqrMagnitude < .1f) n = Vector3.up;
                        float light = points == joint ? Mathf.Lerp(.92f, exposure, opening[i]) : exposure;
                        next[i] = Point(p,n,light);
                    }
                    if (below != null)
                    {
                        for (int i = 0; i < sides; i++)
                        {
                            int j = (i + 1) % sides;
                            Rock.Face(prior[i], next[i], next[j], prior[j]);
                        }
                    }
                    (prior, next) = (next, prior);
                }
                Ring(baseRing, null, tall ? fractured : shoulder, .54f);
                if (tall) Ring(fractured, baseRing, fissure ? ledge : shoulder, .82f);
                if (fissure)
                {
                    Ring(ledge, fractured, joint, .96f);
                    Ring(joint, ledge, overhang, .39f);
                    Ring(overhang, joint, shoulder, .78f);
                }
                Ring(shoulder, fissure ? overhang : tall ? fractured : baseRing, crown, .98f);
                Ring(crown, shoulder, null, 1.05f);
                Vector3 top = (Vector3.up - along * tilt - across * crossTilt).normalized;
                int tip = Point(apex,top,1.09f);
                for (int i = 0; i < sides; i++) Rock.Face(tip, prior[(i + 1) % sides], prior[i]);
            }

            private void Chip(Vector3 p, float radius)
            {
                Vector3 u = Radial(Range(0, 6.28f)) * radius;
                Vector3 v = new Vector3(-u.z, 0, u.x) * Range(.35f, 1);
                Vector3 crest = p + Up(radius * Range(.29f, .72f)) - u * .22f;
                Vector3 a = p + u, b = p + v, c = p - u, d = p - v;
                uint tint = Granite(random.Next(6));
                Rock.Triangle(crest, b, a, tint);
                Rock.Triangle(crest, c, b, tint);
                Rock.Triangle(crest, d, c, tint);
                Rock.Triangle(crest, a, d, tint);
            }

            private void GrassBed(Vector3 center, float length, float width, float height,
                                  float angle, bool dry, int clumps)
            {
                Vector3 along = Radial(angle);
                Vector3 side = new Vector3(-along.z, 0, along.x);
                float bend = Range(-.54f, .54f);
                float phase = Range(0, 6.28f);
                for (int i = 0; i < clumps; i++)
                {
                    // Roots follow a bent swale. Taller, closer growth near
                    // the damp center thins out into broken, short edges.
                    float radius = Mathf.Sqrt((i + .19f) / clumps);
                    float angleInBed = i * 2.39996f + phase;
                    float u = radius * Mathf.Cos(angleInBed);
                    float v = radius * Mathf.Sin(angleInBed);
                    Vector3 p = center + along * (length * u) + side * (width * (v + u * u * bend));
                    if (Mathf.Abs(p.x) < 10.04f || Verge(p.x, p.z) < .093f) continue;
                    float rise = height * Range(.83f, 1.21f) * (1.2f - radius * .61f);
                    Sedge(p, rise, dry, i < 4 ? 6 : 4);
                }
            }

            public void Scree(bool ridge)
            {
                // Ridge vegetation and all road shoulders are baked alongside
                // their own terrain tiles. They never enter the shoreline map.
                if (ridge) return;
                for (int i = 0; i < 913; i++)
                {
                    float x = Range(10.76f, 73) * (i % 2 == 0 ? 1 : -1);
                    float z = Range(-30, 47);
                    float verge = Verge(x, z);
                    if (verge < .28f) continue;
                    float damp = Meadow(x, z);
                    Vector3 root = new Vector3(x, -.021f, z);
                    if (damp + Range(-.21f, .24f) > .44f)
                    {
                        float broad = Range(.53f, 1.05f);
                        float height = Range(.33f, .47f);
                        GrassBed(root, broad * 1.78f, broad * .86f, height, Range(-.47f, .73f),
                                 damp < .46f, 13);
                        if (verge > 1.2f && Unit() < .23f)
                        {
                            bool amber = Unit() < .18f;
                            Bush(root, Range(.31f, .52f), amber);
                            Bush(root + Radial(1.68f) * .53f, Range(.21f, .38f), amber);
                        }
                    }
                    if (verge > 1.1f && Unit() < .23f)
                    {
                        float w = Range(.37f, 1.25f);
                        Slab(new Vector3(x, -.033f, z), w, Range(.089f, .24f), w * Range(.37f, .86f),
                             Range(-.25f, .39f), Granite(i), 6);
                    }
                    if (damp > .48f) continue;
                    for (int j = 0; j < 5; j++)
                    {
                        Vector3 p = new Vector3(x + Range(-1.24f, 1.24f), -.012f, z + Range(-.58f, .58f));
                        if (Mathf.Abs(p.x) > 10 && Verge(p.x, p.z) > -.15f) Chip(p, Range(.054f, .29f));
                    }
                }

                // Concentrate detail along the ditch and leave the traffic
                // lanes exposed. Ballast catches on the outer lip of a drift.
                foreach (int sign in new[] { -1, 1 })
                foreach (int route in new[] { 0, ValleyWorks.RescueStation })
                foreach (int side in new[] { -1, 1 })
                {
                    for (float x = 10.6f; x < 86; x += Range(1.31f, 3.72f))
                    {
                        float bend = Mathf.Max(0, x - 51);
                        float z = route + side * Range(5.34f, 6.07f) + bend * bend * .0038f;
                        if (Verge(sign * x, z) < -.12f) continue;
                        var p = new Vector3(sign * x, -.017f, z);
                        GrassBed(p, Range(.83f, 1.97f), Range(.26f, .81f), Range(.29f, .44f),
                                 Range(-.19f, .17f), Meadow(p.x, p.z) < .44f, 11);
                        for (int j = 0; j < 3; j++)
                            Chip(p + Vector3.right * Range(-.63f, .74f), Range(.1f, .247f));
                    }
                }
            }

            // The player and the server already share a horizontal command
            // plane. Leave the outer two-metre cell and its normal halo flat.
            private static float FieldEdge(float x, float z) =>
                Mathf.Min(Mathf.Max(Mathf.Abs(Mathf.Abs(x)-246f) - 24f, Mathf.Abs(z-14)-89),
                    Mathf.Max(Mathf.Abs(x) - .001f * RidgeLayout.FieldHalfWidth,
                    Mathf.Max(.001f * (RidgeLayout.SouthY - RidgeLayout.MaxY) - z - 12,
                        z - 12 - .001f * (RidgeLayout.SouthY - RidgeLayout.MinY))));

            // Signed metres from the main road on the lower shelf.
            // Pier traces elsewhere come from the surveyed approaches.
            private static float Road(float x, float z)
            {
                float d = Mathf.Max(0, Mathf.Abs(x)-55);
                float bend = Smooth(0,56,d)*((x<0 ? -.17f : -.28f)*d+8*Mathf.Sin(.057f*d));
                float approach = Smooth(0,21,d)*(1-Smooth(.001f*RidgeLayout.FieldHalfWidth-55,
                    .001f*RidgeLayout.FieldHalfWidth-2,d));
                return z-Mathf.Lerp(bend,.94f*Mathf.Sin(.083f*d),approach);
            }

            // Match the harvest bands in ValleySurface. The ground mesh,
            // retaining courses and orchard rows all use these same levels.
            private const float Tier = 2.35f;

            // The two farm tracks bend uphill between the retaining courses.
            // Use the same strip for the ramp, wall openings and grass cover.
            private static float FieldTrack(float x, float z)
            {
                float across = Mathf.Abs(x);
                if (across <= 90 || across >= 143 || x * (z - 13) >= 0) return 0;
                float run = across - 90;
                float turn = x > 0 ? .84f * run + 3.4f * Mathf.Sin(.15f * run)
                                   : .57f * run - 2.8f * Mathf.Sin(.19f * run);
                float edge = Mathf.Abs(Mathf.Abs(z - 13) - 37 - turn);
                return (1 - Smooth(1.25f, 5.5f, edge)) * Smooth(0, 8, run) * (1 - Smooth(37, 53, run));
            }

            // Four different watersheds drain toward the main gorge. Branches
            // join from above the wards. A wide eroded shoulder surrounds a
            // narrower cut whose damp floor continues under the tree line.
            private static float Wash(float x, float z, float warp, float shoulder)
            {
                float a = Mathf.Abs(x);
                float head = z > 13 ? (x < 0 ? 53 : 65) : (x < 0 ? 60 : 51);
                float fall = x < 0 ? .32f : .49f;
                float line = Mathf.Abs(z - 13) - head - a * fall + warp * 17 + (shoulder - .5f) * 5;
                float branch = Mathf.Max(0, a - (x < 0 ? 57 : 73));
                float tributary = Mathf.Abs(line - branch * (.67f + warp * .43f));
                float distance = Mathf.Min(Mathf.Abs(line), tributary * 1.35f);
                return .57f * (1 - Smooth(0, 8, distance)) + .43f * (1 - Smooth(2, 26, distance));
            }

            // Keep the entire occupied shelf planar. The two roads retain
            // their grades beyond it. Stepped parcels sit on opposite flanks
            // while eroded spurs and wooded gullies enclose the other wards.
            private static float Relief(float x, float z, out float farm, out float drain, float flank,
                float northReach=DivideReach)
            {
                float along = Mathf.Abs(z - 13);
                float across = Mathf.Abs(x);
                float foot = Mathf.Max(across - 68, along - 44);
                farm = drain = 0;
                if (foot <= 0 || across <= Bank) return 0;
                // CU-W01 and CW-W01 look along the water. Widen the floodplain
                // upstream of the workshops so a high shoulder cannot trace
                // the same steep, straight-sided cut all the way to the sky.
                float inland = Smooth(32, 153, foot);
                float bank = Smooth(Bank, 53 + 48 * inland, across);
                float rim = z>0 ? northReach : DivideReach;
                float skirt = (1 - Smooth(flank-51,flank,across)) *
                    (1 - Smooth(rim-60,rim,Mathf.Abs(z)));
                float warp = Mathf.PerlinNoise(87 + x * .012f, 62 + z * .011f) - .5f;
                float u = x + 24 * warp;
                float v = z + 15 * warp;
                float fold = Mathf.PerlinNoise(37 + u * .009f + v * .004f, 59 + v * .014f);
                float crest = 2 * fold - 1;
                float ridge = 1 - crest * crest;
                float swell = Mathf.PerlinNoise(18 + x * .0048f - z * .0021f,
                                               54 + x * .0026f + z * .0054f);
                float shoulder = Mathf.PerlinNoise(23 + u * .039f, 39 + v * .024f);
                float crag = Mathf.PerlinNoise(60 + x * .083f, 65 + z * .069f);
                float gap = Mathf.Abs(Road(x, z));
                float pass = Smooth(8, 20 + 17 * inland, gap) + Smooth(190, 270, across);
                float wash = Wash(x, z, warp, shoulder);
                drain = wash * Smooth(0, 9, foot) * Smooth(8, 14, gap) * skirt;
                // Only the long folds carry the distant silhouette. Short
                // outcrop detail stays at the scale of the nearer wooded cuts.
                float mass = 9 + 9 * Smooth(2, 77, foot) + 14 * Smooth(29, 208, foot);
                float bare = mass * (.09f + .66f * swell + .28f * ridge);
                bare += (shoulder - .35f) * (5 - 4 * inland);
                bare += (crag - .5f) * Mathf.Min(1.75f, .083f * foot) * (1 - inland);
                float cut = Smooth(0, 17 + 12 * warp, foot);
                float hill = Mathf.Lerp(bare, Mathf.Min(bare, .108f * foot), (.75f - .53f * inland) * wash) * cut;

                // Carry a contour round the shoulder without a right angle
                // at the corners of the level town platform.
                float bend = Mathf.Max(0, 26 - Mathf.Abs(across - along - 24));
                float soil = foot + bend * bend / 104 + warp * 9 + 1.7f * shoulder;
                float cultivated = Smooth(-9, 9, x < 0 ? z - 13 : 13 - z);
                float pasture = Mathf.Lerp(.48f * Smooth(.42f, .69f, fold), 1, cultivated);
                pasture *= Smooth(24, 41, across) * (1 - Smooth(42, 77, foot));
                pasture *= 1 - Smooth(.10f, .72f, wash);
                float benches = soil / 12.6f;
                float riser = Mathf.Floor(benches) + Smooth(.24f, .52f, Mathf.Repeat(benches, 1));
                riser = Mathf.Lerp(riser, benches + .12f, FieldTrack(x,z));
                float terrace = Tier * Mathf.Max(0, riser + .058f * (crag - .45f));
                float h = Mathf.Lerp(hill, terrace * Smooth(0, 10, foot), pasture);
                farm = pasture * Smooth(0, 8, foot) * Smooth(8, 19, gap);
                float grade = .097f * Mathf.Max(0, across - 68) * Smooth(0, 28, foot);
                float lift = Smooth(3, 32, FieldEdge(x,z));
                farm *= lift;
                drain *= lift;
                return lift * bank * skirt * Mathf.Lerp(grade, h, Mathf.Clamp01(pass));
            }

            public Outcrop Foothills(int side, int column, int row, RidgeMap shelfMap)
            {
                const int Depth = TileDepth, Pitch = GridPitch;
                // Continue both inner tiles to the common zero column.
                // Only the half-metre wake and its banks own the lower run.
                bool watershed=column==0 && row>=0;
                int first=watershed ? 0 : StripStart(column);
                int inset=watershed ? RidgeMap.ThirdHalf/RidgeMap.ReliefPitch : 0;
                int flank=FlankLimit(shelfMap)/1000;
                int width=(Mathf.Min(StripStart(column+1),flank)-first)/Pitch;
                float X(int i) => side * (first + Pitch * i);
                // Lines crossing each feeder meet the toe and the crest exactly.
                // Move the closer interior row, preserving tile seams and the
                // original two-metre shore lattice used by the water solver.
                int stationMetres=shelfMap.Station/1000;
                float limit=shelfMap.LandMargin*.001f;
                float south=(RidgeLayout.SouthY-RidgeLayout.MaxY)*.001f-stationMetres;
                int front=SurveyReach(shelfMap);
                float mouth=front*.001f;
                float northReach=Mathf.Max(mouth,DivideReach);
                // The tidal return replaces the outer hillside, including any
                // dry bank within that cut. Only the coast can plant it.
                float rear=(shelfMap.MainY-shelfMap.Bottom)*.001f;
                bool Hillside(float x,float z) => z<=mouth && (z<=rear+.001f || Mathf.Abs(x)<=limit+.001f);
                int gateToe = RidgeMap.OldNorth / 1000 - stationMetres;
                int crest = RidgeMap.ShelfEntry / 1000 - stationMetres;
                float entryA = shelfMap.GateRadius(0)*.001f;
                float entryB = shelfMap.GateRadius(1)*.001f;
                float Z(int j, int i = 0)
                {
                    int z = Pitch * (row * Depth + j);
                    if (z*1000>=front && z*1000<front+Pitch*1000) return mouth;
                    if (column>=2 && Mathf.Abs(X(i))>=limit-1)
                    {
                        int stop=(shelfMap.MainY-shelfMap.Bottom)/1000;
                        if (z==stop-1) return stop;
                    }
                    // The two regular survey rows bracketing each gate
                    // already carry its grade. Preserve the diagonal.
                    return z;
                }

                float near = RidgeMap.WidenedNear*.001f;
                float end = RidgeMap.BasinEnd*.001f;
                // The same neutral landing exists before siting, while work
                // is hidden and after a collapse. The reach is in Core mm,
                // whereas this lattice is relative to the main bridge.
                bool free = shelfMap.FreePlacement;
                var shoreBand=shelfMap.BridgeShores[0];
                float lipStart=(shelfMap.MainY-shoreBand.Max)*.001f;
                float lipEnd=(shelfMap.MainY-shoreBand.Min)*.001f;
                float LipGap(float z) => Mathf.Max(lipStart-z,z-lipEnd);
                // Keep the two enclosing rows flat at an odd-metre limit.
                float Landing(float z) => 1 - Smooth(Pitch*.5f,Pitch*5,LipGap(z));
                float BankX(float x, float z)
                {
                    // Both widths have an odd-metre seam. Move only the
                    // closest interior column to meet the tidal apron.
                    if (column>=2)
                    {
                        float seam=shelfMap.LandMargin*.001f;
                        if (Mathf.Abs(Mathf.Abs(x)-seam-1)<.01f)
                            return x-side*Smooth(rear-31,rear-4,z);
                    }
                    if (shelfMap.SurveyedDrainage(shelfMap.MainY-Mathf.RoundToInt(z*1000))) return x;
                    float original = CoastX(x,z,mouth,free);
                    if (Mathf.Abs(x) >= 65) return original;
                    // Where the channel flares past the public edge, extend
                    // the bank with a short retaining quay. Do not divert the
                    // channel, mutate the current, or move the crossings.
                    float shore = side * CoastX(side * Bank,z,mouth,free);
                    float flare = Mathf.Max(0, shore - (near - 3));
                    float apron = 1 - Smooth(4, 16, Mathf.Max(crest - z, z + stationMetres - end));
                    float shift = flare * apron;
                    // Let a ray at the exact shoe hit inside the terrain
                    // by 2 mm, within the flush plate's 3 mm edge recess.
                    // Foot below continues the new lip into the bed.
                    float shoe = RidgeMap.ThirdHalf*.001f - (z>=mouth ? 0 : .002f);
                    // On the free shelf the full channel remains open
                    // between the two shoes, even around a tight meander.
                    float heel = free ? shore-shoe : Mathf.Max(0,shore-shoe);
                    shift = Mathf.Lerp(shift,heel,Landing(z));
                    float bend = original - side * shift * Mathf.Clamp01((65 - Mathf.Abs(x))/(65 - Bank));
                    // The meandering waterline and its buried shoe still own
                    // the first vertex. Absorb the entire bend in the flat
                    // collar, leaving the sloping survey on its exact lattice.
                    const float shoeRadius=RidgeMap.ReliefShoe*.001f;
                    float u=Mathf.Clamp01((shoeRadius-Mathf.Abs(x))/(shoeRadius-Bank));
                    float aligned=x+side*(shore-shift-Bank)*u;
                    if (u>0)
                    {
                        var profile=shelfMap.RiverAt(side,z);
                        float recess=z>=mouth ? 0 : .002f*Landing(z);
                        aligned=Mathf.Lerp(aligned,x+(profile.Dry-side*(Bank+recess))*u,profile.Blend);
                    }
                    float join=Smooth(south-TerraceBlend,south-Pitch,z)*
                        (1-Smooth(end-stationMetres+Pitch,end-stationMetres+TerraceBlend,z));
                    return Mathf.Lerp(bend,aligned,join);
                }
                float PlantClearance(float r, float z)
                {
                    float home=Mathf.Max(r-limit,Mathf.Max(south-z,z-gateToe));
                    float plot=Mathf.Min(home,Mathf.Max(r-limit,Mathf.Max(crest-z,z+stationMetres-end)));
                    plot = Mathf.Min(plot,Mathf.Max(r-near,LipGap(z)));
                    // The public chart owns the shoulder beyond the mouth.
                    plot=Mathf.Min(plot,mouth-z);
                    float gate = Mathf.Min(Mathf.Abs(r - entryA),Mathf.Abs(r - entryB)) - RidgeMap.GateHalf*.001f;
                    return Mathf.Min(plot, Mathf.Max(gate, Mathf.Max(gateToe-z,z-crest)));
                }
                // The Estuary survey owns the full rise between the two
                // feeder roads, including the closed shoulders. Their
                // planting clearance cannot add a second hill to the mesh,
                // its collider, the soil mask or the escarpment pass.
                float Clearance(float r,float z)
                {
                    float gap=PlantClearance(r,z);
                    return Mathf.Min(gap,Mathf.Max(r-limit,Mathf.Max(south-z,z-mouth)));

                }
                var heights = new float[width + 3, Depth + 3];
                var farms = new float[width + 3, Depth + 3];
                var drains = new float[width + 3, Depth + 3];
                var occupied = new bool[width + 3, Depth + 3];
                for (int i = -1; i <= width + 1; i++)
                for (int j = -1; j <= Depth + 1; j++)
                {
                    int a = i + 1, b = j + 1;
                    float h = Relief(X(i), Z(j,i), out farms[a,b], out drains[a,b],flank,northReach);
                    float x=BankX(X(i),Z(j,i));
                    float shelf=RidgeLayout.Level(x) * (1-Smooth(4,55,FieldEdge(x,Z(j,i))));
                    heights[a,b] = h+shelf;
                    {
                        float r = side * x, z = Z(j,i);
                        // Reserve three terrain cells around each traversable
                        // edge, allowing for the lateral bend of the river grid.
                        float gap = Clearance(r,z);
                        float grade = 1-Smooth(6,TerraceBlend,gap);
                        // Match the rated shelf to the very edge of the wall.
                        // Both render and picking use these same triangles.
                        if (r < near) grade = Mathf.Max(grade,Landing(z));
                        // Inside the closed feeder, a distant hillside used
                        // to blend through the visible bank. Follow the same
                        // collar as sight rays, then ease back into the fold.
                        if (z>gateToe && z<crest)
                            grade=Mathf.Max(grade,1-Smooth(RidgeMap.ReliefShoe*.001f,near+3*Pitch,r));
                        heights[a,b] = watershed && Mathf.Abs(x)<=RidgeMap.ReliefShoe*.001f &&
                            shelfMap.SurveyedDrainage(shelfMap.MainY-Mathf.RoundToInt(z*1000))
                            ? shelfMap.Grade(RidgeLayout.OriginX+Mathf.RoundToInt(1000*x),
                                shelfMap.MainY-Mathf.RoundToInt(1000*z))*.001f
                            : BlendHeight(heights[a,b], shelfMap.Terrace(x,z),grade);
                        farms[a,b] *= 1-grade;
                        drains[a,b] *= 1-grade;
                        occupied[a,b] = gap < 12;
                        if (z>=mouth-24) occupied[a,b]=true;

                    }
                }

                Escarpment(shelfMap, side, heights, leaves, Vertex, Plant, Clearance, FieldEdge);

                if (column>=2)
                {
                    // At either lateral beach only the normal halo samples
                    // the seaward slope. Behind the edge the same public
                    // ground continues into the folds of SouthernSound.
                    for(int i=-1;i<=width+1;i++)
                    for(int j=-1;j<=Depth+1;j++)
                    {
                        float z=Z(j,i),x=BankX(X(i),z),r=side*x;
                        if(r<limit-3)continue;
                        if(r>limit+.001f && r<=limit+2*Pitch && z>rear+.001f && z<=mouth)
                            heights[i+1,j+1]=shelfMap.Coast.Grade(RidgeLayout.OriginX+Mathf.RoundToInt(x*1000),
                                shelfMap.MainY-Mathf.RoundToInt(z*1000))*.001f;
                        else if(r>limit && Mathf.Abs(z-rear)<.001f)
                            heights[i+1,j+1]=shelfMap.Coast.Bed(RidgeLayout.OriginX+
                                Mathf.RoundToInt(x*1000),shelfMap.Bottom)*.001f;
                        occupied[i+1,j+1]=true;
                    }
                }

                if(row<0)
                    for(int i=-1;i<=width+1;i++)
                    for(int j=-1;j<=Depth+1;j++)
                    {
                        float z=Z(j,i),x=BankX(X(i),z);
                        float ground=heights[i+1,j+1];
                        // The divide samples every fourth lattice point.
                        // Follow its actual chords between those samples,
                        // including where the central spur crosses the join.
                        float r=side*x;
                        if(z==-DivideReach && r>=Bank && r<flank)
                        {
                            float lo=Bank+DividePitch*Mathf.Floor((r-Bank)/DividePitch);
                            float a=SouthernSound(shelfMap,side*lo,z,ground);
                            float b=SouthernSound(shelfMap,side*(lo+DividePitch),z,ground);
                            heights[i+1,j+1]=Mathf.Lerp(a,b,(r-lo)/DividePitch);
                        }
                        else if(r==flank && z<rear)
                        {
                            heights[i+1,j+1]=DivideSeam(shelfMap,x,z);
                        }
                        else heights[i+1,j+1]=SouthernSound(shelfMap,x,z,ground);
                    }

                // Add the estuary's intermediate columns after this tile's
                // regular vertices so the ordinary stride stays constant.
                var cap=watershed && (row+1)*Depth*Pitch*1000>=front ?
                    ValleySea.MouthColumns(shelfMap) : null;
                var wedges=cap==null ? null : new List<(int L,int R,int South,int X)>();
                // Halo samples on every side give adjacent meshes identical
                // normals, including across the widened, meandering channel.
                Rock.BeginWatershed(width,Depth);
                for (int i = 0; i <= width; i++)
                for (int j = 0; j <= Depth; j++)
                {
                    float x = X(i), z = Z(j,i), h = heights[i + 1, j + 1];
                    float dx = heights[i + 2, j + 1] - heights[i, j + 1];
                    float dz = heights[i + 1, j + 2] - heights[i + 1, j];
                    float length = side * (BankX(X(i + 1), z) - BankX(X(i - 1), z));
                    float slope = side * dx / Mathf.Max(.01f, length);
                    float shift = watershed && z>=RiverBanks.SurveyJoin ? 0 :
                        BankX(x, Z(j + 1,i)) - BankX(x, Z(j - 1,i));
                    Vector3 n = new Vector3(-slope, 1, (slope * shift - dz) / (Z(j + 1,i) - Z(j - 1,i))).normalized;
                    float grove = Mathf.PerlinNoise(25 + .039f * x, 45 + .049f * z);
                    float recess = Mathf.Clamp01((heights[i + 2,j + 1] + heights[i,j + 1] +
                        heights[i + 1,j + 2] + heights[i + 1,j] - 4 * h) * .14f);
                    var point = new Vector3(BankX(x,z), h, z);
                    float lane = Road(point.x, z);
                    float drain = drains[i + 1,j + 1];
                    float parcel = Mathf.PerlinNoise(62 + .022f*x + .009f*z, 93 + .037f*z);
                    float field = farms[i + 1,j + 1];
                    // End the planted rows on a grass headland before each
                    // retaining lip. Moist hollows separate working parcels.
                    float farm = 0;
                    // Linear RGB .5 leaves the apron transition unchanged.
                    // Carry the same drainage colour into the cut rock below
                    // the soil, with cooler woodland and warm dry shoulders.
                    float margin = Mathf.Max(Mathf.Abs(x) - 70, Mathf.Abs(z - 13) - 45);
                    float fade = Smooth(0, 8, margin) * Smooth(7, 12, Mathf.Abs(lane));
                    Color soil = Color.Lerp(new Color(.26f,.43f,.29f,0), new Color(.72f,.59f,.38f,0),
                                            Smooth(.24f,.71f, .6f * parcel + .4f * grove));
                    Color stone = Color.Lerp(new Color(.27f,.31f,.34f,0), new Color(.53f,.44f,.32f,0), grove);
                    Color ground = Color.Lerp(stone, soil, Smooth(.57f,.91f,n.y));
                    {
                        int bank=watershed && i==0 ? 1 : side<0 ? 0 : 1;
                        float wet = Hollow(shelfMap.Dress(bank),point.x,z);
                        float amount = (1-Smooth(2,13,Clearance(point.x*side,z))) * Smooth(.92f,.99f,n.y);
                        Color meadow = Color.Lerp(new Color(.71f,.57f,.35f,0),
                            new Color(.21f,.43f,.32f,0),Smooth(.28f,.71f,wet));
                        ground = Color.Lerp(ground,meadow,amount*.74f);
                    }
                    if (field > 0)
                    {
                        float path = FieldTrack(x,z);
                        float rim = Mathf.Abs(h - Tier * Mathf.Round(h / Tier));
                        float crop = Smooth(.32f,.59f,parcel + .21f * (grove - .5f));
                        farm = field * (.15f + .84f * crop) * (1 - Smooth(.08f,.49f,rim)) * (1 - path);
                        float cut = Smooth(.14f,.64f,rim) * (1 - Smooth(.67f,1.14f,rim));
                        Color verge = Color.Lerp(new Color(.29f,.48f,.22f,0),
                            new Color(.85f,.75f,.41f,0), crop);
                        ground = Color.Lerp(ground,verge,field * Smooth(.72f,.97f,n.y));
                        ground *= 1 - .32f * field * cut;
                        ground = Color.Lerp(ground,new Color(.92f,.74f,.48f,0),field * path * path);
                    }
                    ground = Color.Lerp(ground, new Color(.125f,.322f,.285f,0), drain);
                    // Outside the survey, the visible beds can be salt
                    // flats, eroded ledges or the lee of a low island.
                    // Keep their substrate continuous with the grounded
                    // return woodland, including below the first crowns.
                    if(z<rear-48)
                    {
                        float outer=Smooth(48,142,rear-z)*Smooth(SoundSpine,92,Mathf.Abs(point.x));
                        float salt=1-Smooth(.24f,5.7f,h-ValleyFall.Water+1.8f*(parcel-.5f));
                        float ledge=1-Smooth(.62f,.95f,n.y+.14f*(grove-.5f));
                        float lee=Smooth(.26f,.68f,.51f*grove+.49f*parcel+.17f*recess);
                        Color wrack=Color.Lerp(new Color(.37f,.264f,.19f,0),
                            new Color(.149f,.192f,.143f,0),lee);
                        Color gravel=Color.Lerp(new Color(.17f,.165f,.143f,0),
                            new Color(.36f,.302f,.243f,0),parcel);
                        ground=Color.Lerp(ground,Color.Lerp(wrack,gravel,Mathf.Max(salt,ledge)),outer);
                        farm*=1-outer;
                    }
                    ground *= 1 - .54f * recess;
                    // Keep the catchment material on surrounding slopes. Mark
                    // the survey extent for the field surface and parcel bake.
                    bool surveyed = Clearance(point.x * side,z) <= 8;
                    // Keep the level quay on the same continuous surface as
                    // its approach. Switching the top to wall UVs here would
                    // cross both shader cutoffs within one triangle. The wall
                    // keeps its stone tag and the surveyed lip carries the bond.
                    Color pigment=Color.Lerp(new Color(.5f,.5f,.5f,0),ground,fade);
                    // The field and its baked survey share the same glades as
                    // the plants. Alpha on this surface is not emission.
                    pigment.a=shelfMap.MeadowLight(RidgeLayout.OriginX+Mathf.RoundToInt(point.x*1000),
                            shelfMap.MainY-Mathf.RoundToInt(point.z*1000))*.001f;
                    int p = Rock.Add(point, n, pigment,
                        new Vector4(lane, 0, farm, surveyed ? -2 : -1));
                    // Estuary stitches its irregular chart edge to the
                    // next full row. A second cell here would overlap it.
                    if (i == 0 || j == 0 || !Hillside(point.x,z) ||
                        Mathf.Abs(point.x)>limit+.001f && Mathf.Abs(z-rear)<.001f ||
                        i<=inset && Z(j-1,i)<RiverBanks.SurveyJoin) continue;
                    int a = p - Depth - 2;
                    if (wedges!=null && z==mouth && i<=RidgeCoast.MouthHalf/RidgeMap.ReliefPitch)
                    {
                        // Keep the ordinary NW–SE diagonal, splitting only
                        // the northern edge where another cut inserts a line.
                        int west=side<0 ? p : a+1,east=side<0 ? a+1 : p;
                        int se=side<0 ? a : p-1,sw=side<0 ? p-1 : a;
                        Rock.Face(sw,west,se);
                        wedges.Add((west,east,se,Mathf.RoundToInt(Mathf.Min(x,X(i-1))*1000)));
                        continue;
                    }
                    // X increases east and wire Y south. The west bank
                    // already splits NW–SE, the east bank runs in reverse.
                    if (side>0) Rock.WatershedFace(a + 1, p, p - 1, a);
                    else if (side > 0) Rock.WatershedFace(a, a + 1, p, p - 1);
                    else Rock.WatershedFace(a, p - 1, p, a + 1);
                }

                if(wedges!=null && cap!=null)
                    foreach(var edge in wedges)
                    {
                        int previous=edge.L;
                        int k=System.Array.BinarySearch(cap,edge.X);
                        if(k<0)throw new System.InvalidOperationException("Missing survey column at the mouth.");
                        while(++k<cap.Length && cap[k]<edge.X+RidgeMap.ReliefPitch)
                        {
                            int x=RidgeLayout.OriginX+cap[k];
                            int y=shelfMap.ShelfTop;
                            float h=shelfMap.Grade(x,y)*.001f;
                            var n=new Vector3(shelfMap.Grade(x-1000,y)-shelfMap.Grade(x+1000,y),2000,
                                shelfMap.Grade(x,y+1000)-shelfMap.Grade(x,y-1000)).normalized;
                            float lane=Road(cap[k]*.001f,mouth);
                            int middle=Rock.Add(new Vector3(cap[k]*.001f,h,mouth),n,
                                new Color(.38f,.4f,.34f,shelfMap.MeadowLight(x,y)*.001f),new Vector4(lane,0,0,-2));
                            Rock.Face(previous,middle,edge.South);
                            previous=middle;
                        }
                        Rock.Face(previous,edge.R,edge.South);
                    }

                // Sample the same diagonal as the terrain triangles. This lets
                // trunks leave the two-metre lattice without hanging above a
                // cultivated step or penetrating the slope uphill.
                Vector3 Vertex(int i, int j) =>
                    new Vector3(BankX(X(i), Z(j,i)), heights[i + 1, j + 1], Z(j,i));
                Vector3 Plant(int i, int j, Vector3 offset)
                {
                    float u = side * offset.x / Pitch, v = offset.z / Pitch;
                    if (u < 0) { i--; u++; }
                    if (v < 0) { j--; v++; }
                    Vector3 a = Vertex(i,j), c = Vertex(i + 1, j + 1);
                    if (side>0)
                    {
                        var se=Vertex(i+1,j);
                        var nw=Vertex(i,j+1);
                        return u+v<=1 ? a*(1-u-v)+se*u+nw*v : c*(u+v-1)+se*(1-v)+nw*(1-u);
                    }
                    Vector3 b = u > v ? Vertex(i + 1, j) : Vertex(i, j + 1);
                    return a * (1 - Mathf.Max(u,v)) + b * Mathf.Abs(u - v) + c * Mathf.Min(u,v);
                }

                if (column == 0)
                {
                    // Join the exposed cut to the waterline. Stop at the old
                    // upper seam unless the quay overhangs it, so the original
                    // vertical backing never competes for the same pixels.
                    Vector3 Foot(Vector3 lip,out Vector3 rim)
                    {
                        rim=new Vector3(RiverToe(side,lip.z,mouth,free,shelfMap),
                            RiverBanks.ForkFloor(shelfMap,side,lip.z),lip.z);
                        return new Vector3(lip.x,Mathf.Abs(lip.x-rim.x)>.001f ? -6 : 0,lip.z);
                    }
                    for (int j = 0; j < Depth; j++)
                    {
                        Vector3 a = Vertex(inset,j), b = Vertex(inset,j+1);
                        if (b.z>mouth || watershed && a.z>=RiverBanks.SurveyJoin) break;
                        if (b.z<=RiverBanks.Outlet) continue;
                        bool apron=Mathf.Max(a.y,b.y)>0;
                        if (!apron && Mathf.Min(a.y,b.y)>=0) continue;
                        if (side < 0) (a,b) = (b,a);
                        float gap = LipGap((a.z+b.z)*.5f);
                        uint paint = gap < Pitch ? 0x01847c74u : 0x847c74u;
                        Vector3 footA=Foot(a,out var toeA), footB=Foot(b,out var toeB);
                        if(apron)
                        {
                            if (a.y <= 0) Rock.Triangle(a, footB, b, paint);
                            else if (b.y <= 0) Rock.Triangle(a, footA, b, paint);
                            else Rock.Quad(a, footA, footB, b, paint);
                        }
                        if (shelfMap.FreePlacement)
                        {
                            // On an inside bend, close the shelf back to
                            // the wet rock below the deck girders. Clip the
                            // join where the two surveyed edges intersect.
                            float da=side*(a.x-toeA.x), db=side*(b.x-toeB.x);
                            // Dip the rock from under the straight bridge shoe
                            // into the irregular bench. Leave the rated edge
                            // and the vertical bearing above PermitBed intact.
                            Vector3 Heel(Vector3 p,float d) => p.y<0 ? p : new Vector3(p.x,
                                Mathf.Min(p.y*.61f,d*(.63f+.15f*Mathf.Sin(.34f*p.z+side))),p.z);
                            if (da>0 && db>0)
                                Rock.Quad(Heel(a,da),toeA,toeB,Heel(b,db),0x847c74);
                            else if (da>0 || db>0)
                            {
                                var meeting=Vector3.Lerp(toeA,toeB,da/(da-db));
                                if (da>0) Rock.Triangle(Heel(a,da),toeA,meeting,0x847c74);
                                else Rock.Triangle(meeting,toeB,Heel(b,db),0x847c74);
                            }
                        }

                        // CU-W01 trailing plants take root in damp cracks in
                        // the lip. Leave the full public landing, its blend
                        // and a clear strip inland of every root untouched.
                        if (gap < 3 || a.y <= 0 || b.y <= 0 ||
                            Mathf.Min(a.z,b.z) < crest || Mathf.Max(a.z,b.z) > end-stationMetres ||
                            Mathf.Max(side*a.x,side*b.x) > near-2) continue;
                        int district = shelfMap.Dress(side < 0 ? 0 : 1);
                        float damp = Hollow(district,(a.x+b.x)*.5f,(a.z+b.z)*.5f);
                        if (damp < .42f) continue;
                        var seam = new Random(unchecked(district*173 + row*7537 + j*739));
                        int clumps = damp > .62f ? 2 : 1;
                        for (int k = 0; k < clumps; k++)
                        {
                            // This segment belongs to the rendered surface.
                            // Interpolate in 3D so a bend cannot detach a root.
                            var root = Vector3.Lerp(a,b,(k + seam.Next(16,85)*.01f)/clumps);
                            float size = seam.Next(63,113)*.01f;
                            var lean = Quaternion.AngleAxis(side*seam.Next(20,49),Vector3.forward);
                            var turn = Quaternion.Euler(0,seam.Next(360),0);
                            var stretch = new Vector3(1.18f,.39f+.53f*damp,1.03f)*size;
                            leaves.AddStand(k == 1 && seam.Next(4) == 0 ? "NurseryBloom" : "NurseryGreen",
                                Matrix4x4.TRS(root-Up(.065f),lean*turn,stretch));
                        }
                    }
                }

                // Out beyond the working ground the hillside shelter belts
                // follow moisture and the lee of each cut. Never put a tall
                // crown inside the surveyed margin, even on a narrowed turn.
                {
                    var seed = new Random(2731 + side * 59 + row * 73 + column * 569 +
                        shelfMap.Dress(side < 0 ? 0 : 1));
                    float Draw(float a, float b) => Mathf.Lerp(a,b,(float)seed.NextDouble());
                    for (int i = 1; i < width; i++)
                    for (int j = 1; j < Depth; j++)
                    {
                        var p = Plant(i,j,new Vector3(Draw(-.96f,.96f),0,Draw(-.96f,.96f)));
                        if (p.z>=mouth-12 || i<=inset && p.z<RiverBanks.SurveyJoin) continue;
                        float gap = PlantClearance(side * p.x, p.z);
                        if (gap >= 4.5f && gap < 16 &&
                            p.z > gateToe+5 && p.z < end-stationMetres+9 && p.y > -.1f)
                        {
                            // Paired canopy/wood on the unwalkable shoulder,
                            // rooted by actual mesh barycentrics. Near the
                            // water, the lee of a bend favours broad crowns.
                            float hollow = Hollow(shelfMap.Dress(side<0 ? 0 : 1),p.x,p.z);
                            float edge = Smooth(.31f,.67f,hollow);
                            bool shore = side*p.x < near && p.z > crest;
                            bool shoulder = p.z < crest || gap < 9;
                            if ((shore || shoulder) && Draw(0,1) < edge*.76f)
                            {
                                float spread = Draw(.73f,1.42f);
                                leaves.AddStand(seed.Next(7)==0 ? "NurseryBloom" : "NurseryGreen",
                                    Matrix4x4.TRS(p-Up(.08f),Quaternion.Euler(0,Draw(0,360),0),
                                        new Vector3(1.45f,Draw(.76f,1.2f),1.29f)*spread));
                                if (Draw(0,1) < (shore ? .36f : .19f))
                                {
                                    float ht = Draw(3.5f,7.4f);
                                    Crown(Rock,leaves,p-Up(.12f),shore ? 1 : 0,ht,Draw(0,360),.89f);
                                }
                                continue;
                            }
                        }
                        if (gap < 6 || gap > 42 || p.y < .4f || p.y > 53 || FieldEdge(p.x,p.z) < 6) continue;
                        float fold = Mathf.PerlinNoise(53 + p.x*.044f, 23 + p.z*.038f);
                        float density = Smooth(.36f,.69f,fold) * (1 - Smooth(24,42,gap));
                        if (Draw(0,1) > .29f * density) continue;
                        float h = Draw(3.1f,7.6f) * (.68f + density * .58f);
                        leaves.AddStand(seed.Next(7) == 0 ? "LarchWide" : "Fir",
                            Matrix4x4.TRS(p - Up(.19f),Quaternion.Euler(0,Draw(0,360),0),Vector3.one*h));
                    }
                }

                // Append new geometry only after the shared lattice closes.
                // Seed the near verge before distant scatter.
                if (column == 0 && (row == 0 || row == -1)) Roadside(side,row,shelfMap);
                for (int i = 1; i <= width; i++)
                for (int j = 1; j <= Depth; j++)
                {
                    float x = X(i), z = Z(j,i);
                    float distance = Mathf.Max(Mathf.Abs(x), Mathf.Abs(z - 13));
                    if (FieldEdge(x,z) < 7 || occupied[i + 1,j + 1] || distance > 267 || Mathf.Abs(x) < 20 ||
                        (Mathf.Abs(x) < 71 && Mathf.Abs(z - 13) < 47)) continue;
                    float h = heights[i + 1,j + 1];
                    if(z<0 && h<=ValleyFall.Water+.5f)continue;
                    float dx = heights[i + 2,j + 1] - heights[i,j + 1];
                    float dz = heights[i + 1,j + 2] - heights[i + 1,j];
                    float slope = Mathf.Sqrt(dx * dx + dz * dz) / (2 * Pitch);
                    Vector3 root = new Vector3(BankX(x,z), h, z);
                    float gap = Mathf.Abs(Road(root.x, z));
                    if (gap < 9.4f || Mathf.Abs(root.x) < 12) continue;
                    float farm = farms[i + 1,j + 1];
                    float drain = drains[i + 1,j + 1];
                    if (FieldTrack(x,z) > .25f) continue;
                    if (farm > .68f && distance < 128 && gap > 12 && h < 13)
                    {
                        Vector3 a = Vertex(i - 1,j - 1), c = root;
                        TerraceWall(a, Vertex(i - 1,j), c);
                        TerraceWall(a, c, Vertex(i,j - 1));
                    }

                    // A common strike and dip link the exposed lips, matching
                    // the stone grain on the hillside material. Leave intact
                    // runs of bare earth between successive layers.
                    if (slope > .72f && distance < 169 && gap > 13 && farm < .46f)
                    {
                        float bed = Mathf.Repeat((h + z * .073f - x * .112f) * .161f, 1);
                        if (bed < .21f && Unit() < .78f)
                        {
                            float yaw = Mathf.Atan2(side * dx, -dz);
                            float span = Range(1.81f, 4.37f);
                            float size = Range(.71f, 1.54f);
                            Slab(root - Up(.86f * size), span, 1.41f * size, size * .68f,
                                 yaw, Granite(Mathf.FloorToInt(h / 6)), 7);
                            Slab(root + Radial(yaw) * (.37f * span) - Up(.07f * size),
                                 span * .71f, size * .68f, size * .56f, yaw + .09f, 0x938f81, 6);
                        }
                        continue;
                    }
                    if (slope > .82f || h > 49) continue;
                    float shelter = Mathf.PerlinNoise(18 + x*.026f, 79 + z*.021f);
                    if (farm > .58f)
                    {
                        // Plant a pair of orchard rows on alternate levels.
                        // Other parcels retain their long open furrows.
                        int level = Mathf.RoundToInt(h / Tier);
                        if (slope < .15f && (level + (side > 0 ? 1 : 0)) % 2 == 0 &&
                            (i + level) % 2 == 0 && j % 2 == 1 && Unit() < .92f)
                        {
                            Vector3 drift = Radial(x * .73f + z * .51f) * .68f;
                            Orchard(Plant(i,j,drift) - Up(.11f), Range(2.42f, 3.47f));
                        }
                        continue;
                    }

                    // Denser mixed groves at the edge of a wash give way to
                    // occasional scrub at its rocky centre. Preserve open
                    // meadow in sunlit breaks and along both road shoulders.
                    float fringe = Smooth(.11f,.44f,drain) * (1 - Smooth(.59f,.9f,drain));
                    float density = Smooth(.414f,.687f,shelter + .24f * fringe);
                    density *= (1 - Smooth(128,260,distance)) * (1 - .84f * drain * drain);
                    // Retain gaps between upland copses as the lowered outer
                    // slopes enter the planting range. Expose the ridgeline.
                    density *= 1 - .78f * Smooth(82, 145, distance) * Smooth(10, 23, h);
                    float chances = distance < 111 ? .39f : .25f;
                    // Narrow conifers on the opposite back slopes obscure
                    // the shallows in an unbroken stand. Spend fewer roots
                    // there and group spreading trees on the damper folds.
                    bool bottom = distance > 102 && distance < 216 && Mathf.Abs(x) < 84 &&
                                  z * side > 0 && h < 15;
                    if (bottom) chances *= .52f + .19f * density;
                    if (Unit() < density * chances + .004f)
                    {
                        float height = Range(3.63f, 8.84f) * (.64f + density * .53f);
                        Vector3 foot = Plant(i,j,Radial(Unit() * 6.28f) * Range(.19f,.93f)) - Up(.18f);
                        if (bottom && Unit() < .17f + .36f * fringe)
                            Broadleaf(foot,height * .87f,Unit() < .13f);
                        else if (distance < 129 && Unit() < .19f + .41f * fringe)
                            Broadleaf(foot, height * .79f, Unit() < .18f);
                        else Fir(foot, height, shelter < .51f && drain < .32f);
                    }
                    else if (distance < 124 && Unit() < .23f * fringe + .054f * density)
                        Bush(root - Up(.06f), Range(.62f, 1.56f), Unit() < .08f);
                }
                if (row == 0 || row == -1)
                {
                    if (column < 2) PassWalls(side, column, row == -1 ? -1 : 1);
                }
                // Use the existing rooted nursery meshes without their pots.
                // A private stream leaves the original woodland layout intact.
                if (column < 2 && (row == -1 || row == 0))
                {
                    var seed = new Random(8261 + 103 * side + 347 * column + 57 * row);
                    float Draw(float lo, float hi) => Mathf.Lerp(lo,hi,(float)seed.NextDouble());
                    Vector3 Ground(float d, float z)
                    {
                        int i = Mathf.FloorToInt((d - Bank - 80 * column) / Pitch);
                        int j = Mathf.FloorToInt(z / Pitch) - row * Depth;
                        return Plant(i,j,new Vector3(side * d - X(i),0,z - Z(j)));
                    }
                    void Sprig(Vector3 p, float h, bool flower)
                    {
                        if(p.y<=ValleyFall.Water+.24f)return;
                        var scale = new Vector3(Draw(.91f,1.32f),1,Draw(.83f,1.14f)) * h;
                        leaves.AddStand(flower ? "NurseryBloom" : "NurseryGreen",Matrix4x4.TRS(
                            p - Up(.044f*h),Quaternion.Euler(0,Draw(0,360),0),scale));
                    }

                    // Low breaks in the grass soften the two road shoulders.
                    if (column == 0)
                    for (float d = 21.4f; d < 64; d += Draw(.33f,.77f))
                    {
                        if (Mathf.Abs(d - 43) < 3.4f) continue;
                        float bend = Mathf.Sin(.44f*d + row - side);
                        if (bend + Draw(-.57f,.38f) < -.42f) continue;
                        float z = (row < 0 ? -9 : 9) + .26f*bend + Draw(-.15f,.15f);
                        Sprig(Ground(d,z),Draw(.28f,.49f),side > 0 && seed.Next(5)==0);
                    }

                    // Follow the road beyond the yard. Leave gaps by the
                    // markers and let the verge run around the wall ends.
                    for (float d = column == 0 ? 57 : 90; d < (column == 0 ? 90 : 118); d += Draw(.73f,1.66f))
                    {
                        float centre = -Road(side*d,0);
                        float shoulder = 5.66f - 1.78f * Smooth(56,126,d);
                        for (int strip = 0; strip < 2; strip++)
                        {
                            float dir = strip==0 ? -1 : 1;
                            float band = Mathf.Sin(d*.37f + side + strip*2.8f);
                            if (band + Draw(-.43f,.4f) < -.38f) continue;
                            float gap = shoulder + Draw(-.23f,1.67f);
                            float z = centre + dir * gap;
                            if (FieldEdge(d,z) < 1 || Mathf.FloorToInt(z/100) != row || Mathf.Abs(Road(side*d,z)) < 4) continue;
                            Sprig(Ground(d,z),Draw(.37f,.78f) + .37f*Mathf.Max(0,band),seed.Next(11)==0);
                        }
                    }
                }
                {
                    // Escarpment seeds the original slopes before the side
                    // returns are cut. Clip the actual jittered roots at the
                    // same boundary as their supporting faces. Finish both
                    // batches here so dry neighbours keep every seeded draw
                    // and split wood/leaf stands disappear together.
                    bool Clipped((string key, Matrix4x4 pose) plant) =>
                        !Hillside(plant.pose.m03,plant.pose.m23);
                    leaves.Plants?.RemoveAll(Clipped);
                    Rock.Plants?.RemoveAll(Clipped);
                }
                return new Outcrop($"Watershed {side} {column} {row}", Rock, leaves);
            }

            // CW-W01: short lengths of stone revetment follow the exposed
            // terrace fronts. Trace the contour through each actual triangle,
            // so the cap meets its neighbour even across a terrain tile seam.
            private void TerraceWall(Vector3 a, Vector3 b, Vector3 c)
            {
                float low = Mathf.Min(a.y, Mathf.Min(b.y, c.y));
                float high = Mathf.Max(a.y, Mathf.Max(b.y, c.y));
                int tier = Mathf.FloorToInt((high + .95f) / Tier);
                float datum = tier * Tier - .95f;
                if (tier < 1 || datum <= low || datum >= high || high - low < .12f) return;
                if ((a.y < datum) == (b.y < datum)) (a,c) = (c,a);
                else if ((a.y < datum) == (c.y < datum)) (a,b) = (b,a);
                Vector3 start = Vector3.Lerp(a,b,(datum - a.y) / (b.y - a.y));
                Vector3 end = Vector3.Lerp(a,c,(datum - a.y) / (c.y - a.y));
                if ((end - start).sqrMagnitude < .0004f) return;
                Rock.Beam(start + Up(.33f), end + Up(.33f), .67f, 1.46f, 0x79796d);
                Rock.Beam(start + Up(1.09f), end + Up(1.09f), .75f, .16f, 0xb7b097);
            }

            // CW-W01 stone retaining courses and occasional way markers.
            // The raised outside edge follows the actual grid's road grade.
            // Stop each run at the tile boundary to retain tight draw bounds.
            private void PassWalls(int side, int column, int route)
            {
                int first = column == 0 ? 70 : 90;
                int end = column == 0 ? 90 : 166;
                Vector3 Edge(int d)
                {
                    float x = side * d;
                    float z = -Road(x,0);
                    float halfWidth = 4.85f - 1.78f * Smooth(56, 126, d);
                    return new Vector3(x, Relief(x, z, out _, out _,EstuaryFlank/1000f), z + route * (halfWidth + .81f));
                }
                for (int d = first; d < end; d += 2)
                {
                    Vector3 a = Edge(d), b = Edge(d + 2);
                    if (FieldEdge(a.x,a.z) < 2 || FieldEdge(b.x,b.z) < 2) continue;
                    Vector3 middle = (a + b) * .5f;
                    Vector3 normal = Vector3.forward * route;
                    float behind = Relief(middle.x, middle.z + route * 6, out _, out _,EstuaryFlank/1000f);
                    if (behind > middle.y + .95f)
                    {
                        int courses = Mathf.Clamp(Mathf.CeilToInt((behind - middle.y) * .49f),2,6);
                        for (int layer = 0; layer < courses; layer++)
                        {
                            Vector3 offset = Up(.34f * layer) + normal * (.101f * layer + .15f);
                            Rock.Beam(a + offset, b + offset, .87f, .38f, Granite(d + layer));
                        }
                        Vector3 cap = Up(.34f * courses - .1f) + normal * (.101f * courses + .07f);
                        Rock.Beam(a + cap, b + cap, 1.06f, .16f, 0xbab39a);
                    }
                    else
                    {
                        Rock.Beam(a,b,.53f,.44f,0x807f73);
                        Rock.Beam(a + Up(.26f),b + Up(.26f),.57f,.091f,0xbab39a);
                    }
                    if (d % 8 != 0) continue;
                    Vector3 marker = a - normal * .54f;
                    Rock.Pipe(marker - Up(.24f), marker + Up(1.19f), .086f, 0x564e41, 6);
                    Rock.Pipe(marker + Up(.91f), marker + Up(1.08f), .092f, 0x99ffbf52, 6);
                }
            }

            // Ridge-only hillside trees. Keep the old 3 + 21 * 3 random
            // draws even though the branch shapes now live in the assets.
            // Earlier or later draws would move every following root.
            private void Fir(Vector3 root, float height, bool larch)
            {
                float heading = Range(0, 6.28f);
                float phase = Range(0, 6.28f);
                float spread = Range(.14f, .255f);
                for (int k = 0; k < 21; k++)
                {
                    Unit(); // turn
                    Unit(); // size
                    Unit(); // droop
                }

                // Select the nearest crown width with a little variation at
                // the boundaries. Uniform scale preserves trunk proportions.
                float width = spread + .005f * Mathf.Sin(phase + root.z);
                string key = width < .178f ? (larch ? "LarchSlim" : "FirSlim") :
                             width < .217f ? (larch ? "Larch" : "Fir") :
                                             (larch ? "LarchWide" : "FirWide");
                // Radial(heading) turns +X toward +Z, negative yaw in Unity.
                Quaternion yaw = Quaternion.AngleAxis(-heading * Mathf.Rad2Deg, Vector3.up);
                leaves.AddStand(key, Matrix4x4.TRS(root, yaw, Vector3.one * height));
            }

            private void Orchard(Vector3 root, float height)
            {
                // A low pruned fork gives the production trees a distinct
                // silhouette against the wild broadleaf canopy in the gullies.
                Vector3 fork = root + Up(.42f * height);
                Rock.Pipe(root - Up(.23f), fork, .092f, 0x553d2c, 5, .78f, false);
                Vector3 spread = Radial(Range(-.44f,.44f)) * (.21f * height);
                bool amber = Unit() < .13f;
                for (int side = -1; side <= 1; side += 2)
                {
                    Vector3 crown = fork + side * spread + Up(Range(.12f,.2f) * height);
                    Rock.Pipe(fork, crown, .059f, 0x624935, 5, .64f, false);
                    Bush(crown, height * Range(.33f,.42f), amber);
                }
            }

            private void Broadleaf(Vector3 root, float height, bool amber)
            {
                float angle = Unit() * 6.28f;
                Vector3 fork = root + Up(height * (.39f + .072f * Mathf.Cos(angle))) + Radial(angle) * (height * .075f);
                int seed = Mathf.RoundToInt(113 * root.x + 283 * root.z);
                bool near = Mathf.Abs(root.z - 13) < 78 && Mathf.Abs(root.x) < 81;
                if (near) RidgeGrove.Limb(Rock,root - Up(.53f),fork,height * .027f,.69f,seed);
                else Rock.Pipe(root - Up(.53f), fork, height * .029f, 0x534836, 7, .69f, false);
                float phase = Range(0, 6.28f);
                for (int i = 0; i < 6; i++)
                {
                    Vector3 d = Radial(phase + 2.4f * i);
                    Vector3 end = fork + (d * Range(.14f,.31f) + Up(Range(.14f,.41f))) * height;
                    if (near) RidgeGrove.Limb(Rock,fork,end,height * .014f,.33f,seed * 31 + i);
                    else Rock.Pipe(fork, end, height * .017f, 0x635542, 5, .26f, false);
                    uint heart = amber ? 0x594228u : 0x293721u;
                    for (int j = 0; j < 6; j++)
                    {
                        Vector3 limb = Radial(phase + 2.4f * j + i) * Range(.14f,.27f) + Up(Range(.02f,.19f));
                        Vector3 wing = Vector3.Cross(limb, Vector3.up) * .65f + Up(Range(-.11f,.11f));
                        uint tip = amber ? (j % 2 == 0 ? 0xc79b43u : 0x938231u) :
                            (j % 2 == 0 ? 0x99a343u : 0x6b8640u);
                        RidgeGrove.Spray(leaves,end,limb * height,wing * height,.058f * height,
                            heart,tip,.29f,1);
                        if (near && j % 2 == 0)
                            RidgeGrove.Spray(leaves,end,(limb * .72f + Up(.13f)) * height,
                                wing * (.68f * height),.031f * height,heart,tip,.24f,1);
                    }
                }
            }

            private void Roadside(int side, int row, RidgeMap? survey)
            {
                // Keep the inhabited pads and the navigable shelf empty.
                // Only low broken verge growth fits next to the traffic lanes.
                for (int i = 0; i < 360; i++)
                {
                    float x = Range(10.87f,66);
                    float z = row < 0 ? Range(-9,-5.3f) : Range(5.36f,34.5f);
                    if (x < 46 && z > 4 && z < 22) continue;
                    float gap = Mathf.Abs(z);
                    if (gap < 5.45f || Mathf.Abs(x - 18.5f) < 4.4f ||
                        (Mathf.Abs(x - 43) < 4 && z < 0)) continue;
                    if ((side < 0 && x < 34 && x > 16 && z < 4) ||
                        (side > 0 && x > 24 && x < 40 && z < 1)) continue;
                    var p = new Vector3(side*x,-.024f,z);
                    if (survey!=null) p.y+=survey.Terrace(p.x,z);
                    float damp = Meadow(p.x,z);
                    if (damp > .29f)
                        GrassBed(p, 1.26f, .54f, Range(.21f,.42f), Range(-.28f,.28f), damp < .51f, 9);
                    if (gap > 6 && i % 4 == 1)
                        Chip(p, Range(.059f,.19f));
                }
                if (row != 0 || survey!=null) return;
                // High, spreading shade trees bracket the town entrances.
                // Leave the playable road deck and both settlements clear.
                for (int k = 0; k < 6; k++)
                {
                    float x = 62 + k * 1.33f;
                    float z = 13 + Mathf.Sin(k * 2.41f + side) * 3.45f;
                    var root = new Vector3(side * x,-.17f,z);
                    if (k % 2 == 0) Broadleaf(root, Range(5.2f,8.6f), k == 0);
                    else Pine(root, Range(4.8f,8.4f), 18, false, true);
                    Bush(root, 1.17f, false);
                }
            }

            public Outcrop Ridge(Site site, bool linkedTrees = false)
            {
                if (site.Height > 9) return Moraine(site);
                float yaw = Range(-.25f, .21f);
                Vector3 center = new Vector3(site.X, 0, site.Z);
                float width = site.Width, depth = site.Depth;
                Slab(center, width * .51f, site.Height * .58f, depth * .53f, yaw, 0x979990, 9);
                for (int i = 0; i < 8; i++)
                {
                    float offset = (i - 3.5f) * .193f;
                    float ridge = 1 - Mathf.Abs(offset);
                    float height = site.Height * Range(.48f, 1.11f) * ridge;
                    float radius = Range(.17f, .32f) * width;
                    Vector3 foot = center + new Vector3(width * offset, -.073f, depth * Range(-.3f, .28f));
                    Slab(foot, radius, height, depth * Range(.24f, .51f), yaw + Range(-.19f, .21f), Granite(i));
                    float rim = site.Z > 0 ? -1 : 1;
                    Slab(foot + Vector3.forward * (rim * depth * .35f), radius * .76f, height * .49f,
                         depth * .25f, yaw + .29f, Granite(i + 3), 6);
                }
                float angle = Range(0, 6);
                for (int i = 0; i < 38; i++)
                {
                    angle += 2.4f;
                    Vector3 arm = Radial(angle);
                    float distance = Range(.6f, .96f);
                    Vector3 p = center + new Vector3(arm.x * width, 0, arm.z * depth) * distance;
                    float size = site.Height * Range(.074f, .22f);
                    Slab(p, size * 1.41f, size, size * .77f, yaw + Range(-.34f, .5f), Granite(i), 6);
                    if (i % 2 == 0) Bush(p + arm * size, Range(.38f, 1.14f), Unit() < .18f);
                }
                // Allow saplings to press up against a rock wall. Offset the
                // crowns instead of lining evenly spaced trees along a crest.
                for (int i = 0; i < site.Trees; i++)
                {
                    angle += Range(1.1f, 2.94f);
                    Vector3 arm = Radial(angle);
                    float radius = Range(.59f, .99f);
                    Vector3 foot = center + new Vector3(arm.x * width, -.043f, arm.z * depth) * radius;
                    float h = Range(.9f, 1.9f) * Mathf.Min(site.Height, 6.2f);
                    if (linkedTrees)
                    {
                        // The M12 foliage group owns the full tree. Build
                        // its permanent root here, before both batches are
                        // conformed to the shelf. Consume no placement draws.
                        leaves.AddStand(Unit()<.15f ? "LarchSlim" : "Fir",
                            Matrix4x4.TRS(foot,Quaternion.Euler(0,Range(0,360),0),Vector3.one*h));
                        var crown = foot + Up(StumpHeight(h));
                        float bark = Mathf.Clamp(h * .024f, .082f, .14f);
                        RidgeGrove.Limb(Rock, foot - Up(.095f), crown, bark, .68f, i + 37);
                        for (int j = 0; j < 3; j++)
                        {
                            var run = Radial(angle + j * 2.23f);
                            var heel = foot + run * (bark * (2.86f + j * .44f));
                            Rock.Pipe(Vector3.Lerp(foot, crown, .61f - j * .081f), heel,
                                bark * .64f, j == 1 ? 0x5b4130u : 0x71543du, 6, .23f);
                        }
                        // A pale torn heart between two unequal bark teeth.
                        // Both sit inside the live stem before it is felled.
                        Rock.Pipe(crown - Up(.018f), crown + Up(.011f), bark * .59f, 0xca9659, 7, .92f);
                        for (int j = 0; j < 2; j++)
                        {
                            var tooth = arm * (j == 0 ? .49f : -.43f) * bark;
                            Rock.Pipe(crown + tooth - Up(.064f),
                                crown + tooth * 1.22f + Up(bark * (j == 0 ? .88f : .45f)),
                                bark * .26f, j == 0 ? 0x99704au : 0xecba78u, 5, .13f);
                        }
                        continue;
                    }
                    Pine(foot, h, h > 5 ? 36 : 22, Unit() < .15f);
                    if (i % 3 == 1)
                        Pine(foot + Vector3.right * .86f, h * .59f, 15, false);
                }
                return new Outcrop(site.Name, Rock, leaves);
            }

            public Outcrop Moraine(Site site, float floor = 0)
            {
                // The low camera sees through two stands to a continuous,
                // broken ridge. Broad folds define its skyline. Shorter
                // erosion channels cut across the faces toward the lowlands.
                float elevation = site.Height;
                float fold = Range(3.2f, 34.2f);
                float Surface(float x, float z)
                {
                    float warp = .31f * (Mathf.PerlinNoise(z * 3 + fold, 25 + x) - .51f);
                    float crest = x + warp + z * .24f;
                    float r = crest * crest + z * z * .78f;
                    float ridge = 1 - Smooth(.012f, 1.04f, r);
                    float high = Mathf.PerlinNoise(25 + crest * 2.78f, 84 + z * 3.21f);
                    float cut = Mathf.Abs(.49f - Mathf.PerlinNoise(fold + 6.1f * crest, 24 + z * 3.7f));
                    return elevation * ridge * (.39f + high * .99f + cut * .48f);
                }
                Vector3 Point(float x, float z) =>
                    new Vector3(site.X + x * site.Width, Surface(x, z) - .29f + floor, site.Z + z * site.Depth);
                Rock.SmoothSharedVertices = true;
                const int Cells = 24;
                const float Step = 2.74f / Cells;
                for (int j = 0; j <= Cells; j++)
                {
                    for (int k = 0; k <= Cells; k++)
                    {
                        float x = (j - Cells * .5f + Range(-.23f, .23f)) * Step;
                        float z = (k - Cells * .5f + Range(-.23f, .23f)) * Step;
                        Vector3 location = Point(x, z);
                        float sky = Mathf.Clamp01(location.y / elevation);
                        Color tint = Color.Lerp(new Color(.139f, .187f, .132f, 0),
                                                new Color(.50f, .463f, .422f, 0), sky);
                        int p = Rock.Add(location, Vector3.up, tint, new Vector4(0,0,0,-1));
                        if (j == 0 || k == 0) continue;
                        int prior = p - Cells - 2;
                        Rock.Face(prior, prior + 1, p, p - 1);
                    }
                }
                // Clumps share a hillside position. A few irregular outliers
                // break the skyline without the repeated spacing of a row.
                for (int i = 0; i < site.Trees; i++)
                {
                    float a = Range(0, 6.28f);
                    float r = Range(.38f, .99f);
                    float x = Mathf.Cos(a) * r, z = Mathf.Sin(a) * r;
                    float tall = Range(.33f, .71f) * Mathf.Min(18, elevation);
                    for (int j = 0; j < 2; j++)
                    {
                        Vector3 basePoint = Point(x + j * .081f, z + j * .056f);
                        basePoint.y = Mathf.Max(-.21f, basePoint.y - .59f);
                        Pine(basePoint, j == 0 ? tall : tall * .63f, j == 0 ? 14 : 10, Unit() < .106f);
                    }
                }
                return new Outcrop(site.Name, Rock, leaves);
            }

            // Pin each fern to a stone edge. The longer outside fronds
            // hang below the upright new growth at the centre of the fan.
            private void Fern(Vector3 root, float height, int seed)
            {
                float twist = seed * 1.31f + root.x * .36f + root.z * .81f;
                for (int k = 0; k < 6; k++)
                {
                    float angle = twist + 2.4f * k;
                    Vector3 dir = Radial(angle);
                    float spread = k < 4 ? .87f : .47f;
                    float pitch = .84f + .19f * Mathf.Cos(angle * 3);
                    Vector3 stem = (dir * spread + Up(pitch)) * height;
                    Vector3 side = (Vector3.Cross(dir,Vector3.up) + Up(.46f * Mathf.Sin(angle)))
                                 * (.21f * height);
                    float sag = height * (k < 4 ? .63f : .13f);
                    uint tip = k < 4 ? 0x687b39u : 0x9eaa45u;
                    RidgeGrove.Spray(leaves,root,stem,side,sag,0x25301c,tip,.17f,1);
                    leaves.Blade(root,root + stem * .5f - Up(sag * .25f),side * .083f,
                        root + stem - Up(sag),0x37411e,tip,.17f);
                }
            }

            private void Sedge(Vector3 p, float height, bool dry, int blades)
            {
                float phase = Unit() * 6.28f;
                bool steps = grove && p.x > 7 && p.x < 15 && p.z > -25 && p.z < -10;
                bool bank = grove && ((p.x < 0 && p.z < -48) || (p.x > 0 && p.z > 60));
                if (steps && phase < 2.8f) Fern(p,height * .76f,blades);
                uint rootColor = dry ? 0x392f21U : 0x1b291cU;
                uint tipColor = dry ? (phase < 3 ? 0xa68b54U : 0x998450U) :
                                      (phase < 3 ? 0x657d49U : 0x89925bU);
                Vector3 lean = Radial(.42f + .33f * Mathf.Sin(.68f * p.z + .53f * p.x));
                for (int i = 0; i < blades; i++)
                {
                    Vector3 dir = Radial(phase + i * 2.39996f);
                    float high = height * Range(.65f, 1.06f);
                    Vector3 root = p + dir * (.16f * height);
                    Vector3 curl = (dir * .63f + lean * .41f) * high;
                    Vector3 tip = root + Up(high * Range(.73f, .99f)) + curl;
                    Vector3 middle = root + Up(high * .46f) + curl * .19f;
                    Vector3 wing = new Vector3(-dir.z, .08f, dir.x) * (height * Range(.063f, .13f));
                    if (steps || bank)
                    {
                        wing *= steps ? .21f : .42f;
                        middle += Up(.19f * high);
                        Vector3 bend = curl + Up(high * .79f);
                        leaves.Blade(root, middle - dir * (.18f * high), wing * .81f,
                            root + bend - dir * (.45f * high), rootColor, tipColor, .36f);
                    }
                    leaves.Blade(root, middle, wing, tip, rootColor, tipColor, .57f);
                }
            }

            private void Bush(Vector3 root, float h, bool amber)
            {
                bool bank = grove && ((root.x < 0 && root.z < -48) || (root.x > 0 && root.z > 60));
                uint shade = amber && !bank ? 0x543021U : 0x263022U;
                float twist = Range(0, 5.6f);
                // Low willow heads are broad at ground level. The center
                // fills in with newer growth and a few wind-bent outer stems.
                for (int branch = 0; branch < 7; branch++)
                {
                    Vector3 arm = Radial(twist + branch * 2.4f);
                    float length = h * (branch < 5 ? Range(.68f, 1.07f) : .51f);
                    Vector3 side = new Vector3(-arm.z, 0, arm.x) * (length * .52f);
                    float high = branch < 5 ? Range(.47f, .76f) : Range(.78f, .98f);
                    Vector3 growth = arm * length + Up(h * high);
                    uint fresh = amber ? (branch % 2 == 0 ? 0xad5f37U : 0xd78943U) :
                                         (branch % 2 == 0 ? 0x728450U : 0x546543U);
                    float roll = Range(-.16f, .16f);
                    if (bank)
                    {
                        if (amber) fresh = branch % 2 == 0 ? 0x8e893eu : 0xb7a048u;
                        Vector3 wing = side * .72f + Up(roll * h);
                        RidgeGrove.Spray(leaves,root,growth,wing,.24f*h,shade,fresh,.25f,1);
                        Vector3 fork = root + growth*.5f - Up(.06f*h);
                        Vector3 shoot = growth*.45f + side*(branch % 2 == 0 ? -.83f : .87f);
                        RidgeGrove.Spray(leaves,fork,shoot,Vector3.Cross(shoot,Vector3.up)*.46f,
                            .18f*h,shade,fresh,.21f,1);
                    }
                    else if (grove)
                        RidgeGrove.Spray(leaves,root,growth,side + Up(roll * h),.19f * h,shade,fresh,.31f,1);
                    else leaves.Bough(root, growth, side, .14f * h, shade, fresh, .31f, roll);
                }
            }

            // A spruce limb has a curved spine, two hanging skirts and an
            // upturned bud. Keep the needle clusters attached to the skirt
            // vertices so the material's wind never opens a gap at the base.
            private void SpruceLimb(Vector3 root, Vector3 reach, Vector3 lateral, float droop,
                                    float bias, Color core, Color shoot, bool fine)
            {
                Vector3 outward = new Vector3(reach.x, 0, reach.z).normalized;
                Vector3 across = lateral.normalized;
                float lift = reach.magnitude * .105f;
                int Point(float u, float v, float fall, float rise, float light)
                {
                    Vector3 p = root + reach * u + lateral * v + Up(lift * rise - droop * fall);
                    Vector3 n = (outward * (.17f + .51f * u) + across * v + Up(.38f + .53f * rise)).normalized;
                    float flex = .37f * (u + .32f * Mathf.Abs(v));
                    return leaves.Add(p, n, Color.Lerp(core, shoot, light), new Vector4(flex, 0, 0, 0));
                }

                int socket = Point(0, 0, 0, 0, 0);
                int neck = Point(.34f, 0, .09f, .83f, .38f);
                int elbow = Point(.71f, bias * .2f, .49f, .34f, .56f);
                int belly = Point(.34f, 0, .49f, -.73f, .08f);
                int low = Point(.71f, bias * .2f, .94f, -.4f, .19f);
                int bud = Point(1.03f, bias * .45f, .58f + bias, .27f, .98f);
                for (int side = -1; side <= 1; side += 2)
                {
                    float drift = bias * side;
                    int back = Point(.14f, side * (.38f + drift), .53f, 0, .28f);
                    int inner = Point(.42f + drift * .51f, side * (.94f + drift),
                                      1.23f + 1.56f * drift, -.24f, .65f);
                    int fork = Point(.48f, side * .37f, .56f + drift, .06f, .47f);
                    int outer = Point(.84f - drift * .66f, side * (.72f - drift),
                                      1.46f - drift * 1.71f, -.32f, .83f);
                    int tip = Point(.84f, side * .23f, .89f, 0, .64f);
                    void Skin(int a, int b, int c, bool underside = false)
                    {
                        if ((side > 0) != underside) leaves.Face(a, b, c);
                        else leaves.Face(c, b, a);
                    }
                    void Fan(int first, int last, bool lower)
                    {
                        Skin(socket, back, first, lower);
                        Skin(back, inner, first, lower);
                        Skin(inner, fork, first, lower);
                        Skin(fork, last, first, lower);
                        Skin(fork, outer, last, lower);
                        Skin(outer, tip, last, lower);
                        Skin(tip, bud, last, lower);
                    }
                    Fan(neck, elbow, false);
                    Fan(belly, low, true);
                    if (!fine) continue;
                    // Narrow, double-sided distal tufts. Root the first tuft a
                    // third of the way along the edge from inner to fork.
                    int split = Point(.44f + drift * .34f, side * (.75f + drift * (2f / 3)),
                                      (3.02f + 4.12f * drift) / 3, -.14f, .59f);
                    int bristle = Point(.69f + drift, side * (.98f - drift * .7f),
                                        1.71f + drift, -.34f, .72f);
                    int spur = Point(1.05f + drift * .36f, side * (.34f + drift),
                                     1.21f - drift, -.53f, .89f);
                    leaves.Face(inner, split, bristle);
                    leaves.Face(bristle, split, inner);
                    leaves.Face(tip, bud, spur);
                    leaves.Face(spur, bud, tip);
                }
            }

            private void Pine(Vector3 basePoint, float height, int branches, bool larch, bool ridge = false,
                              Outcrop? bankPines = null)
            {
                var trunk = bankPines?.Stone ?? Rock;
                var needles = bankPines?.Canopy ?? leaves;
                float twist = Range(0, 6.28f);
                Vector3 lean = Radial(twist) * (height * Range(.021f, .091f));
                Vector3 bend = basePoint + Up(height * .46f) + lean * Range(.14f, .55f);
                Vector3 peak = basePoint + Up(height) + lean;
                Vector3 Axis(float t) => t < .46f ? Vector3.Lerp(basePoint, bend, t / .46f) :
                                                    Vector3.Lerp(bend, peak, (t - .46f) / .54f);
                float bark = height * Range(.011f, .017f);
                trunk.Pipe(basePoint - Up(height * .11f), bend, bark, 0x645244, 6, .61f, false);
                trunk.Pipe(bend, peak, bark * .61f, 0x85715d, 5, .047f, false);

                float width = Range(.213f, .288f);
                float low = Range(.19f, .31f);
                uint heart = larch ? 0x4d3820U : 0x102522U;
                uint deep = larch ? 0x735229U : 0x1d3d31U;
                bool near = branches >= 17 && (ridge || (Mathf.Abs(basePoint.z) < 47 && Mathf.Abs(basePoint.x) < 65));
                bool bank = Mathf.Abs(basePoint.x) < Bank;
                Color shade = LinearTint(heart);
                Color dark = LinearTint(larch ? 0x976835U : 0x355c46U);
                Color light = LinearTint(larch ? 0xc89545U : 0x5a7958U);
                if (!ridge)
                {
                    // Only the older untextured ground needs a solid crown.
                    Vector3 shoulder = Axis(low + .14f);
                    float heartWidth = height * width;
                    needles.Pipe(Axis(low - .08f), shoulder, heartWidth * .135f, heart, 7, 3.2f, false);
                    needles.Pipe(shoulder, peak, heartWidth * .435f, deep, 7, .017f, false);
                }
                else
                {
                    // Keep the original peak above the three drooping tips.
                    Vector3 leader = Axis(.91f);
                    RidgeGrove.Spray(needles, leader, peak - leader,
                        Vector3.Cross(lean.normalized, Vector3.up) * (.022f * height),
                        0, deep, larch ? 0xc9984eU : 0x6f8963U, .41f, 2);
                }
                int count = branches >= 24 ? branches + 9 : branches + 2;
                for (int i = 0; i < count; i++)
                {
                    float level = (i + Range(.14f, .86f)) / count;
                    Vector3 start = Axis(Mathf.Lerp(low, .986f, level));
                    Vector3 arm = Radial(twist + i * 2.39996f + Range(-.33f, .34f));
                    Vector3 side = new Vector3(-arm.z, 0, arm.x);
                    bool detailed = near && level < (bank ? .92f : .72f);
                    float spread = (1 - .88f * level) * (detailed ?
                        .82f + .18f * Smooth(0, .23f, level) : .92f + .08f * Smooth(0, .2f, level));
                    // The upper bank has fewer branch stations. Carry the
                    // lower silhouette through the middle of the crown and
                    // keep the last whorl below the wind-bent leader. Vary
                    // adjacent forks without consuming any placement draws.
                    bool openBank = ridge && branches < 24;
                    if (openBank)
                    {
                        float belt = Smooth(.04f,.36f,level)*(1-Smooth(.64f,.96f,level));
                        float windward = Vector3.Dot(arm,lean.normalized);
                        spread *= 1 + belt*(.45f+.18f*windward);
                    }
                    float length = height * width * spread * Range(.72f, 1.18f);
                    float droop = length * Range(.26f, .51f) * (1 - level * (detailed ? .62f : .52f));
                    Vector3 reach = arm * length + lean * (.08f * spread) + Up(.019f * height * level);
                    float fan = Range(.41f, .6f) * length;
                    float bias = Range(-.154f, .155f);
                    if (ridge)
                    {
                        PineSpray(needles, start, reach, side * fan, droop, bias, heart,
                            larch ? 0xb68942u : (i % 3 == 0 ? 0x718455u : 0x486846u), detailed);

                        // Stagger short, descending fans around the same joint.
                        // Sparse trees need both flanks. Reuse the limb variation
                        // so a change of crown cannot reseed either bank.
                        float radius = height * width * spread * (.58f + bias);
                        float fall = height * (.126f - .071f * level);
                        if (openBank)
                        {
                            radius *= 1.23f;
                            fall *= .78f;
                        }
                        for (int s = 1; s >= (branches < 24 ? -1 : 1); s -= 2)
                        {
                            Vector3 inward = side * (.87f * s) - arm * .5f;
                            Vector3 edge = Vector3.Cross(inward, Vector3.up) * (radius * .81f);
                            Vector3 limb = inward * radius - Up(fall * (.62f + s * bias));
                            if (openBank)
                            {
                                // Break the open triangle between successive
                                // sprays. Keep both ends on a single bough.
                                Vector3 knot = start + reach*.38f - Up(droop*.23f);
                                Vector3 twig = .33f*reach + side*(s*.74f*radius);
                                RidgeGrove.Spray(needles,knot,twig,
                                    Vector3.Cross(twig,Vector3.up)*.46f,fall*.64f,
                                    deep,larch ? 0xb68942u : 0x587750u,.19f,2);
                            }
                            RidgeGrove.Spray(needles, start, limb, edge + Up(radius * bias),
                                fall * .38f, heart, deep, .27f, 2);
                        }
                        continue;
                    }
                    if (detailed)
                    {
                        // A shortened secondary limb leaves a
                        // pocket of sky instead of a solid conical outline.
                        float trim = 1 - .43f * Smooth(.09f, .155f, bias);
                        droop = Mathf.Min(droop, .46f * (start.y - basePoint.y));
                        Color freshGrowth = Color.Lerp(dark, light, .22f + level * .52f + 1.62f * bias);
                        SpruceLimb(start, reach * trim, side * (fan * trim), droop * trim, bias,
                                   shade, freshGrowth, bank && bias < .079f);
                        continue;
                    }
                    uint fresh = larch ? (i % 3 == 0 ? 0x956530U : 0xc89545U) :
                                        (i % 3 == 0 ? 0x58775bU : 0x41654dU);
                    leaves.Bough(start, reach, side * fan, droop, heart, fresh, .38f, bias);
                }
                for (int i = 0; i < 3; i++)
                {
                    Vector3 arm = Radial(i * 2.4f + twist);
                    float radius = height * .044f;
                    if (ridge)
                    {
                        RidgeGrove.Spray(needles, Axis(.88f), arm * radius + Up(height * .131f),
                            Vector3.Cross(arm, Vector3.up) * radius, radius * .52f,
                            deep, larch ? 0xc9984eU : 0x6f8963U, .41f, 2);
                        continue;
                    }
                    leaves.Bough(Axis(.88f), arm * radius + Up(height * .117f),
                                 Vector3.Cross(arm, Vector3.up) * radius, radius * .74f,
                                 deep, larch ? 0xc9984eU : 0x6f8963U, .54f, .11f);
                }
            }

            private void Fallen(Vector3 p, int side)
            {
                Vector3 end = p + new Vector3(-side * 3.25f, -3.47f, 3.66f);
                Rock.Pipe(p, end, .145f, 0x937453, 9, .73f);
                for (int i = 0; i < 7; i++)
                {
                    Vector3 root = Vector3.Lerp(p, end, .11f + i * .13f);
                    Vector3 tip = root + new Vector3(Range(-.52f, .47f), Range(-.12f, .69f), .18f);
                    Rock.Pipe(root, tip, .041f, 0x8f735a, 5, .31f);
                }
            }
        }
    }
}
