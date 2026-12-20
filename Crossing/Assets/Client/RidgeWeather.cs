#nullable enable
using System;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Crossing
{
    // Only the public sky, fixed streets and the field clock drive weather.
    // In particular the rain never queries colliders or a list of occupants.
    internal sealed class RidgeWeather : IDisposable
    {
        private const int Grid = 96;
        private static readonly int Climate = Shader.PropertyToID("_RidgeClimate");
        private static readonly int Detail = Shader.PropertyToID("_RainDetail");
        private static readonly int Roof = Shader.PropertyToID("_RainRoof");
        private static readonly int Ceiling = Shader.PropertyToID("_RainCeiling");
        private readonly Material drops = new Material(Resources.Load<Shader>("Valley/RidgeRain"));
        private readonly Vector4[] roof = new Vector4[RidgeMap.Players];
        private Transform? courts;

        // The two public arcades face opposite ways but both are on the street
        // axes. Use the actual roof and pendant sockets on this survey. This
        // excludes the linked counters without drying the pavement outside.
        private void Survey(Transform? current)
        {
            if (ReferenceEquals(courts,current)) return;
            courts = current;
            Array.Clear(roof,0,roof.Length);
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
                    var box = levels[0].renderers[0].bounds;
                    roof[count] = new Vector4(box.center.x,box.center.z,box.extents.x,box.extents.z);
                    ceiling[count++] = socket.position.y + .12f;
                }
            }
            Shader.SetGlobalVectorArray(Roof,roof);
            Shader.SetGlobalVector(Ceiling,ceiling);
        }

        // Keep whole, centred cells in both vertical layers. The same
        // column at the same position retains its seed and landing time.
        internal static int RainGrid(float fraction) => 2*Mathf.CeilToInt(Grid*.5f*Mathf.Sqrt(fraction));

        internal void Present(DuelView? state,Camera lens,Transform? publicCourts,float rainBudget)
        {
            int phase = state == null ? 0 : RidgeTactics.Phase(state.Config,state.Tick);
            float age = state == null || state.Config.WeatherTicks == 0 ? 0 :
                (state.Tick % state.Config.WeatherTicks)/(float)Duel.Rate;
            float rain = phase == 1 ? Mathf.SmoothStep(0,1,age*2) : 0;
            // Damp stone persists after the shower. Derive it from the phase
            // instead of accumulated time so a seek restores its exact finish.
            float film = phase == 2 ? Mathf.Exp(-age/38) : rain;
            int detail = RidgeEffects.Detail;
            Shader.SetGlobalVector(Climate,new Vector4(rain,film,phase == 2 ? 1 : 0,phase == 3 ? 1 : 0));
            Shader.SetGlobalFloat(Detail,detail);
            // The covered paving uses these bounds in dry weather too.
            // Sample the public roof as soon as the court changes.
            Survey(publicCourts);
            if (rain <= 0 || detail == 0 || lens.transform.position.y >= 60) return;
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
            Survey(null);
            Object.Destroy(drops);
        }
    }
}
