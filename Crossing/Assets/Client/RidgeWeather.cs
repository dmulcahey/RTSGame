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
            // One stop more direct sun in clear air. Non-day levels below
            // are relative to the previous clear key. Keep night and dawn
            // at their original absolute intensities, including on a seek.
            internal const float ClearGain = 2f;
            // The secondary bank is unshadowed. Its contribution must
            // stay below the .7144 night key, even on the leeward bank.
            private const float NightReturn = .32f;
            internal const float ClearReturn = NightReturn * .25f;
            internal readonly float Strength, BankReturn, Exposure, Saturation, GradeWeight;
            internal readonly Color Key, Filter;
            internal readonly Vector4 Conditions;
            internal readonly int SettledPhase;

            // The same public phase redistributes the beam on all land
            // receivers. Retain the lens grade and neutral rain opening.
            private static (float strength,Color key,float bank,float exposure,float saturation,Color filter)
                Look(int phase,Color day) => phase switch
            {
                1 => (.73f/ClearGain,new Color(.95f,.98f,1f),NightReturn*.5f,-.25f,-18f,new Color(.83f,.92f,1)),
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
            }
        }

        internal void Present(Vector4 conditions,Camera lens,float rainBudget,int detail)
        {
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
            Graphics.RenderPrimitives(draw,MeshTopology.Triangles,6*grid*grid*(detail == 2 ? 2 : 1));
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
