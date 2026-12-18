#nullable enable
using UnityEngine;
using UnityEngine.Rendering;

namespace Crossing
{
    internal sealed partial class RidgeFleetView
    {
        // A short world-space disturbance belongs to a single visible hull.
        // Water layer 4 is omitted by RiverMirror. Probes are taken before
        // any live fleet object is activated. No trace is stored on the map.
        private sealed class Wake
        {
            private readonly Transform bow,port,starboard;
            private readonly ParticleSystem foam;
            private float distance,drip;

            internal Wake(Transform hull,Material material)
            {
                bow=Socket(hull,"Bow");
                port=Socket(hull,"WakeL");
                starboard=Socket(hull,"WakeR");
                var root=Child(hull,"Slipstream");
                root.gameObject.layer=4;
                foam=root.gameObject.AddComponent<ParticleSystem>();
                foam.Stop(false,ParticleSystemStopBehavior.StopEmittingAndClear);
                var main=foam.main;
                main.playOnAwake=false;
                main.loop=true;
                main.simulationSpace=ParticleSystemSimulationSpace.World;
                main.maxParticles=80;
                var emission=foam.emission;
                emission.enabled=false;
                var shape=foam.shape;
                shape.enabled=false;
                var size=foam.sizeOverLifetime;
                size.enabled=true;
                size.size=new ParticleSystem.MinMaxCurve(1,AnimationCurve.EaseInOut(0,.42f,1,1));
                var gradient=new Gradient();
                gradient.SetKeys(new[] { new GradientColorKey(Color.white,0),new GradientColorKey(Color.white,1) },
                    new[] { new GradientAlphaKey(1,0),new GradientAlphaKey(.46f,.58f),new GradientAlphaKey(0,1) });
                var fade=foam.colorOverLifetime;
                fade.enabled=true;
                fade.color=new ParticleSystem.MinMaxGradient(gradient);
                var renderer=foam.GetComponent<ParticleSystemRenderer>();
                renderer.sharedMaterial=material;
                renderer.shadowCastingMode=ShadowCastingMode.Off;
                renderer.receiveShadows=false;
                renderer.reflectionProbeUsage=ReflectionProbeUsage.Off;
                renderer.lightProbeUsage=LightProbeUsage.Off;
                renderer.maxParticleSize=.012f;
            }

            internal void Clear()
            {
                foam.Clear(false);
                distance=drip=0;
            }

            private void Drop(Vector3 point,Vector3 velocity,float diameter,float lifetime,float alpha)
            {
                var particle=new ParticleSystem.EmitParams
                {
                    position=point,velocity=velocity,startSize=diameter,startLifetime=lifetime,
                    startColor=new Color(.78f,.93f,.94f,alpha)
                };
                foam.Emit(particle,1);
            }

            internal void Receipt(Transform sluice)
            {
                // One pulse from the starboard discharge runners. The actual
                // hold has already emptied. No separate dock payload exists.
                int n=RidgeEffects.Detail*3;
                for(int i=0;i<n;i++)
                {
                    float phase=i/(float)n;
                    var point=sluice.position+sluice.forward*(.36f*phase-.16f);
                    var speed=sluice.right*(2.6f+phase)+Vector3.down*(.9f+phase);
                    Drop(point,speed,.11f,.37f+.13f*phase,.78f);
                }
            }

            internal void Advance(float dt,Vector3 delta,Transform? mouth,bool digging,bool draining)
            {
                int level=RidgeEffects.Detail;
                if(level==0 || dt>1)
                {
                    if(foam.particleCount!=0) Clear();
                    return;
                }
                if(dt<=0) return;
                // Simulate pauses the emitter on return. Only the same game
                // clock as the hull can advance it, including a single step.
                if(foam.particleCount>0) foam.Simulate(dt,false,false,false);
                float travelled=delta.magnitude;
                float spacing=level==2 ? .20f : .39f;
                distance+=travelled;
                if(travelled>.0001f && distance>=spacing)
                {
                    bool reverse=Vector3.Dot(bow.forward,delta)<0;
                    var trailing=-delta.normalized*.35f;
                    for(int k=0;k<4 && distance>=spacing;k++)
                    {
                        distance-=spacing;
                        var back=-delta.normalized*distance+Vector3.up*.035f;
                        for(int j=-1;j<=1;j+=2)
                        {
                            var lateral=bow.right*j;
                            var source=reverse ? bow.position+lateral*.28f :
                                (j<0 ? port : starboard).position;
                            Drop(source+back,trailing+lateral*.54f,.35f,.83f,.46f);
                        }
                    }
                    distance%=spacing;
                }
                if(mouth==null || (!digging && !draining)) { drip=0; return; }
                drip+=dt;
                if(drip<(level==2 ? .075f : .14f)) return;
                drip=0;
                var point=mouth.position;
                if(digging)
                {
                    point.y=Water+.035f;
                    Drop(point+bow.right*.43f,bow.right*.35f,.30f,.37f,.53f);
                    Drop(point-bow.right*.43f,-bow.right*.35f,.30f,.37f,.53f);
                }
                else if(point.y>Water)
                {
                    float height=point.y-Water;
                    float life=Mathf.Sqrt(2*height/9.81f);
                    Drop(point,Vector3.down*(height/life),.10f,life,.68f);
                }
            }
        }
    }
}
