#nullable enable
using System.Collections.Generic;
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
            private readonly ParticleSystem foam,spray;
            private readonly Renderer nearHull;
            private readonly float halfBeam,entryWidth,entrySetback,throwScale;
            private readonly Vector3 drift;
            private uint random;
            private float distance,drip,fetch;

            internal Wake(Transform hull,Material material,Hull kind,bool fs)
            {
                bow=Socket(hull,"Bow");
                port=Socket(hull,"WakeL");
                starboard=Socket(hull,"WakeR");
                // Measure from the existing waterline sockets. The tips are dry,
                // and Beachcomb's long projection belongs to the rake alone.
                halfBeam=Beam(kind,fs)*.5f;
                nearHull=hull.GetComponent<LODGroup>().GetLODs()[0].renderers[0];
                var wind=ValleySea.Bearing;
                drift=new Vector3(-wind.x,0,-wind.y)*.24f;
                // CU-N03 breaks twice, on the outer edge of each forefoot.
                // FS-N11 parts a much narrower crest around its single stem.
                (entrySetback,entryWidth,throwScale)=kind switch
                {
                    Hull.Cutter => fs ? (.93f,.52f,.54f) : (.96f,.95f,1f),
                    Hull.Skimmer => fs ? (3.65f,1.68f,.59f) : (.47f,1.93f,.69f),
                    _ => (.48f,halfBeam-.13f,.68f)
                };
                // Pack actual size and age into TEXCOORD0.zw, as for the
                // native impulse streams. Set once while assembling the pool.
                var streams=new List<ParticleSystemVertexStream>
                {
                    ParticleSystemVertexStream.Position, ParticleSystemVertexStream.Color,
                    ParticleSystemVertexStream.UV, ParticleSystemVertexStream.SizeX,
                    ParticleSystemVertexStream.AgePercent
                };
                foam=Emitter(hull,material,false,streams);
                spray=Emitter(hull,material,true,streams);
            }

            private static ParticleSystem Emitter(Transform hull,Material material,bool airborne,
                                                  List<ParticleSystemVertexStream> streams)
            {
                var root=Child(hull,airborne ? "Breaking spray" : "Slipstream");
                root.gameObject.layer=4;
                var system=root.gameObject.AddComponent<ParticleSystem>();
                system.Stop(false,ParticleSystemStopBehavior.StopEmittingAndClear);
                var main=system.main;
                main.playOnAwake=false;
                main.loop=true;
                // Never catch up from wall time on a camera or LOD change.
                main.cullingMode=ParticleSystemCullingMode.AlwaysSimulate;
                main.simulationSpace=ParticleSystemSimulationSpace.World;
                main.maxParticles=airborne ? 88 : 304;
                if(airborne) main.gravityModifier=1;
                var emission=system.emission;
                emission.enabled=false;
                var shape=system.shape;
                shape.enabled=false;
                var size=system.sizeOverLifetime;
                size.enabled=true;
                size.size=new ParticleSystem.MinMaxCurve(1,AnimationCurve.EaseInOut(0,airborne ? 1 : .58f,1,airborne ? .4f : 1));
                var gradient=new Gradient();
                gradient.SetKeys(new[] { new GradientColorKey(Color.white,0),new GradientColorKey(Color.white,1) },
                    new[] { new GradientAlphaKey(1,0),new GradientAlphaKey(.55f,.53f),new GradientAlphaKey(0,1) });
                var fade=system.colorOverLifetime;
                fade.enabled=true;
                fade.color=new ParticleSystem.MinMaxGradient(gradient);
                var renderer=system.GetComponent<ParticleSystemRenderer>();
                renderer.sharedMaterial=material;
                renderer.SetActiveVertexStreams(streams);
                renderer.shadowCastingMode=ShadowCastingMode.Off;
                renderer.receiveShadows=false;
                renderer.reflectionProbeUsage=ReflectionProbeUsage.Off;
                renderer.lightProbeUsage=LightProbeUsage.Off;
                // Keep the wash on the sea plane. The separate fine spray
                // can cross a crest and fall behind it at a grazing angle.
                if(!airborne) renderer.renderMode=ParticleSystemRenderMode.HorizontalBillboard;
                renderer.maxParticleSize=airborne ? .024f : .13f;
                return system;
            }

            internal void Clear()
            {
                foam.Clear(false);
                spray.Clear(false);
                random=0;
                distance=drip=fetch=0;
            }

            private float Scatter()
            {
                // Local sequence only. Clear forgets the previous occupant's trail.
                random=unchecked(1664525u*random+1013904223u);
                return (random>>8)*(1f/16777216f);
            }

            private void Drop(ParticleSystem system,Vector3 point,Vector3 velocity,float diameter,float lifetime,float alpha)
            {
                var particle=new ParticleSystem.EmitParams
                {
                    position=point,velocity=velocity,startSize=diameter,startLifetime=lifetime,
                    rotation=360*Scatter(),
                    startColor=new Color(.88f,.96f,1,alpha)
                };
                system.Emit(particle,1);
                // An explicit Emit can resume Shuriken after Simulate returns.
                // Latch every path here, including a receipt after Advance.
                system.Pause(false);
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
                    Drop(spray,point,speed,.11f,.37f+.13f*phase,.78f);
                }
            }

            private void Break(Vector3 entry,Vector3 shoulder,Vector3 exit,Vector3 along,
                               Vector3 outboard,float speed,bool fine,float roll)
            {
                // Pressure builds on one chine as the other unloads. The
                // split CU-N03 stem throws outward, FS-N11 hugs the hull.
                float push=speed*throwScale;
                float width=(fine ? 1 : 1.25f)*(.56f+.44f*push);
                float lift=.81f+.19f*roll;
                var trail=drift-along*(.23f+.46f*Scatter());
                var burst=entry+outboard*(.10f+.1f*Scatter())+along*(.23f*Scatter()-.12f);
                var surge=outboard*(.60f+push*lift*(.49f+.81f*Scatter()));
                Drop(foam,burst,trail+surge,(.87f+.31f*Scatter())*width,1.16f,(.54f+.42f*push)*lift);
                // Feed the rolling sheet where the side flares, then pull
                // it away from the hull. The upper froth shears downwind.
                var bank=shoulder+along*(.61f*Scatter()-.30f)+outboard*(.16f*Scatter());
                Drop(foam,bank,trail+outboard*(.29f+.47f*push),(.81f+.69f*Scatter())*width,
                     1.26f,(.74f-.15f*roll)*speed);
                // The V opens at different rates on either side. A tilted
                // bank of foam marks the outside edge of each rolling eddy.
                var turn=exit+outboard*(.65f*Scatter()+.28f*roll)+along*(.64f*Scatter()-.30f);
                var churn=outboard*(.52f+.84f*Scatter()+.36f*roll)+trail;
                Drop(foam,turn,churn,(1.41f+1.08f*Scatter())*width,1.43f+Scatter()*.81f,
                     (.49f+.16f*roll)*speed);
                if(!fine) return;

                // A second return current draws entrained air into the
                // hollow astern.
                var fold=exit-outboard*(.56f*Scatter())-along*(.31f*Scatter());
                var draw=drift-outboard*(.18f+.61f*Scatter())-along*(.46f+.66f*Scatter());
                Drop(foam,fold,draw,(.89f+1.18f*Scatter())*width,1.12f+Scatter()*.71f,
                     (.36f-.16f*roll)*speed);
                var lip=Vector3.Lerp(entry,shoulder,.12f+.76f*Scatter())+outboard*(.12f+.19f*Scatter());
                Drop(foam,lip,trail+outboard*(.38f+.51f*Scatter()),.29f+.53f*Scatter(),.68f+.34f*Scatter(),.88f*speed);
                // Keep a few breaks round the afterbody where the stern
                // tapers back inside the shoulder. Leave dark water between.
                if(Scatter()<.79f)
                {
                    var aft=Vector3.Lerp(shoulder,exit,.35f+.53f*Scatter())+outboard*(.28f+.44f*Scatter());
                    Drop(foam,aft,trail+outboard*(.27f+.58f*Scatter()),.48f+.64f*Scatter(),.97f,.63f*speed);
                }
                if(Scatter()>push+.22f) return;
                for(int i=0;i<3;i++)
                {
                    float vertical=(1.2f+1.55f*Scatter())*push*lift;
                    var velocity=trail+drift+outboard*(.86f+1.68f*Scatter())+Vector3.up*vertical;
                    var p=i==0 ? burst : i==1 ? lip : turn;
                    Drop(spray,p,velocity,i==0 ? .17f+.19f*Scatter() : .051f+.084f*Scatter(),
                        .13f+.20f*vertical,.96f*speed);
                }
            }

            internal void Advance(float dt,Vector3 delta,Transform? mouth,bool digging,bool draining)
            {
                int level=RidgeEffects.Detail;
                if(level==0 || dt>1)
                {
                    if(distance!=0 || drip!=0 || foam.particleCount!=0 || spray.particleCount!=0) Clear();
                    return;
                }
                if(dt<=0) return;
                // Simulate pauses the emitter on return. Only the same game
                // clock as the hull can advance it, including a single step.
                if(foam.particleCount>0) foam.Simulate(dt,false,false,false);
                if(spray.particleCount>0) spray.Simulate(dt,false,false,false);
                float travelled=delta.magnitude;
                if(travelled>halfBeam*2) { Clear(); return; }
                // Defer extra flecks to the existing close hull LOD. This
                // affects detail only. Hidden contacts are cleared by Hide.
                bool fine=level==2 && nearHull.isVisible;
                float spacing=fine ? .18f : .32f;
                distance+=travelled;
                if(travelled>.0001f && distance>=spacing)
                {
                    bool reverse=Vector3.Dot(bow.forward,delta)<0;
                    var along=delta/travelled;
                    var front=bow.position-bow.forward*entrySetback;
                    var stern=(port.position+starboard.position)*.5f;
                    var waist=Vector3.Lerp(front,stern,reverse ? .58f : .34f);
                    float speed=Mathf.Clamp(travelled/dt/(RidgeStats.Speed(Hull.Cutter)*.001f),.16f,1);
                    // Sample the latest section of a coalesced update and
                    // bound emission during accelerated spectator play.
                    int count=Mathf.Min(10,(int)(distance/spacing));
                    distance%=spacing;
                    for(int k=count-1;k>=0;k--)
                    {
                        // SeaSwell is at most 57 mm in the open channel.
                        var back=-along*(distance+k*spacing)+Vector3.up*.063f;
                        // Phase follows metres travelled. Both frequencies
                        // join exactly when wrapped and freeze under pause.
                        fetch=Mathf.Repeat(fetch+spacing/halfBeam,Mathf.PI*2);
                        float roll=.67f*Mathf.Sin(4*fetch)+.33f*Mathf.Sin(7*fetch);
                        for(int j=-1;j<=1;j+=2)
                        {
                            var lateral=bow.right*j;
                            var nose=front+lateral*entryWidth+back;
                            var rear=(j<0 ? port : starboard).position+back;
                            var side=waist+lateral*halfBeam+back;
                            Break(reverse ? rear : nose,side,reverse ? nose : rear,along,lateral,speed,fine,roll*j);
                        }
                    }
                }
                if(mouth==null || (!digging && !draining)) { drip=0; return; }
                drip+=dt;
                if(drip<(level==2 ? .075f : .14f)) return;
                drip=0;
                var point=mouth.position;
                if(digging)
                {
                    point.y=Water+.063f;
                    Drop(foam,point+bow.right*.43f,bow.right*.35f,.30f,.37f,.53f);
                    Drop(foam,point-bow.right*.43f,-bow.right*.35f,.30f,.37f,.53f);
                }
                else if(point.y>Water)
                {
                    float height=point.y-Water;
                    float life=Mathf.Sqrt(2*height/9.81f);
                    Drop(spray,point,Vector3.zero,.10f,life,.68f);
                }
            }
        }
    }
}
