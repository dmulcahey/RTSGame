#nullable enable
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Random = System.Random;

namespace Crossing
{
    // CU-W01 garden walks, CW-W01 wet service paths and drainage. The western
    // collector quay carries the dark iron and brass details of FS-W01.
    // Decoration only. The uninterrupted terrain mesh still owns the ground.
    internal sealed class RidgeVerge : MonoBehaviour
    {
        // Extend the same texel lattice under the narrower Quays paving.
        // Keep the original samples aligned with the planted beds and grates.
        const int Width = 1024, Margin = 24, Height = 192 + 2 * Margin;
        const float Step = 96f / Width, South = 4 - Margin * Step;
        readonly List<Mesh> meshes = new();
        Texture2D mask = null!;

        internal static void Build(Transform basin, Material alloy, Material foliage, Material stone)
        {
            var root = new GameObject("Ridge | storm gardens") { layer = basin.gameObject.layer };
            root.transform.SetParent(basin, false);
            root.AddComponent<RidgeVerge>().Make(alloy, foliage, stone);
        }

        // Align each catch basin with the outlet beneath it in ValleyWorks.Inlet.
        static float Outlet(bool east) => east ? 16.7f : 9.36f;

        static float Fade(float lo, float hi, float v)
            => Mathf.SmoothStep(0, 1, Mathf.InverseLerp(lo, hi, v));

        // Both walks meet the crossing stripe at x = 12.12. The gentler
        // east bend keeps the full grate clear of the stone border.
        static float RiverWalk(bool east, float z)
        {
            float t = (z-5)*Mathf.PI/8;
            float bend = Mathf.Sin(t);
            return 12.12f + (east ? bend*(.52f+.73f*bend) :
                .45f*Mathf.Sin(t*2) + .85f*Mathf.Sin(t*.5f));
        }

        static float GardenWalk(float x) => 11.3f + 1.81f*Mathf.Sin((x-22)*.34f) + .14f*(x-22);
        static float QuayWalk(float z)
        {
            // Ease both paved ends into the ramp axis. The old walk lost
            // its stone edging ~2 m before the narrower road surface.
            float span = Mathf.Min(z,26-z);
            float bend = Mathf.Sin((span-5)*Mathf.PI/16);
            return 43 - 1.86f*bend*Fade(2.4f,5,span);
        }

        // The ramp entries at x=43 have a broad stone fan on the field
        // side of each gutter. Use the same widths for the turf cut and
        // the physical edging, including the narrower north carriageway.
        static float QuayHalf(float z)
        {
            float fromGutter = z>13 ? 26-z-2.14f : z-2.73f;
            return .59f + .67f*(1-Fade(.18f,2.71f,fromGutter));
        }

        static float GardenHalf(float x) =>
            .59f + .48f*(1-Fade(20.39f,23.62f,x)) + .3f*Fade(38.46f,40.54f,x);

        static Color32 Plot(float worldX, float z)
        {
            bool east = worldX > 0;
            float x = Mathf.Abs(worldX);
            float span = Mathf.Min(z, 26-z);
            if (x < 9.5f || x > 47.8f || span < 1.82f)
                return default;

            // Break up the cut edges with patches of exposed clay, never
            // move the line of a walkway or grate with the noise field.
            float broad = Mathf.PerlinNoise(81 + worldX*.23f, 42 + z*.33f);
            float patch = Mathf.PerlinNoise(58 + worldX*1.11f, 77 + z*1.27f) - .5f;
            // Use the same soil patches for the ground colour and clumps
            // of vegetation. The drainage channel controls the wetter beds.
            float lush = Fade(.31f,.67f,broad + .19f*patch);
            float rain, path, cover;
            float outlet = Outlet(east);
            float edge = 0, turnWear = 0, pool = 0;
            if (x < 18)
            {
                // Between the bridges: a looping paved walk on the east and
                // a worn maintenance trail to the western inspection grate.
                float distance = Mathf.Abs(x-RiverWalk(east,Mathf.Clamp(z,5,21)));
                path = east ? 1-Fade(.66f,.77f,distance) :
                    1-Fade(.21f,.85f,distance + patch*.29f);
                float run = Mathf.Abs(z-outlet) + .27f*Mathf.Abs(x-11);
                float damp = 1-Fade(.31f,2.56f,run + patch*.7f);
                float moss = 1-Fade(10.2f,11.92f,x + patch);
                rain = .23f + .51f*moss + .64f*damp + .42f*(broad-.4f);
                cover = .24f + .48f*moss + .53f*Fade(.68f,1.47f,distance) + .25f*damp;
                // The iron grate has a narrow stone surround.
                float sill = Mathf.Max(Mathf.Abs(x-11)-.45f, Mathf.Abs(z-outlet)-.72f);
                path = Mathf.Max(path,1-Fade(.05f,.27f,sill));
                // Broken strips of darker, freshly turned planting soil.
                float strip = Mathf.Abs(distance-1.21f) + .25f*patch;
                float bed = (1-Fade(.11f,.74f,strip))*lush;
                cover += .42f*bed - .56f*Fade(14.1f,15.2f,x) - .32f*(1-lush)*(1-moss);
                rain += .29f*bed;
                edge = Fade(.30f,.72f,distance);
                turnWear = 1-Fade(4.85f,6.84f,span);
            }
            else
            {
                float inland = x-22;
                float seep = outlet + (east ? -.35f : .26f)*inland + 1.38f*Mathf.Sin(inland*.32f);
                float channel = Mathf.Abs(z-seep + .51f*(broad-.5f) + .23f*patch);
                float damp = 1-Fade(.1f,1.91f,channel);
                rain = .12f + (.28f+.38f*broad)*damp + .45f*broad;
                if (east)
                {
                    // Bent strips of ground cover in the ferry gardens flank
                    // the path between the bypass and the two quay entries.
                    // Run the last stones to the two gates at |x| = 43
                    // and into the inner service street across the shoulder.
                    float walk = z-GardenWalk(x);
                    float branch = x-QuayWalk(z);
                    // Open the inside of the bend into a three-way landing.
                    // The outer kerb remains continuous past the junction.
                    float cross = Mathf.Abs(branch)-QuayHalf(z);
                    float distance = .59f + (branch > 0 ? cross :
                        Mathf.Min(Mathf.Abs(walk)-GardenHalf(x),cross));
                    path = 1-Fade(.49f,.62f,distance);
                    // The planted crescents widen where the swale crosses
                    // the walk. Leave worn corners at the entrances.
                    float join = Mathf.Abs(walk)+Mathf.Abs(branch);
                    turnWear = 1-Mathf.Min(Fade(.65f,2.13f,join),
                        Mathf.Min(Fade(20.25f,22.48f,x),Fade(2.74f,4.6f,span)));
                    turnWear *= 1-Fade(.67f,1.74f,distance);
                    edge = Fade(.22f,.56f,distance);
                    float lip = Fade(.58f,.95f,distance);
                    float bed = lip*(1-Fade(1.45f,2.83f+1.24f*damp,distance+.38f*patch))
                        * (.53f+.47f*lush)*(1-turnWear);
                    cover = .13f + .53f*lush + .26f*damp + .71f*bed - .22f*turnWear;
                    rain += .23f*bed;
                    // The dressed middle drains into the lips of the walk.
                    pool = (.31f+.48f*turnWear)*(1-Fade(.08f,.46f,
                        Mathf.Abs(distance-.51f+.19f*patch)));
                }
                else
                {
                    // Packed twin haul tracks turn into the old west landing.
                    float turn = 17.77f - inland*.52f + 1.08f*Mathf.Sin(.28f*inland)
                        - 5.25f*Fade(37,46.3f,x);
                    // Align the last wheel lengths with the workshop ramp,
                    // and compact a shared gravel throat at either end.
                    float offset = Mathf.Lerp(x-43,z-turn,Fade(3.36f,7.8f,z));
                    float throat = 1-Mathf.Min(Fade(20.14f,25.3f,x),Fade(3.09f,7.1f,z));
                    float wheels = Mathf.Abs(Mathf.Abs(offset)-1.04f);
                    float rut = 1-Fade(.15f,.64f,wheels + patch*.17f);
                    float scrape = 1-Fade(1.12f+.39f*throat,2.41f+.41f*throat,
                        Mathf.Abs(offset) + patch*.43f);
                    // Braking into the landing scours the outside wheel.
                    // The raised strip between the ruts stays drier.
                    float braking = Fade(35,42,x)*Fade(.12f,.94f,offset);
                    float pack = (.26f+.38f*throat)*scrape;
                    path = Mathf.Lerp(pack,.98f,rut)*(.91f+.09f*broad);
                    rain += (.16f+.23f*lush+.17f*braking)*rut - .18f*scrape*(1-rut);
                    cover = .06f + .79f*lush + .41f*damp - .31f*scrape;
                    pool = rut*(.44f+.34f*throat+.16f*braking);
                }
                // The northern carriageway is narrower. Follow each road's
                // actual shoulder with a broken fringe of low ground cover.
                float shoulder = span - (z>13 ? 2.14f : 2.73f);
                cover *= Fade(.34f,2.91f,shoulder + .78f*patch + .91f*(lush-.5f));
                // Broken runoff at the foot of each shoulder, feeding the
                // same hollows as the existing drainage and planting.
                float toe = Mathf.Abs(shoulder-1.16f+.43f*patch+.96f*(broad-.5f));
                pool = Mathf.Max(pool,.66f*(1-Fade(.16f,1.41f,toe))+.29f*damp);
                pool *= Fade(20,23,x)*(.19f+.81f*lush);
            }

            // Join the two real grates on each side. Dark stone and damp
            // soil mark the run to the culvert. The street stays on top.
            float along = Fade(11,23,x);
            float drain = outlet + (east ? .09f : .69f)*along
                + along*(1-along)*(east ? 1.15f : -1.65f);
            float ditch = Mathf.Abs(z-drain + .27f*(broad-.5f)) + .17f*patch;
            float reach = Fade(10.31f,10.71f,x)*(1-Fade(23.16f,24.23f,x));
            float dampLine = reach*(1-Fade(.12f,.72f,ditch));
            rain = Mathf.Lerp(rain,.69f+.19f*broad,dampLine);
            cover *= 1-.45f*dampLine;
            // Water collects at the edges of the actual ironwork, including
            // the outer grate that used to sit in uninterrupted grass.
            float rim = Mathf.Max(Mathf.Abs(x-23)-.44f,Mathf.Abs(z-drain)-.68f);
            float wash = 1-Fade(.05f,.72f,rim+.28f*patch);
            rain = Mathf.Lerp(rain,.85f,wash);
            cover *= 1-.93f*wash;

            if (east)
            {
                // Polish the through line, leave wet seams along the kerbs
                // and carry fine grit onto the stone where the paths meet.
                float stain = edge*(.42f+.58f*lush)*(1-.52f*turnWear);
                float film = .36f+.41f*lush+.22f*stain+.11f*turnWear;
                rain = Mathf.Lerp(rain,Mathf.Max(rain,film),path);
                if (x>=18) rain *= 1-.35f*turnWear*path;
                cover *= 1-.91f*path;
                // Keep both the path's edge and the planting exclusion at
                // .25 unchanged. Weather only the interior paving.
                path -= Fade(.6f,1,path)*(.16f*stain+.12f*turnWear*(1-lush));
            }
            float extent = (1-Fade(43.8f,47.7f,x))*Fade(1.83f,2.34f,span);
            // Match the road's weathered edge even at the narrow gate.
            // Asphalt still masks the splat and owns the slotted gutter.
            if (east && x>18) extent = Mathf.Max(extent,path*Fade(1.82f,1.94f,span));
            float bare = Fade(.78f,1.08f,rain);
            cover = Mathf.Clamp01(cover + .48f*patch + .35f*(broad-.5f)) * (1-.85f*bare);
            // Leave the cover density and path exclusion unchanged.
            rain = Mathf.Lerp(rain,Mathf.Max(rain,.97f),pool);
            return new Color(path,cover,Mathf.Clamp01(rain + .18f*patch),extent);
        }

        void Make(Material alloy, Material foliage, Material stone)
        {
            // One linear, mipmapped splat for both the surface and planted
            // positions. Clamp to the zero border outside the inhabited strip.
            var pixels = new Color32[Width*Height];
            for (int row=0; row<Height; row++)
            for (int col=0; col<Width; col++)
                pixels[row*Width+col] = Plot((col+.5f-Width*.5f)*Step,South+(row+.5f)*Step);
            mask = new Texture2D(Width, Height, TextureFormat.RGBA32, true, true)
            {
                name = "Ridge | paths, planting, drainage and extent",
                wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear
            };
            mask.SetPixels32(pixels);
            mask.Apply(true,true);
            stone.SetTexture("_Verge",mask);
            stone.SetVector("_VergeMap",new Vector4(1/(Width*Step),1/(Height*Step),.5f,-South/(Height*Step)));

            foreach (int side in new[] {-1,1})
            {
                bool east = side > 0;
                var grates = new ValleyMesh();
                Grate(grates,11*side,Outlet(east),east);
                Grate(grates,23*side,Outlet(east)+(east ? .09f : .69f),east);
                Edging(grates,side);
                Draw(grates,alloy,east ? "Garden drains" : "Collector drains");
                var random = new Random(east ? 8437 : 7231);
                foreach (bool inner in new[] {true,false})
                {
                    var plants = new ValleyMesh();
                    if (inner) RiverBed(plants,side);
                    int tries = inner ? 1850 : 3400;
                    for (int i=0; i<tries; i++)
                    {
                        float x = Mathf.Lerp(inner ? 10.21f : 22.36f, inner ? 14.79f : 45.92f, (float)random.NextDouble());
                        float z = Mathf.Lerp(5.34f,20.66f,(float)random.NextDouble());
                        float gap = Mathf.Min(z-4.85f,RidgeMap.MinGapMetres-4.85f-z);
                        float cross = Mathf.Abs(x-18.5f)-3.35f;
                        if (Mathf.Min(gap,cross) < .43f || gap+cross < 2.18f) continue;
                        if (Mathf.Abs(x-23)<.69f && Mathf.Abs(z-Outlet(east))<1.64f) continue;
                        int col = (int)(Width*.5f + side*x/Step), row=(int)((z-South)/Step);
                        Color plot = pixels[row*Width+col];
                        if (plot.r > .25f || random.NextDouble() > plot.g*plot.a) continue;
                        if (inner && PermitApron(z)) continue;
                        Tuft(plants,new Vector3(side*x,-.006f,z),random,plot.g,plot.b,east);
                    }
                    Draw(plants,foliage,inner ? "River walk" : east ? "Ferry gardens" : "Haul road");
                }
            }
        }

        // Reuse the drain batch and the concrete finish. Pavers rise 9 mm
        // above the ground like the existing expansion plates at the span.
        static void Edging(ValleyMesh works, int side)
        {
            bool east = side > 0;
            void Stone(float x0, float z0, float x1, float z1, int key, float width)
            {
                uint tint = key%5==0 ? 0x01a89f88U : east ? 0x01cac6b7U : 0x019c8e71U;
                works.Beam(new Vector3(x0*side,-.011f,z0),new Vector3(x1*side,-.011f,z1),width,.04f,tint);
            }

            foreach (int edge in new[]{-1,1})
            for (int k=0;k<30;k++)
            {
                // On the service bank only the toe of the slope is lined.
                if (!east && (edge>0 || k%11>6)) continue;
                float a = 5.16f + k*.523f, b = a+.504f;
                float x0 = RiverWalk(east,a) + edge*.735f;
                float x1 = RiverWalk(east,b) + edge*.735f;
                if (Mathf.Abs(Outlet(east)-a-.252f)<1.03f && edge<0) continue;
                Stone(x0,a,x1,b,k,.14f);
            }
            if (east)
            {
                // Keep a continuous outer lip and an open T at the join.
                foreach (int edge in new[]{-1,1})
                {
                    for (int i=-4;i<35;i++)
                    {
                        float a = 5.16f+i*.523f, b = a+.504f;
                        if (i==-4) a=2.82f;
                        if (i==34) b=23.78f;
                        float u = QuayWalk(a)+edge*QuayHalf(a), v = QuayWalk(b)+edge*QuayHalf(b);
                        if (edge<0 && Mathf.Abs(a+.252f-GardenWalk(u))<GardenHalf(u)+.16f) continue;
                        Stone(u,a,v,b,i,.13f);
                    }
                    for (int i=-3;i<33;i++)
                    {
                        float x = 22.04f+i*.554f;
                        float end = x + (i==32 ? .76f : .534f);
                        float z = GardenWalk(x)+edge*GardenHalf(x);
                        Stone(x,z,end,GardenWalk(end)+edge*GardenHalf(end),i,.13f);
                    }
                }
            }
        }

        static bool PermitApron(float z) =>
            z >= RidgeMap.MinGapMetres*.5f - 5.2f && z <= RidgeMap.MaxGapMetres*.5f + 5.2f;

        static void RiverBed(ValleyMesh plants, int side)
        {
            // The planted ledge sits entirely inside the existing closed
            // bank. Keep the 1.15 m turning clearance outside |x| = 11.35.
            bool east = side>0;
            var random = new Random(east ? 1103 : 439);
            float Noise() => (float)random.NextDouble();
            for (int i=0;i<158;i++)
            {
                float z = 5.65f+14.7f*Noise();
                float patch = Mathf.PerlinNoise(18+side*5.24f,z*.61f);
                if (PermitApron(z) || Mathf.Abs(z-Outlet(east))<1.04f || patch < .35f) continue;
                float x = 10.37f+.59f*Noise();
                Vector3 foot = new Vector3(side*x,-.012f,z);
                float radius = .18f+.135f*Noise();
                float h = (.14f+.18f*Noise())*Mathf.Clamp01(patch*1.47f);
                float turn = 6.28f*Noise();
                bool flowers = patch>.54f && Noise()>.67f;
                for(int j=0;j<9;j++)
                {
                    Vector3 d = ValleyMesh.Radial(turn+j*2.39996f);
                    Vector3 leaf = d*(radius*(.49f+.51f*Noise()));
                    Vector3 up = Vector3.up*(h*(.54f+.46f*Noise()));
                    Vector3 half = Vector3.Cross(d,Vector3.up)*(.032f+.037f*Noise());
                    uint tint = j%3==0 ? 0x497442U : east ? 0x809c49U : 0x929039U;
                    if (flowers && j<3) tint = east ? 0xb4a2d1U : 0xd9a348U;
                    plants.Blade(foot,foot+leaf*.32f+up*.76f,half,foot+leaf+up*.55f,0x19251a,tint,.28f);
                }
            }
        }

        static void Tuft(ValleyMesh mesh, Vector3 foot, Random random, float growth, float wet, bool east)
        {
            float phase = (float)random.NextDouble()*6.2832f;
            bool sedge = wet > .59f;
            uint deep = sedge ? 0x1e3123u : 0x3b341au;
            uint fresh = sedge ? 0x729749u : growth > .68f ? 0x9baf4eu : 0xb39b55u;
            float size = (.065f+.053f*growth) * (.54f+.46f*(float)random.NextDouble());
            bool flowers = growth > .6f && random.NextDouble() < .14f;
            for (int k=0;k<7;k++)
            {
                Vector3 direction = ValleyMesh.Radial(phase + k*2.39996f);
                Vector3 reach = direction * (size*(.51f+.21f*(k%4)));
                Vector3 root = foot + reach*.22f;
                float rise = size * (.42f+.44f*(float)random.NextDouble());
                Vector3 middle = root + reach*.39f + Vector3.up*rise*.8f;
                Vector3 tip = root + reach + Vector3.up*rise*(sedge ? 1.09f : .6f);
                Vector3 wing = Vector3.Cross(Vector3.up,direction)*size*(sedge ? .13f : .23f);
                uint color = flowers && k<3 ? (east ? 0xb69adcU : 0xe5ac4bU) : fresh;
                mesh.Blade(root,middle,wing,tip,deep,color,.14f);
            }
        }

        static void Grate(ValleyMesh m, float x, float z, bool east)
        {
            // Recessed catch basket and side saddles under the line of travel.
            m.Box(x,-.012f,z,.88f,.035f,1.36f,0x212728);
            foreach (int sign in new[] {-1,1})
            {
                m.Box(x+sign*.417f,.008f,z,.064f,.028f,1.36f,0x736e5b);
                m.Box(x,.008f,z+sign*.65f,.774f,.028f,.059f,0x625b4d);
                m.Box(x+sign*.415f,.023f,z,.049f,.006f,.28f,east ? 0x2d60adu : 0xcb9a53u);
            }
            for(int i=-6;i<=6;i++)
                m.Box(x,.009f,z+i*.094f,.77f,.021f,.037f,0x565851);
        }

        void Draw(ValleyMesh data, Material material, string label)
        {
            var child = new GameObject(label){layer=gameObject.layer};
            child.transform.SetParent(transform,false);
            Mesh mesh = data.Bake(label);
            meshes.Add(mesh);
            child.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = child.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
        }

        void OnDestroy()
        {
            foreach (var mesh in meshes) Destroy(mesh);
            if (mask) Destroy(mask);
        }
    }
}
