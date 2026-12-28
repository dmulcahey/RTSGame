#nullable enable
using System;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Crossing
{
    // Low-frequency public irradiance, in the canonical opaque arcade's
    // local metres. Two samples across the narrow entrance pier. Pad the
    // footprint by the shell height to retain the open-street transition.
    internal static class RidgeCourtSky
    {
        internal const string Resource = "ArcadeSky";
        internal const float Step = .4f;
        internal static Vector3Int Grid(Bounds bounds)
        {
            int border=Mathf.CeilToInt(bounds.size.y/Step)+1;
            return Vector3Int.CeilToInt(bounds.size/Step)+new Vector3Int(2*border,2,2*border);
        }
        internal static Vector3 Point(Bounds b,Vector3Int grid,int x,int y,int z) =>
            b.center+Step*(new Vector3(x+.5f,y+.5f,z+.5f)-.5f*(Vector3)grid);

        internal static float Fade(Bounds b,Vector3 point)
        {
            var p=point-b.center;
            float outside=Mathf.Max(Mathf.Abs(p.x)-b.extents.x,Mathf.Abs(p.z)-b.extents.z);
            return Mathf.SmoothStep(1,0,outside/b.extents.y-1);
        }

        // The installed courts have positive, independently editable scale
        // on each axis and a street bearing of 0 or 180 degrees. The centre
        // of the renderer bounds is the world centre of the local volume.
        internal static Vector4 Frame(Transform source,Texture3D field,float height)
        {
            var scale=source.lossyScale;
            float turn=source.forward.z<0 ? -1 : 1;
            return new Vector4(turn/(Step*field.width*scale.x),1/(Step*field.height*scale.y),
                turn/(Step*field.depth*scale.z),height);
        }
    }

    // Only the public sky, fixed streets and the field clock drive weather.
    // In particular the rain never queries colliders or a list of occupants.
    internal sealed class RidgeWeather : IDisposable
    {
        private const int Grid = 96;
        internal static readonly int Climate = Shader.PropertyToID("_RidgeClimate");
        private static readonly int Detail = Shader.PropertyToID("_RainDetail");
        private static readonly int Roof = Shader.PropertyToID("_RainRoof");
        private static readonly int Ceiling = Shader.PropertyToID("_RainCeiling");
        private readonly Material drops = new Material(Resources.Load<Shader>("Valley/RidgeRain"));
        private readonly Vector4[] roof = new Vector4[RidgeMap.Banks];
        private static readonly int Sky = Shader.PropertyToID("_ArcadeSky");
        private static readonly int Frame = Shader.PropertyToID("_ArcadeFrame");
        private static readonly int Bias = Shader.PropertyToID("_ArcadeBias");
        private readonly Vector4[] frame = new Vector4[RidgeMap.Banks];
        private Transform? courts;

        // The two public arcades face opposite ways but both are on the street
        // axes. Use the actual roof and pendant sockets on this survey. This
        // excludes the linked counters without drying the pavement outside.
        internal void BindCourts(Transform? current)
        {
            if (ReferenceEquals(courts,current)) return;
            Array.Clear(roof,0,roof.Length);
            Array.Clear(frame,0,frame.Length);
            Texture3D? sky=null;
            Vector4 ceiling = Vector4.zero;
            int count = 0;
            if (current != null)
            {
                foreach (var group in current.GetComponentsInChildren<LODGroup>())
                {
                    if (group.name != RidgeCourtPlan.Arcade || count == roof.Length) continue;
                    var socket = group.transform.Find(RidgeMarketLighting.Centre);
                    var levels = group.GetLODs();
                    if (!socket || levels.Length == 0 || levels[0].renderers.Length == 0) continue;
                    sky??=Resources.Load<Texture3D>(RidgeCourtSky.Resource);
                    if(!sky) throw new InvalidOperationException("Missing public arcade sky.");
                    var renderer=levels[0].renderers[0];
                    var box=renderer.bounds;
                    frame[count]=RidgeCourtSky.Frame(renderer.transform,sky,box.center.y);
                    roof[count] = new Vector4(box.center.x,box.center.z,box.extents.x,box.extents.z);
                    ceiling[count++] = socket.position.y + .12f;
                }
            }
            Shader.SetGlobalTexture(Sky,sky);
            Shader.SetGlobalVectorArray(Frame,frame);
            // Offset half a voxel along the receiver normal. Use the actual
            // local field dimensions after a map or authoring change.
            Shader.SetGlobalVector(Bias,sky==null ? Vector4.zero :
                new Vector4(.5f/sky.width,.5f/sky.height,.5f/sky.depth,0));
            Shader.SetGlobalVectorArray(Roof,roof);
            Shader.SetGlobalVector(Ceiling,ceiling);
            courts=current;
        }

        // Keep whole, centred cells in both vertical layers. The same
        // column at the same position retains its seed and landing time.
        internal static int RainGrid(float fraction) => 2*Mathf.CeilToInt(Grid*.5f*Mathf.Sqrt(fraction));

        // Only the public phase clock drives the key, grading and shader
        // weights. Use the original half-second shower onset at each boundary.
        // No previous view, frame rate or display measurement enters a seek.
        internal readonly struct Lighting
        {
            internal const float TransitionSeconds = .5f;
            private const float DryingSeconds = 38f;
            // Clear and clouded daylight share the same incident scale.
            // Night and dawn retain absolute intensities, including on a seek.
            internal const float ClearGain = 2f;
            // Degrees above the horizon and clockwise from survey north.
            // The ground-to-sun ray points opposite the directional light.
            private const float Elevation = 26f, Bearing = 34f;
            internal static readonly Vector3 Daylight =
                Quaternion.Euler(Elevation,180f + Bearing,0)*Vector3.back;
            // The secondary bank is unshadowed. Its contribution must
            // stay below the .7144 night key, even on the leeward bank.
            private const float NightReturn = .32f;
            internal const float ClearReturn = NightReturn * .25f;
            internal readonly float Strength, BankReturn, Exposure, Saturation, GradeWeight;
            internal readonly Color Key, Filter;
            internal readonly Vector4 Conditions;
            internal readonly int SettledPhase;

            // Under cloud, 73% of clear incident light reaches the renderer.
            // RidgeBeam and RidgeDome split that light between the directional
            // shaft and the broad sky. The key and panorama already cool the
            // light. Preserve the rain EV without tinting every surface again.
            private static (float strength,Color key,float bank,float exposure,float saturation,Color filter)
                Look(int phase,Color day) => phase switch
            {
                1 => (.73f,new Color(.95f,.98f,1f),NightReturn*.5f,-.25f,-18f,Color.white),
                2 => (.38f/ClearGain,new Color(.58f,.72f,1f),NightReturn,-.50f,-12f,new Color(.74f,.84f,1)),
                3 => (.75f/ClearGain,new Color(1,.75f,.6f),NightReturn*.5f,-.33f,0f,new Color(1,.89f,.84f)),
                _ => (1f,day,ClearReturn,0f,0f,Color.white)
            };

            internal Lighting(RidgeConfig? rules,int tick,Color day)
            {
                int period=rules?.WeatherTicks ?? 0;
                int phase=rules==null ? 0 : RidgeTactics.Phase(rules,tick);
                int elapsed=period==0 ? 0 : tick%period;
                float age=elapsed/(float)Duel.Rate;
                float t=period==0 || tick<period ? 1 : Mathf.SmoothStep(0,1,age/TransitionSeconds);
                int from=t==1 ? phase : RidgeTactics.Phase(rules!,tick-elapsed-1);
                SettledPhase=t==1 ? phase : -1;
                var target=Look(phase,day);
                var prior=from==phase ? target : Look(from,day);
                Strength=Mathf.Lerp(prior.strength,target.strength,t);
                BankReturn=Mathf.Lerp(prior.bank,target.bank,t);
                Key=Color.Lerp(prior.key,target.key,t);

                // Day inherits RiverLight and the distance-dependent lens.
                // Fade the volume itself at either Day edge to preserve both.
                GradeWeight=Mathf.Lerp(from==0 ? 0 : 1,phase==0 ? 0 : 1,t);
                if (from==0) prior=target;
                if (phase==0) target=prior;
                Exposure=Mathf.Lerp(prior.exposure,target.exposure,t);
                Saturation=Mathf.Lerp(prior.saturation,target.saturation,t);
                Filter=Color.Lerp(prior.filter,target.filter,t);

                float Weight(int sky) => Mathf.Lerp(from==sky ? 1 : 0,phase==sky ? 1 : 0,t);
                float rain=Weight(1), night=Weight(2);
                // Night keeps the existing absolute drying curve. Fade any
                // film left on the last night tick into the dry dawn.
                float film=phase==2 ? Mathf.Exp(-age/DryingSeconds) :
                    from==2 ? night*Mathf.Exp(-((period-1)/(float)Duel.Rate)/DryingSeconds) : rain;
                Conditions=new Vector4(rain,film,night,Weight(3));
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                // Isolate the production clouded key and bank on the opening
                // dry frame. No rain, film, grading or clock change. Bypass
                // the phase-only light cache while the study owns this look.
                if (landscape?.DryCloud == true)
                {
                    if (rules == null || tick != 0 || phase != 0)
                        throw new InvalidOperationException("Overcast requires the opening survey.");
                    var covered = Look(1,day);
                    Strength = covered.strength;
                    Key = covered.key;
                    BankReturn = covered.bank;
                    SettledPhase = -1;
                }
                landscape?.Applied(BankReturn, Exposure, GradeWeight);
#endif
            }
        }

#if UNITY_EDITOR || CROSSING_DIAGNOSTICS
        // Fixed reference lights keep the same geometry comparison useful
        // when production daylight changes. The first pair isolates bearing,
        // the second pair elevation. Only the diagnostic viewer can set one.
        internal static Quaternion LandscapeRotation(string study)
        {
            var ray = new Vector3(.0177f,.2849f,.9584f);
            var low = Quaternion.LookRotation(-ray,Vector3.up);
            const float bearing = 52, elevation = 38;
            return study switch
            {
                "Low" => low,
                "Angled" => Quaternion.AngleAxis(bearing-Mathf.Atan2(ray.x,ray.z)*Mathf.Rad2Deg,Vector3.up)*low,
                "High" => Quaternion.Euler(elevation,bearing+180,0),
                _ => throw new ArgumentException("Unknown sunlight control.",nameof(study))
            };
        }
#endif

#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
        // The static landscape harness observes the ordinary phase and draw.
        // Only a controlled solar study moves the key. The registered
        // panorama, shadow light and reflected views must move together.
        private static LandscapeWitness? landscape;
        internal static LandscapeWitness LandscapeLight(string lookSky) => new LandscapeWitness(lookSky);

        internal sealed class LandscapeWitness : IDisposable
        {
            private readonly Light sun;
            private readonly Quaternion saved;
            private readonly Vector4 panorama;
            private readonly bool wet, angled;
            private const string Cover = "_RidgeDryCloud";
            private int frame = -1, observed = -1, lightingFrame = -1;
            internal bool DryCloud { get; }
            internal float Bank { get; private set; }
            internal float Exposure { get; private set; }
            internal float Cloud { get; private set; }
            internal int RainVertices { get; private set; }

            internal LandscapeWitness(string lookSky)
            {
                wet = lookSky == "Rain";
                DryCloud = lookSky == "Overcast";
                angled = lookSky is "Low" or "Angled" or "High";
                sun = RenderSettings.sun;
                if (landscape != null || !sun || Shader.GetGlobalFloat(Cover) != 0 ||
                    (!wet && !angled && !DryCloud && lookSky != "Day"))
                    throw new InvalidOperationException("Missing or overlapping landscape light.");
                saved = sun.transform.rotation;
                panorama = Shader.GetGlobalVector("_ValleySun");
                RequireSun();
                landscape = this;
                try
                {
                    if (DryCloud) Shader.SetGlobalFloat(Cover,1);
                    if (!angled) return;
                    sun.transform.rotation = LandscapeRotation(lookSky);
                    var ray = -sun.transform.forward;
                    Shader.SetGlobalVector("_ValleySun",new Vector4(ray.x,ray.y,ray.z,1));
                    RequireSun();
                }
                catch { Dispose(); throw; }
            }

            private void RequireSun()
            {
                var ray = -sun.transform.forward;
                if (sun != RenderSettings.sun || !sun.isActiveAndEnabled ||
                    !((Shader.GetGlobalVector("_ValleySun")-new Vector4(ray.x,ray.y,ray.z,1)).sqrMagnitude < 1e-8f))
                    throw new InvalidOperationException("Landscape sky and key disagree.");
            }

            internal void Applied(float bank, float exposure, float grade)
            {
                if (grade != (wet ? 1 : 0))
                    throw new InvalidOperationException("Unexpected landscape weather grade.");
                Bank = bank;
                Exposure = exposure * grade;
                lightingFrame = Time.frameCount;
            }

            internal void Begin(Vector4 conditions, float budget, int detail)
            {
                if (lightingFrame != Time.frameCount || frame == Time.frameCount || budget != 1 || detail != 2 ||
                    !conditions.Equals(wet ? new Vector4(1,1,0,0) : Vector4.zero))
                    throw new InvalidOperationException("Unsettled or repeated landscape weather.");
                RequireSun();
                frame = Time.frameCount;
                RainVertices = 0;
            }

            internal void Submitted(int vertices) => RainVertices = vertices;

            internal Vector4 Validate()
            {
                RequireSun();
                var climate = Shader.GetGlobalVector(Climate);
                float dry = Shader.GetGlobalFloat(Cover);
                if (landscape != this || frame <= observed || dry != (DryCloud ? 1 : 0) ||
                    Shader.GetGlobalFloat(Detail) != 2 ||
                    !climate.Equals(wet ? new Vector4(1,1,0,0) : Vector4.zero) ||
                    RainVertices != (wet ? 12*Grid*Grid : 0))
                    throw new InvalidOperationException("Missing or incorrect landscape weather presentation.");
                Cloud = Mathf.Max(climate.x,dry);
                observed = frame;
                return climate;
            }

            public void Dispose()
            {
                if (landscape != this) return;
                landscape = null;
                if (DryCloud) Shader.SetGlobalFloat(Cover,0);
                if (!angled || !sun || sun != RenderSettings.sun) return;
                sun.transform.rotation = saved;
                Shader.SetGlobalVector("_ValleySun",panorama);
                RequireSun();
            }
        }
#endif

        internal void Present(Vector4 conditions,Camera lens,float rainBudget,int detail)
        {
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            landscape?.Begin(conditions,rainBudget,detail);
#endif
            float rain=conditions.x;
            Shader.SetGlobalVector(Climate,conditions);
            Shader.SetGlobalFloat(Detail,detail);
            // The grid samples the visible column at any camera height.
            // Projected streak length and the lens frustum limit visibility.
            if (rain <= 0 || detail == 0) return;
            // One ordered draw before the mandatory shroud, excluded from
            // probes, minimaps, mirror cameras and the Rescue sequence.
            var draw = new RenderParams(drops)
            {
                camera=lens, layer=8, shadowCastingMode=ShadowCastingMode.Off,
                receiveShadows=false, lightProbeUsage=LightProbeUsage.Off,
                worldBounds=new Bounds(lens.transform.position,Vector3.one * lens.farClipPlane)
            };
            int grid=RainGrid(rainBudget);
            drops.SetInt("_Grid",grid);
            int vertices = 6*grid*grid*(detail == 2 ? 2 : 1);
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            if (landscape != null && (grid != Grid || vertices != 12*Grid*Grid || !drops.shader.isSupported))
                throw new InvalidOperationException("Unexpected landscape rain submission.");
#endif
            Graphics.RenderPrimitives(draw,MeshTopology.Triangles,vertices);
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            landscape?.Submitted(vertices);
#endif
        }

        public void Dispose()
        {
            Shader.SetGlobalVector(Climate,Vector4.zero);
            Shader.SetGlobalFloat(Detail,0);
            BindCourts(null);
            if(Application.isPlaying) Object.Destroy(drops);
            else Object.DestroyImmediate(drops);
        }
    }
}
