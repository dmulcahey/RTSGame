Shader "Crossing/RidgeWhitewater"
{
    Properties { _Waterline("Sea level", Float) = 0
                 _Detail("Valley wave slopes, turbulence and cells", 2D) = "gray" {} }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent+10" "RenderType"="Transparent" }
        Pass
        {
            Blend SrcAlpha OneMinusSrcAlpha
            Cull Off ZWrite Off ZTest LEqual
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Breaker
            #pragma fragment Aerate
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            float _Waterline;
            TEXTURE2D(_Detail); SAMPLER(sampler_Detail);

            struct Varying
            {
                float4 position : SV_POSITION;
                half4 tint : COLOR;
                float4 patchUV : TEXCOORD0;
                float2 water : TEXCOORD1;
                float2 clearance : TEXCOORD2;
            };

            // Shuriken supplies the current diameter and normalized age.
            // Keep the broad breakup in world metres and fine cells on the
            // moving sheet. No wall clock, camera history or vision buffer.
            Varying Breaker(float3 p : POSITION, half4 tint : COLOR, float4 uv : TEXCOORD0)
            {
                Varying o;
                float3 world=TransformObjectToWorld(p);
                o.position=TransformWorldToHClip(world);
                o.patchUV=float4(2*uv.xy-1,uv.zw);
                o.water=world.xz*.117;
                o.clearance=float2(world.y-_Waterline,-TransformWorldToView(world).z);
                o.tint=tint;
                return o;
            }

            half4 Aerate(Varying i) : SV_Target
            {
                float2 p=i.patchUV.xy;
                half sheet=smoothstep(.075h,.32h,i.patchUV.z);
                // RidgeWake.Drop reserves zero red/green for the cutter's
                // surface and airborne layers. Keep the other hulls unchanged.
                bool wash=i.tint.r<.01h;
                bool spray=i.tint.g<.01h;
                half3 tint=half3(wash ? .88h : i.tint.r,
                                 spray ? .96h : i.tint.g,i.tint.b);
                half life=saturate(i.patchUV.w);
                // The same mip-filtered map and folded coordinates as
                // ValleySpray. A short arc curls outward, separates into
                // white threads then leaves cool pockets of entrained air.
                half4 eddy=SAMPLE_TEXTURE2D(_Detail,sampler_Detail,i.water+p*.029);
                float2 bend=half2(eddy.g-.5h,.5h-eddy.r);
                float2 fold=i.water.yx*float2(2.13,-2.61)+p*.072+bend*.039;
                half4 cells=SAMPLE_TEXTURE2D(_Detail,sampler_Detail,fold+life*float2(.038,-.065));
                half mass=saturate(.53h+2.8h*(eddy.b-.5h)+2.1h*(cells.b-.5h));
                half froth=saturate(.74h*cells.a+.62h*eddy.a);
                // Beachcomb tags on owner's drain only. All default wakes
                // supply green .96 or 0. Blue carries the emitter's random phase.
                if(i.tint.g>.14h && i.tint.g<.78h)
                {
                    float seed=17.31*i.tint.b;
                    half edge=1-smoothstep(.61h,.995h,max(abs(p.x),abs(p.y)));
                    if(i.tint.r>.54h)
                    {
                        // Split thin films into broken transparent filaments.
                        // Continue down the strand as the gravity particle falls.
                        float u=p.x+.082*sin(4.2*p.y+seed)+.123*bend.x;
                        float v=p.y+life*3.4;
                        half4 streak=SAMPLE_TEXTURE2D(_Detail,sampler_Detail,
                            float2(u*.121+seed,v*.027+seed*.43));
                        // Keep a continuous weak film. Separate its fine highlights
                        // by seed rather than a repeating phase across every quad.
                        float lane=u*(.94+1.62*frac(seed*3.71))+.57*streak.g+seed;
                        lane+=.21*(cells.r-.5)+.12*sin(seed+v*2.1);
                        float3 rnd=frac((floor(lane)+seed)*float3(.1843,.3569,.7133));
                        rnd+=dot(rnd,rnd.yzx+19.19);
                        rnd=frac((rnd.xxy+rnd.yzz)*rnd.zyx);
                        float center=.23+.54*rnd.x+.054*p.y*(rnd.y-.5);
                        float thread=abs(frac(lane)-center);
                        float pixel=min(.19,.56*fwidth(lane));
                        float width=.026+.153*rnd.y;
                        half strandMask=1-smoothstep(.21*width-pixel,width+pixel,thread);
                        half broken=saturate(.14h+2.76h*(streak.b-.5h)+.67h*streak.a+.42h*rnd.z);
                        half glint=strandMask*broken*saturate(1.5h*rnd.x+.21h);
                        glint+=.57h*smoothstep(.43h,.88h,streak.a)*mass;
                        half film=saturate(.174h+.21h*mass+.8h*glint);
                        half3 cool=lerp(half3(.28,.48,.55),half3(.93,1,1.07),.27h+.73h*glint);
                        return half4(cool,i.tint.a*edge*film);
                    }
                    // Overlap short ragged ribbons on the lake. Fade coverage
                    // independently of the vertical fall to avoid a solid line.
                    half2 ripple=p+half2(bend.x,bend.y)*.32h;
                    half r=length(ripple);
                    half rings=1-smoothstep(.019h,.18h,abs(r-(.29h+.35h*life)));
                    half lace=saturate(.38h+2.4h*(cells.b-.5h)+.69h*eddy.a);
                    half coverage=(.17h+.56h*rings+.45h*mass)*lace;
                    return half4(lerp(half3(.19,.39,.46),half3(.96,1,1),lace),
                                 i.tint.a*edge*coverage);
                }
                if(spray)
                {
                    // Vary the lean and spread of each ballistic sheet.
                    // Break the lace into irregular points of light rather
                    // than drawing a column of equally spaced droplets.
                    float seed=i.tint.b*31.73;
                    float h=p.y*.5+.5;
                    float2 sprayUV=float2(p.x+.42*p.y*sin(seed)+.17*p.y*p.y,h);
                    // Warp the moving sheet by slope. The unwarped alpha
                    // network makes false crossing jets from a low eye.
                    float2 uv=sprayUV*float2(.128,.181)+float2(seed,-life*.039)+bend*.037;
                    half4 laceMap=SAMPLE_TEXTURE2D(_Detail,sampler_Detail,uv);
                    float2 grain=sprayUV*float2(11,19)+float2(seed,-life*3);
                    float3 jitter=frac(float3(floor(grain).xyx+seed)*float3(.1031,.1030,.0973));
                    jitter+=dot(jitter,jitter.yzx+33.33);
                    float3 rnd=frac((jitter.xxy+jitter.yzz)*jitter.zyx);
                    float2 delta=frac(grain)-.14-.72*rnd.xy;
                    half pixel=clamp(fwidth(grain.x)*.44,.06,.38);
                    half radius=.052h+.112h*rnd.z;
                    half fleck=(1-smoothstep(radius-pixel,radius+pixel,length(delta)))
                                *saturate(1.45h*rnd.z-.19h);
                    half profile=1-smoothstep(.26h,.94h,abs(sprayUV.x)+.25h*abs(p.y));
                    half feather=1-smoothstep(.52h,.99h,max(abs(p.x),abs(p.y)));
                    if(i.tint.r<.5h)
                    {
                        // Opaque hulls are in the depth copy. The transparent
                        // river writes depth later, so fade towards its crest
                        // separately before the depth test clips the sheet.
                        float2 screen=GetNormalizedScreenSpaceUV(i.position);
                        float hull=LinearEyeDepth(SampleSceneDepth(screen),_ZBufferParams);
                        feather*=smoothstep(.0,.36,hull-i.clearance.y);
                        feather*=smoothstep(.035,.24,i.clearance.x);
                        feather*=1-smoothstep(.18h,.91h,dot(p,p));
                    }
                    half plume=saturate(.43h+2.6h*(laceMap.b-.5h)+1.6h*(laceMap.r-.5h));
                    half strand=saturate(.47h*plume+.21h*mass+.38h*laceMap.a+.26h*fleck);
                    half veil=strand*profile*(1-smoothstep(.28h,.78h,h));
                    half tips=fleck*(.42h+.74h*strand);
                    return half4(half3(.87h,.96h,1.04h)+.31h*fleck,
                                 i.tint.a*feather*saturate(.69h*veil+tips));
                }
                if(wash && i.tint.b<.01h)
                {
                    // Horizontal stern quads have their Y axis along the
                    // outgoing flow. Overlap thin, slightly wandering veins
                    // without the round radial envelope of a contact patch.
                    half lateral=abs(p.x+.19h*bend.x+.055h*(mass-.5h));
                    half taper=1-smoothstep(.48h,.995h,abs(p.y));
                    half spine=1-smoothstep(.024h,.19h,lateral);
                    half edgeFoam=1-smoothstep(.12h,.51h,lateral);
                    half strands=saturate(.20h+.44h*mass+.65h*froth);
                    half opacity=spine*(.34h+.49h*strands)+edgeFoam*strands*strands*.69h;
                    return half4(lerp(half3(.29h,.57h,.70h),half3(.94h,.98h,1),strands),
                                 saturate(i.tint.a*taper*opacity));
                }
                // Lift small, ragged bubbles over a softer bed of entrained
                // air. Sample on two moving scales so cellular edges do not
                // coincide from one patch of the waterline to the next.
                half lace=0;
                if(wash)
                {
                    float2 swirl=i.water.yx*float2(3.17,-3.81)+bend*.044+p*.146;
                    half4 bubbles=SAMPLE_TEXTURE2D(_Detail,sampler_Detail,swirl+life*.036);
                    half air=saturate(.51h+2.1h*(bubbles.b-.5h)+1.46h*(bubbles.g-.5h));
                    froth=saturate(.18h*froth+.48h*air+.69h*bubbles.a);
                    lace=saturate(.46h*air+.35h*mass+.76h*bubbles.a);
                }
                half2 q=p+bend*.32h;
                q.y+=sheet*(.36h*(q.x*q.x-.44h)+.31h*(mass-.5h));
                // Anchor the feather to the actual quad as well as the
                // warped crest so an extreme slope cannot expose a seam.
                half rim=max(abs(p.x),abs(p.y));
                half envelope=1-smoothstep(.65h,.995h,rim);
                half edge=clamp(.42h*max(fwidth(p.x),fwidth(p.y)),.04h,.41h);
                half span=dot(q,q);
                half ridge=saturate(1-abs(q.y+.07h)*2.2h);
                half wet=.5h*mass+.43h*froth+.31h*ridge-.43h*span-.25h*life;
                half film=smoothstep(.17h-edge,.52h+edge,wet);
                half lip=smoothstep(.39h-edge,.64h+edge,wet+.31h*froth);
                half drop=1-smoothstep(.18h-edge,.5h+edge,span+.21h*(cells.b-.5h));
                if(wash)
                {
                    // A young crest has a narrow continuous aerated core.
                    // Retain dark troughs between the older detached eddies.
                    half pressure=(1-life)*(1-smoothstep(.05h,1.05h,span));
                    film=max(film,pressure*(.44h+.56h*lace));
                    lip=max(lip,pressure*lace);
                    sheet=1;
                }
                half alpha=lerp(drop,film*.39h+lip*.81h,sheet);
                half3 pigment=lerp(half3(.23h,.53h,.64h),tint,lip);
                half glint=saturate(1.35h*froth+.56h*mass-.31h);
                pigment=lerp(tint,pigment*(.75h+.43h*glint),sheet);
                return half4(pigment,saturate(i.tint.a*alpha*envelope));
            }
            ENDHLSL
        }
    }
}
