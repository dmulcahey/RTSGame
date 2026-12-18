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
            private readonly ParticleSystem foam,spray;
            private readonly Renderer nearHull;
            private readonly float halfBeam,entryWidth,entrySetback,throwScale;
            private uint random;
            private float distance,drip;

            internal Wake(Transform hull,Material material,Hull kind,bool fs)
            {
                bow=Socket(hull,"Bow");
                port=Socket(hull,"WakeL");
                starboard=Socket(hull,"WakeR");
                // Measure from the existing waterline sockets. The tips are dry,
                // and Beachcomb's long projection belongs to the rake alone.
                halfBeam=Beam(kind,fs)*.5f;
                nearHull=hull.GetComponent<LODGroup>().GetLODs()[0].renderers[0];
                // CU-N03 breaks twice, on the outer edge of each forefoot.
                // FS-N11 parts a much narrower crest around its single stem.
                (entrySetback,entryWidth,throwScale)=kind switch
                {
                    Hull.Cutter => fs ? (.93f,.52f,.54f) : (.96f,.95f,1f),
                    Hull.Skimmer => fs ? (3.65f,1.68f,.59f) : (.47f,1.93f,.69f),
                    _ => (.48f,halfBeam-.13f,.68f)
                };
                foam=Emitter(hull,material,false);
                spray=Emitter(hull,material,true);
            }

            private static ParticleSystem Emitter(Transform hull,Material material,bool airborne)
            {
                var root=Child(hull,airborne ? "Breaking spray" : "Slipstream");
                root.gameObject.layer=4;
                var system=root.gameObject.AddComponent<ParticleSystem>();
                system.Stop(false,ParticleSystemStopBehavior.StopEmittingAndClear);
                var main=system.main;
                main.playOnAwake=false;
                main.loop=true;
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
                distance=drip=0;
            }

            private float Scatter()
            {
                // Local sequence only. Clear forgets the previous occupant's trail.
                random=unchecked(1664525u*random+1013904223u);
                return (random>>8)*(1f/16777216f);
            }

            private static void Drop(ParticleSystem system,Vector3 point,Vector3 velocity,float diameter,float lifetime,float alpha)
            {
                var particle=new ParticleSystem.EmitParams
                {
                    position=point,velocity=velocity,startSize=diameter,startLifetime=lifetime,
                    startColor=new Color(.86f,.95f,1,alpha)
                };
                system.Emit(particle,1);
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
                               Vector3 outboard,float speed,bool fine)
            {
                // A dense base under the broken advancing lip. The shorter
                // white flecks spill over the foamy, slower blue-white wash.
                float push=speed*throwScale;
                float width=(fine ? 1 : 1.24f)*(.65f+.35f*push);
                var trail=-along*(.24f+.45f*Scatter());
                var burst=entry+outboard*(.14f*Scatter())+along*(.21f*Scatter()-.1f);
                var surge=outboard*(.58f+push*(.56f+.55f*Scatter()));
                Drop(foam,burst,trail+surge,.77f*width,.89f,.43f+.33f*push);
                // Each station also sheds a thin sheet where the hull widens.
                var bank=shoulder+along*(.48f*Scatter()-.24f)+outboard*(.19f*Scatter());
                Drop(foam,bank,trail+outboard*(.37f+.4f*push),(.57f+.47f*Scatter())*width,1.15f,.42f*speed);
                var turn=exit+outboard*(.56f*Scatter()-.21f)+along*(.38f*Scatter()-.16f);
                var churn=outboard*(.4f+.59f*Scatter())+trail;
                Drop(foam,turn,churn,(1.1f+.72f*Scatter())*width,1.54f+Scatter()*.73f,.38f*speed);
                if(!fine) return;

                // Scatter small high-contrast pockets inside and beyond the
                // broad plume. No continuous strip joins opposite propulsors.
                Drop(foam,turn-outboard*(.52f*Scatter()),churn*.54f,(.35f+.5f*Scatter())*width,
                    .62f+Scatter(),(.49f+.27f*Scatter())*speed);
                Drop(foam,bank+outboard*(.34f*Scatter()),trail+outboard*(.5f+.9f*Scatter()),
                    .14f+.38f*Scatter(),.59f+.57f*Scatter(),.61f*speed);
                // Keep a few breaks round the afterbody where the stern
                // tapers back inside the shoulder. Leave dark water between.
                if(Scatter()<.72f)
                {
                    var aft=Vector3.Lerp(shoulder,exit,.51f+.36f*Scatter())+outboard*(.54f*Scatter());
                    Drop(foam,aft,trail+outboard*(.37f+.46f*Scatter()),.24f+.53f*Scatter(),.80f,.37f*speed);
                }
                if(Scatter()>push+.22f) return;
                for(int i=0;i<3;i++)
                {
                    float height=(.8f+1.77f*Scatter())*push;
                    var velocity=trail+outboard*(.78f+1.32f*Scatter())+Vector3.up*height;
                    var p=i==0 ? burst : i==1 ? bank : turn;
                    Drop(spray,p,velocity,i==0 ? .12f+.13f*Scatter() : .033f+.086f*Scatter(),
                        .14f+.20f*height,.80f*speed);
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
                    var waist=Vector3.Lerp(front,stern,.34f);
                    float speed=Mathf.Clamp(travelled/dt/(RidgeStats.Speed(Hull.Cutter)*.001f),.16f,1);
                    // Sample the latest section of a coalesced update and
                    // bound emission during accelerated spectator play.
                    int count=Mathf.Min(10,(int)(distance/spacing));
                    distance%=spacing;
                    for(int k=count-1;k>=0;k--)
                    {
                        // SeaSwell is at most 57 mm in the open channel.
                        var back=-along*(distance+k*spacing)+Vector3.up*.063f;
                        for(int j=-1;j<=1;j+=2)
                        {
                            var lateral=bow.right*j;
                            var nose=front+lateral*entryWidth+back;
                            var rear=(j<0 ? port : starboard).position+back;
                            var side=waist+lateral*halfBeam+back;
                            Break(reverse ? rear : nose,side,reverse ? nose : rear,along,lateral,speed,fine);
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
