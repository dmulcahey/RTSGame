#nullable enable
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Crossing
{
    internal sealed partial class RidgeFleetView
    {
        // A short world-space disturbance belongs to a single visible hull.
        // RiverMirror omits layer 4. A retained public cube includes the
        // water itself, so hide any previous observer's spray on that layer.
        private sealed partial class Wake
        {
            private readonly Transform bow,port,starboard;
            private readonly ParticleSystem foam,spray;
            // Keep the existing simulation and its exact per-hull history.
            // Only the renderers are suspended for the six public faces.
            internal void Collect(RidgeField.ObserverLights observer)
            {
                observer.AddWake(foam.GetComponent<ParticleSystemRenderer>());
                observer.AddWake(spray.GetComponent<ParticleSystemRenderer>());
            }
            private readonly Renderer nearHull;
            private readonly float halfBeam,entryWidth,entrySetback,throwScale;
            private readonly Vector3 drift;
            private readonly bool cutter,splitBow,beachcomb,ferry;
            private uint random;
            private float distance,drip,fetch;

            private readonly RidgeLocalSettings settings;
            internal Wake(Transform hull,Material material,Hull kind,bool fs,RidgeScaleSnapshot scale,
                RidgeLocalSettings settings)
            {
                this.settings=settings;
                bow=Socket(hull,"Bow");
                port=Socket(hull,"WakeL");
                starboard=Socket(hull,"WakeR");
                // Measure from the existing waterline sockets. The tips are dry,
                // and Beachcomb's long projection belongs to the rake alone.
                halfBeam=Beam(kind,fs,scale)*.5f;
                cutter=kind==Hull.Cutter;
                ferry=kind==Hull.Ferry;
                beachcomb=fs && kind==Hull.Skimmer;
                splitBow=cutter && !fs;
                nearHull=hull.GetComponent<LODGroup>().GetLODs()[0].renderers[0];
                var wind=ValleySea.Bearing;
                drift=new Vector3(-wind.x,0,-wind.y)*.24f;
                // CU-N03 breaks twice, on the outer edge of each forefoot.
                // FS-N11 parts a much narrower crest around its single stem.
                (entrySetback,entryWidth,throwScale)=kind switch
                {
                    Hull.Cutter => fs ? (.93f,.52f,.54f) : (.96f,.95f,1f),
                    Hull.Skimmer => fs ? (3.65f,1.68f,.59f) : (.47f,1.93f,.69f),
                    // Pilgrim has a blunt end. The return under Blueway's
                    // curved horn recedes further before reaching full beam.
                    _ => fs ? (.28f,halfBeam-.15f,.61f) : (.54f,halfBeam-.20f,.68f)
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

            private ParticleSystem Emitter(Transform hull,Material material,bool airborne,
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
                if(airborne && (splitBow || beachcomb)) main.startSize3D=true;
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
                else if(beachcomb) renderer.renderMode=ParticleSystemRenderMode.VerticalBillboard;
                renderer.maxParticleSize=airborne ? (splitBow ? .114f : cutter ? .043f : beachcomb ? .204f : .024f) : .13f;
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

            private void Drop(ParticleSystem system,Vector3 point,Vector3 velocity,float diameter,float lifetime,float alpha,Vector3 filament=default,float ribbon=0,bool churn=false)
            {
                float spin=Scatter();
                bool plume=cutter && system==spray;
                bool wash=(cutter || ferry) && system==foam;
                bool strand=wash && filament.sqrMagnitude>.0001f;
                // Align the long axis of a horizontal billboard with the
                // outgoing arm of the wake. Heading stays in world space.
                float angle=strand ? Mathf.Atan2(filament.x,filament.z)*Mathf.Rad2Deg+6*spin-3
                                   : plume ? 62*spin-31 : 360*spin;
                var particle=new ParticleSystem.EmitParams
                {
                    position=point,velocity=velocity,startSize=diameter,startLifetime=lifetime,
                    rotation=angle,
                    // The cutter's overlapping sizes cannot identify which
                    // layer a particle belongs to. Zero red marks the wash,
                    // zero green marks spray. RidgeWhitewater restores tint.
                    // Quarter red identifies the wide split-bow spray.
                    startColor=new Color(wash ? 0 : plume && splitBow ? .25f : .88f,
                                         plume ? 0 : .96f,plume ? spin : strand ? 0 : 1,alpha)
                };
                // A broad, shallow sheet overlaps the adjacent wavelets.
                // Keep the vertical scale independent of the visible span.
                if(ribbon>0)
                {
                    // Upright, thin, overlapping veils. Only the loaded mouth
                    // asks for these. Ordinary wake spray stays round.
                    particle.startSize3D=new Vector3(diameter,ribbon,diameter);
                    particle.rotation=spin*12-6;
                    particle.startColor=new Color(.79f,.49f,spin,alpha);
                }
                else if(churn)
                {
                    particle.startColor=new Color(.31f,.49f,spin,alpha);
                }
                else if(plume && splitBow)
                {
                    particle.startSize3D=new Vector3(2.62f*diameter,.82f*diameter,diameter);
                    particle.rotation=spin*19-9.5f;
                }
                system.Emit(particle,1);
                // An explicit Emit can resume Shuriken after Simulate returns.
                // Latch every path here, including a receipt after Advance.
                system.Pause(false);
            }

            internal void Receipt(Transform sluice)
            {
                // One pulse from the starboard discharge runners. The actual
                // hold has already emptied. No separate dock payload exists.
                int n=settings[RidgeLocalSettings.EffectsDetail]*3;
                for(int i=0;i<n;i++)
                {
                    float phase=i/(float)n;
                    var point=sluice.position+sluice.forward*(.36f*phase-.16f);
                    var speed=sluice.right*(2.6f+phase)+Vector3.down*(.9f+phase);
                    Drop(spray,point,speed,.11f,.37f+.13f*phase,.78f);
                }
            }

            private void Break(Vector3 entry,Vector3 shoulder,Vector3 exit,Vector3 along,
                               Vector3 outboard,float speed,bool fine,float roll,float spacing)
            {
                // Pressure builds on one chine as the other unloads. The
                // split CU-N03 stem throws outward, FS-N11 hugs the hull.
                float push=speed*throwScale;
                float width=(fine ? 1 : 1.25f)*(.56f+.44f*push);
                // Maintain an overlapping footprint through the bow and
                // shoulder without increasing the particle count.
                if(cutter) width*=.94f+.49f*push;
                float lift=.81f+.19f*roll;
                var trail=drift-along*(.23f+.46f*Scatter());
                var burst=entry+outboard*(.10f+.1f*Scatter())+along*(.23f*Scatter()-.12f);
                var surge=outboard*(.60f+push*lift*(.49f+.81f*Scatter()));
                Drop(foam,burst,trail+surge,(.87f+.31f*Scatter())*width,cutter ? .88f : 1.16f,(.54f+.42f*push)*lift);
                // Feed the rolling sheet where the side flares, then pull
                // it away from the hull. The upper froth shears downwind.
                var bank=shoulder+along*(.61f*Scatter()-.30f)+outboard*(.16f*Scatter());
                float shoulderWidth=width*(splitBow ? 1+.42f*push*lift : 1);
                Drop(foam,bank,trail+outboard*(.29f+.47f*push),(.81f+.69f*Scatter())*shoulderWidth,
                     cutter ? 1.04f : 1.26f,(.74f-.15f*roll)*speed,
                     cutter && !splitBow ? exit-shoulder : default);
                // The V opens at different rates on either side. A tilted
                // bank of foam marks the outside edge of each rolling eddy.
                var turn=exit+outboard*(.65f*Scatter()+.28f*roll)+along*(.64f*Scatter()-.30f);
                var churn=outboard*(.52f+.84f*Scatter()+.36f*roll)+trail;
                // Keep Cutwater's outer filament coherent while the inner
                // fold breaks apart. Limit lateral scatter to prevent holes
                // developing between adjacent eddies at the end of a run.
                float crestWidth=(1.41f+1.08f*Scatter())*width;
                // Bias persistence towards the existing maximum at speed.
                // Extending the maximum left foam after the hull had settled.
                const float shortest=1.43f, longest=2.24f;
                float crestLife=Mathf.Lerp(shortest,longest,Scatter());
                float crestAlpha=.49f+.16f*roll;
                if(splitBow)
                {
                    churn=Vector3.Lerp(churn,drift+outboard*.91f-along*.83f,.74f);
                    crestLife=Mathf.Lerp(crestLife,longest,.64f*push);
                    crestAlpha+=.13f*push;
                }
                if(cutter || ferry)
                {
                    turn=Vector3.Lerp(turn,exit+outboard*.28f,.55f);
                    churn=Vector3.Lerp(churn,drift+outboard*.94f-along*.73f,.63f);
                    crestWidth=(ferry ? .85f : 1.2f)+crestWidth*.93f;
                }
                Drop(foam,turn,churn,crestWidth,crestLife,crestAlpha*speed,-along+outboard*.25f);
                if(ferry)
                {
                    // Long parallel pontoons displace water along their full
                    // wet sides. Keep a narrow pressure line at command range,
                    // even when the entry and trailing sockets trade places.
                    int cells=fine ? 6 : 4;
                    float phase=Mathf.Repeat(fetch*halfBeam/spacing*.38f,1f);
                    var axis=bow.forward;
                    var middle=shoulder+axis*Vector3.Dot((entry+exit)*.5f-shoulder,axis);
                    float length=Mathf.Abs(Vector3.Dot(entry-exit,axis))-.9f;
                    for(int n=0;n<cells;n++)
                    {
                        float t=(n+phase)/cells;
                        var contact=middle+axis*((t-.5f)*length)+outboard*(.025f+.07f*Scatter());
                        Drop(foam,contact,drift+outboard*(.28f+.43f*push)-along*.29f,
                             (fine ? 2.44f : 3.42f)+.46f*Scatter(),.32f,
                             (.34f+.27f*push+.06f*roll)*speed,axis);
                    }
                }
                if(!fine) return;

                // A second return current draws entrained air into the
                // hollow astern.
                var fold=exit-outboard*(.56f*Scatter())-along*(.31f*Scatter());
                var draw=drift-outboard*(.18f+.61f*Scatter())-along*(.46f+.66f*Scatter());
                float foldWidth=(.89f+1.18f*Scatter())*width;
                float foldLife=1.12f+Scatter()*.71f;
                Drop(foam,fold,draw,foldWidth,cutter ? foldLife*.72f : foldLife,
                     (.36f-.16f*roll)*speed,-along-outboard*.14f);
                var lip=Vector3.Lerp(entry,shoulder,.12f+.76f*Scatter())+outboard*(.12f+.19f*Scatter());
                if(cutter)
                {
                    // Interleave short-lived cells down the entire wetted
                    // section. Advance a fraction of one station each sample
                    // so neighbouring cells overlap in the moving hull frame.
                    // The two random long-lived tufts previously left holes.
                    const int stations=8;
                    float offset=Mathf.Repeat(fetch*halfBeam/spacing*.45f,1f);
                    for(int n=0;n<stations;n++)
                    {
                        float t=(n+offset)/stations;
                        var seam=t<.34f ? Vector3.Lerp(entry,shoulder,t/.34f)
                                        : Vector3.Lerp(shoulder,exit,(t-.34f)/.66f);
                        // The hull carries most of its beam aft of the shoulder.
                        float flare=t<.34f ? 1.6f*t*(1-t/.34f) : 1.9f*(t-.34f)*(1-t);
                        seam+=outboard*(flare+.17f+.10f*Scatter());
                        // Lay overlapping streaks along the local waterline.
                        // Round patches here made the contact look scalloped.
                        Vector3 tangent=t<.34f ? shoulder-entry : exit-shoulder;
                        Drop(foam,seam,trail+outboard*(.41f+.48f*push),
                             1.65f+.75f*push+.22f*Scatter(),.25f,(.32f+.37f*push+.09f*roll)*speed,tangent);
                    }
                }
                else if(!ferry)
                {
                    Drop(foam,lip,trail+outboard*(.38f+.51f*Scatter()),.29f+.53f*Scatter(),.68f+.34f*Scatter(),.88f*speed);
                    if(Scatter()<.79f)
                    {
                        var aft=Vector3.Lerp(shoulder,exit,.35f+.53f*Scatter())+outboard*(.28f+.44f*Scatter());
                        Drop(foam,aft,trail+outboard*(.27f+.58f*Scatter()),.48f+.64f*Scatter(),.97f,.63f*speed);
                    }
                }
                if(Scatter()>push+(cutter ? .46f : .22f)) return;
                for(int i=0;i<3;i++)
                {
                    float vertical=(1.2f+1.55f*Scatter())*push*lift;
                    if(cutter) vertical=.45f*speed+.79f*vertical;
                    if(splitBow && i==1) vertical+=.34f*push*lift;
                    var velocity=trail+drift+outboard*(.86f+1.68f*Scatter())+Vector3.up*vertical;
                    var p=i==0 ? burst : i==1 ? lip : turn;
                    float diameter=i==0 ? .17f+.19f*Scatter() : .051f+.084f*Scatter();
                    if(cutter)
                    {
                        // Let the rising sheet peel away from the shoulder,
                        // with the smallest fragments lifting off the stern.
                        if(i==1) p=Vector3.Lerp(bank,lip,.37f*Scatter())+outboard*.17f;
                        if(i==2) p=Vector3.Lerp(bank,turn,(splitBow ? .86f : .58f)*Scatter())+outboard*.28f;
                        diameter+=.20f*speed+(i==0 ? .29f : .71f)*push;
                        if(splitBow && i!=0)
                        {
                            diameter+=.58f*push*lift;
                            velocity+=Vector3.up*(.12f*push*lift);
                            if(i==1) p=Vector3.Lerp(entry,bank,.62f+.34f*Mathf.Sin(13*fetch))+outboard*.32f;
                            // Spread shoulder lift down the side in rolling
                            // groups rather than recurring point bursts.
                            p+=along*(roll*.39f+.63f*Mathf.Sin(3*fetch));
                            velocity-=along*(1.62f+.54f*roll);
                        }
                    }
                    Drop(spray,p,velocity,diameter,
                        .13f+.20f*vertical,.96f*speed);
                }
            }

            internal void Advance(float dt,Vector3 delta,Transform? mouth,bool digging,bool draining)
            {
                int level=settings[RidgeLocalSettings.EffectsDetail];
                if(level==0 || dt>1)
                {
                    if(distance!=0 || drip!=0 || fetch!=0 || foam.particleCount!=0 || spray.particleCount!=0) Clear();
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
                // Keep the standard ferry cadence at 2.2 m/s. At higher
                // configured speeds the long sides can ask for more than
                // 304 live cells. Spread at most three stations across a
                // coalesced report, retaining both pontoons at every station.
                int maxStations=ferry ? 3 : 10;
                if(ferry) spacing=Mathf.Max(spacing,travelled/Mathf.Min(14f*dt,maxStations));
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
                    int count=Mathf.Min(maxStations,(int)(distance/spacing));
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
                            Break(reverse ? rear : nose,side,reverse ? nose : rear,along,lateral,speed,fine,roll*j,spacing);
                        }
                    }
                }
                if(mouth==null || (!digging && !draining)) { drip=0; return; }
                drip+=dt;
                if(beachcomb && draining && !digging)
                {
                    // Gravity streams along the bowed screen lip, followed by
                    // short foam contacts at the lake. Use existing pause,
                    // observer, reset and quality gates and the same world pool.
                    if(drip<(fine ? .068f : .11f)) return;
                    drip=0;
                    int jets=fine ? 19 : 13;
                    for(int i=0;i<jets;i++)
                    {
                        float t=1.62f*((i+Scatter())/jets-.5f);
                        float energy=.42f+.58f*Scatter();
                        // Start just outside the actual forward crossbar, below its
                        // centre. Vertical billboard height is now in world metres.
                        var source=mouth.TransformPoint(2.01144f*t,.146f*t*t-.017f,.215f*t*t+.056f);
                        float y=source.y-Water;
                        if(y<=.008f) continue;
                        float length=y*(1.49f+.22f*energy);
                        float fall=Mathf.Sqrt(2*y/9.81f);
                        Vector3 speed=bow.forward*(.063f+.145f*Scatter())+bow.right*(.097f*(Scatter()-.5f));
                        // The wet profile starts on the front face. The shader
                        // animates breakup down the column in particle age.
                        // Keep the upper edge against the crossbar as the spray
                        // curve contracts. Lighter broken tips travel independently.
                        float life=Mathf.Min(.167f,.54f*fall);
                        var anchor=source-Vector3.up*(y*.45f);
                        var travel=delta/dt+Vector3.up*(.5f*9.81f*life)+bow.right*(Scatter()-.5f)*.156f;
                        Drop(spray,anchor,travel,.14f+.236f*energy,life,.4f+.3f*energy,ribbon:length);
                        var splash=source+speed*fall;
                        splash.y=Water+.046f+.019f*Scatter();
                        Drop(foam,splash,drift+speed+bow.forward*.21f,.45f+.36f*Scatter(),
                            .298f+.147f*energy,.44f+.21f*energy,churn:true);
                        if(fine && i%4==0)
                        {
                            // Low-angle foam needs real upward spray as well
                            // as a horizontal receiver patch.
                            Drop(spray,splash,speed+Vector3.up*(.68f+.58f*energy),
                                .016f+.041f*Scatter(),.159f,.45f);
                        }
                    }
                    return;
                }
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
