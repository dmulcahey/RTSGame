#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Crossing
{
    /// <summary>
    /// Both cameras look at the same physical span. Nothing in this renderer
    /// issues orders, selects lanes, or decides the fate of a squad member.
    /// </summary>
    public sealed class ValleyScene : IDisposable
    {
        private static readonly int Clock = Shader.PropertyToID("_ValleySeconds");
        private static readonly int Failure = Shader.PropertyToID("_ValleyCollapse");
        private static readonly int SunVector = Shader.PropertyToID("_ValleySun");
        private static readonly int Quality = Shader.PropertyToID("_ValleyQuality");
        private static readonly Vector3 SunDirection = new Vector3(-.72f, .46f, .50f).normalized;
        private const string Folder = "Valley/";

        private readonly List<Object> owned = new List<Object>();
        private readonly Transform basin;
        private readonly Transform[] spans = new Transform[ValleyCollapse.Sections];
        private readonly Transform gate;
        private readonly Transform antenna;
        private readonly Transform halo;
        private readonly Transform stubs;
        private readonly Transform spray;
        private readonly ValleyDebris debris;
        private readonly ValleyWaves waves;
        private readonly Light sun;
        private readonly Light flash;
        private readonly Light landing;
        private readonly List<(MeshCollider surface, Rect area)> ridges = new List<(MeshCollider, Rect)>();
        private Bounds landscape;
        private readonly Material sky;
        private readonly Material priorSky;
        private readonly Light priorSun;
        private readonly AmbientMode priorAmbient;
        private readonly Texture priorCube;
        private readonly DefaultReflectionMode priorMode;
        private readonly Texture2D rock = Load<Texture2D>("rock_face_03_Diffuse");
        private float previousAge = float.NaN;
        private bool? previousQuality;
        private readonly int loadingFrame = Time.frameCount;
        internal static readonly bool PrimeEffects =
            Array.IndexOf(Environment.GetCommandLineArgs(), "-river-skip-warmup") < 0;

        public ValleyScene(Transform root)
        {
            basin = Child("Meridian basin", root);
            priorSky = RenderSettings.skybox;
            priorSun = RenderSettings.sun;
            priorAmbient = RenderSettings.ambientMode;
            priorCube = RenderSettings.customReflectionTexture;
            priorMode = RenderSettings.defaultReflectionMode;
            sky = Paint("ValleySky");
            sun = Sunlight();
            RenderSettings.skybox = sky;
            RenderSettings.sun = sun;
            var reflections = Load<Cubemap>("HighRidge");
            RenderSettings.ambientMode = AmbientMode.Skybox;
            RenderSettings.defaultReflectionMode = DefaultReflectionMode.Custom;
            RenderSettings.customReflectionTexture = reflections;
            DynamicGI.UpdateEnvironment();
            Shader.SetGlobalTexture("_CrossingReflection", reflections);
            Debug.Log($"Valley HDR {reflections.width} {reflections.format} {reflections.mipmapCount} mips, {QualitySettings.activeColorSpace}");
            Shader.SetGlobalVector(SunVector, SunDirection);
            flash = Lamp("Fracture arc", new Vector3(-1.85f, 1.03f, -1.4f), new Color(1, .58f, .27f), 0, 15);
            landing = Lamp("Transfer lock", new Vector3(27.5f, 1.82f, -7), new Color(.21f, .79f, 1), 8, 6,
                new Vector3(-1, -.68f, 0));
            foreach (int side in new[] { -1, 1 })
            {
                Lamp("Span work light", new Vector3(7.65f * side, 3.58f, -5.13f), new Color(1, .75f, .45f), 24, 11,
                    new Vector3(-.55f * side, -1, .94f));
                Lamp("Abutment lamp", new Vector3(7.64f * side, -2.48f, -5.34f),
                    new Color(1, .47f, .152f), 8.2f, 6.8f, new Vector3(-.55f * side, -.85f, .16f));
            }

            Material apron = Surface("Apron", 0);
            Material stone = Surface("Basalt", 1);
            Material alloy = Surface("Field works", 2);
            Material foliage = Surface("Wind breaks", 3);
            Draw("Approaches", ValleyTerrain.Aprons(), apron, false);
            var banks = new RiverBanks();
            var leaves = new ValleyMesh();
            ValleyMesh cliffs = ValleyTerrain.Cliffs(leaves);
            cliffs.Waterline(banks);
            Draw("Ravine", cliffs, stone);
            Draw("Wind breaks", leaves, foliage);
            foreach (var ridge in ValleyTerrain.Outcrops())
            {
                Mesh mesh = ridge.Stone.Bake(ridge.Name, true);
                Transform group = Draw(ridge.Name, mesh, stone, true);
                var surface = group.gameObject.AddComponent<MeshCollider>();
                surface.sharedMesh = mesh;
                Bounds extent = mesh.bounds;
                landscape.Encapsulate(extent);
                ridges.Add((surface, Rect.MinMaxRect(extent.min.x, extent.min.z, extent.max.x, extent.max.z)));
                Draw(ridge.Name + " canopy", ridge.Canopy, foliage).SetParent(group, false);
            }
            ValleyMesh foundations = ValleyWorks.Foundations();
            foundations.Waterline(banks);
            Draw("Abutments", foundations, alloy);
            Texture2D flow = banks.Bake();
            owned.Add(flow);
            Draw("Channel bed", RiverBanks.Bottom(), stone, false);
            Material water = Paint("ValleyRiver");
            water.SetTexture("_Banks", flow);
            water.SetTexture("_Detail", Resources.Load<Texture2D>("CurrentDetail"));
            water.SetFloat("_Still", Array.IndexOf(Environment.GetCommandLineArgs(), "-river-still") >= 0 ? 1 : 0);
            if (RiverMirror.Lit) water = Resources.Load<Material>("RiverLit");
            Draw("Current", RiverBanks.Surface(), water, false).gameObject.layer = 4;

            for (int i = 0; i < spans.Length; i++)
            {
                spans[i] = Draw("Primary span " + i, ValleyWorks.Span(i, false), alloy);
                Transform bypass = Draw("North span " + i, ValleyWorks.Span(i, true), alloy);
                bypass.localPosition = ValleyCollapse.Center(i) + Vector3.forward * 26;
            }
            gate = Draw("North interlock", ValleyWorks.Barricades(), alloy);
            stubs = Draw("Broken connections", ValleyCollapse.Stubs(), alloy);
            spray = Draw("Breakup", ValleyCollapse.Spray(), Paint("ValleySpray"), false);
            debris = new ValleyDebris(basin, alloy, owned);
            waves = new ValleyWaves(ValleyCollapse.Motion, flow);

            var station = new Vector3(32, 0, -7);
            Draw("East relay", ValleyWorks.Relay(), alloy).localPosition = station;
            antenna = Draw("Aerial", ValleyWorks.Aerial(), alloy);
            antenna.localPosition = station + Vector3.up * 4.73f;
            halo = Draw("Garrison lights", ValleyWorks.Halo(), alloy, false);
            halo.localPosition = station;
            Present(0, -1, true, false, true);
        }

        public void Present(float seconds, float collapseAge, bool detourAvailable, bool occupied, bool quality)
        {
            Shader.SetGlobalFloat(Clock, seconds);
            waves.Present(collapseAge);
            if (previousQuality != quality)
            {
                previousQuality = quality;
                Shader.SetGlobalFloat(Quality, quality ? 1 : 0);
                sun.shadows = quality ? LightShadows.Soft : LightShadows.Hard;
            }
            Active(gate, !detourAvailable);
            Active(halo, occupied);
            landing.intensity = occupied ? 16 + 3 * Mathf.Sin(seconds * 3) : 7;
            antenna.localRotation = Quaternion.Euler(0, seconds * 14, 0);

            float age = collapseAge < 0 ? -1 : Mathf.Min(collapseAge, 4.4f);
            // Submit the inactive spray material once on the first camera pass.
            // Its vertices clip out until discovery. This prepares the actual
            // Metal pipeline before the incident without a global shader warmup.
            Active(spray, (PrimeEffects && Time.frameCount == loadingFrame) || (age >= 0 && age < 4.4f));
            if (age == previousAge) return;
            previousAge = age;
            flash.intensity = age < 0 ? 0 : 235 * Mathf.Exp(-age * 13) +
                61 * Mathf.Exp(-Mathf.Abs(age - .22f) * 31);
            Shader.SetGlobalFloat(Failure, age);
            Active(stubs, age >= .52f);
            debris.Present(age);
            for (int i = 0; i < spans.Length; i++) ValleyCollapse.Move(spans[i], i, age);
        }

        // The simulation owns XZ movement. Use the same static rock triangles for
        // placement and picking, excluding foliage and the other bank furniture.
        public float SurfaceY(float x, float z)
        {
            if (!landscape.Contains(new Vector3(x, 0, z))) return 0;
            float y = 0;
            foreach (var ridge in ridges)
            {
                if (!ridge.area.Contains(new Vector2(x, z))) continue;
                float top = landscape.max.y + 1;
                var down = new Ray(new Vector3(x, top, z), Vector3.down);
                if (ridge.surface.Raycast(down, out RaycastHit hit, top - y)) y = hit.point.y;
            }
            return y;
        }

        public Vector3 Ground(Ray ray)
        {
            float distance = -ray.origin.y / Mathf.Min(ray.direction.y, -.001f);
            foreach (var ridge in ridges)
                if (ridge.surface.Raycast(ray, out RaycastHit hit, distance)) distance = hit.distance;
            return ray.GetPoint(distance);
        }

        private static void Active(Transform item, bool enabled)
        {
            if (item.gameObject.activeSelf != enabled) item.gameObject.SetActive(enabled);
        }

        private static Transform Child(string name, Transform root)
        {
            Transform child = new GameObject(name).transform;
            child.SetParent(root, false);
            return child;
        }

        private Light Sunlight()
        {
            Transform source = Child("Evening sun", basin);
            source.rotation = Quaternion.LookRotation(-SunDirection, Vector3.up);
            var light = source.gameObject.AddComponent<Light>();
            light.type = LightType.Directional;
            light.color = new Color(1, .87f, .725f);
            light.intensity = 1.88f;
            light.shadowStrength = .91f;
            light.shadowBias = .047f;
            light.shadowNormalBias = .19f;
            light.shadowNearPlane = .15f;
            return light;
        }

        private Light Lamp(string label, Vector3 position, Color color, float intensity, float range,
            Vector3? direction = null)
        {
            Transform emitter = Child(label, basin);
            emitter.localPosition = position;
            Light light = emitter.gameObject.AddComponent<Light>();
            light.type = direction.HasValue ? LightType.Spot : LightType.Point;
            if (direction.HasValue)
            {
                emitter.localRotation = Quaternion.LookRotation(direction.Value);
                light.spotAngle = 123f;
                light.innerSpotAngle = 62f;
            }
            light.shadows = LightShadows.Soft;
            light.shadowBias = .045f;
            light.shadowNormalBias = .17f;
            light.shadowNearPlane = .08f;
            light.shadowStrength = .95f;
            light.color = color;
            light.intensity = intensity;
            light.range = range;
            return light;
        }

        private static T Load<T>(string name) where T : Object
        {
            T result = Resources.Load<T>(Folder + name);
            if (!result) throw new InvalidOperationException("Missing valley resource " + name);
            return result;
        }

        private Material Paint(string shaderName)
        {
            var paint = new Material(Load<Shader>(shaderName)) { name = shaderName };
            if (paint.HasProperty("_Stone")) paint.SetTexture("_Stone", rock);
            owned.Add(paint);
            return paint;
        }

        private Material Surface(string name, int kind)
        {
            Material paint = Paint("ValleySurface");
            paint.name = name;
            paint.SetTexture("_Asphalt", Load<Texture2D>("worn_asphalt_Diffuse"));
            paint.SetTexture("_Plate", Load<Texture2D>("metal_plate_02_Diffuse"));
            paint.SetTexture("_Soil", Load<Texture2D>("rocky_terrain_02_Diffuse"));
            foreach (var scan in new[] { ("Stone","rock_face_03"), ("Soil","rocky_terrain_02"),
                                         ("Asphalt","worn_asphalt"), ("Plate","metal_plate_02") })
            {
                paint.SetTexture("_" + scan.Item1 + "Bump", Load<Texture2D>(scan.Item2 + "_nor_gl"));
                paint.SetTexture("_" + scan.Item1 + "Rough", Load<Texture2D>(scan.Item2 + "_Rough"));
            }
            paint.SetFloat("_Surface", kind);
            return paint;
        }

        private Transform Draw(string label, ValleyMesh builder, Material material, bool shadows = true)
            => Draw(label, builder.Bake(label), material, shadows);

        private Transform Draw(string label, Mesh mesh, Material material, bool shadows)
        {
            var child = Child(label, basin);
            owned.Add(mesh);
            child.gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = child.gameObject.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = shadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            return child;
        }

        public void Dispose()
        {
            waves.Dispose();
            if (RenderSettings.sun == sun) RenderSettings.sun = priorSun;
            if (RenderSettings.skybox == sky)
            {
                RenderSettings.skybox = priorSky;
                RenderSettings.ambientMode = priorAmbient;
                RenderSettings.defaultReflectionMode = priorMode;
                RenderSettings.customReflectionTexture = priorCube;
            }
            if (basin) Object.Destroy(basin.gameObject);
            foreach (Object asset in owned) Object.Destroy(asset);
            owned.Clear();
        }
    }
}
