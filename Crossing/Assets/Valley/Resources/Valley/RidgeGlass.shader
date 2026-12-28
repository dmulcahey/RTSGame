Shader "Crossing/RidgeGlass"
{
    Properties
    {
        [MainColor] _BaseColor("Laminate tint and density", Color) = (.23,.42,.65,.13)
        _EdgeColor("Grazing tint", Color) = (.09,.32,.84,1)
        _Smoothness("Polish", Range(0,1)) = .91
        _LightGuide("Backlit cobalt insert", Range(0,2)) = 1
        [ToggleUI] _CourtLaminate("Arcade laminated sheets", Float) = 0
        [ToggleUI] _LiftLaminate("Cobalt shaft and illuminated car", Float) = 0
        [NoScaleOffset] _LaminateDetail("Rolled slopes and inclusions", 2D) = "gray" {}
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Transparent" "Queue"="Transparent" }
        Pass
        {
            Name "Pane"
            Tags { "LightMode"="UniversalForwardOnly" }
            // The arcade's single curved insert has a visible underside.
            // Ordinary windows contribute only their outward face below.
            // Leave occupant and sill depth intact for later mist.
            Cull Off ZTest LEqual ZWrite Off
            Blend One OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vertex
            #pragma fragment Fragment
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_ATLAS
            #define _SURFACE_TYPE_TRANSPARENT 1
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Atmosphere.hlsl"
            #include "RidgeReflections.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseColor, _EdgeColor;
                float _Smoothness, _LightGuide, _CourtLaminate, _LiftLaminate;
            CBUFFER_END
            TEXTURE2D(_LaminateDetail);
            SAMPLER(sampler_LaminateDetail);

            struct Input
            {
                float3 position : POSITION;
                float3 normal : NORMAL;
                half4 coating : COLOR;
                float4 edges : TEXCOORD0;
            };
            struct Varying
            {
                float4 clip : SV_POSITION;
                float3 world : TEXCOORD0;
                half3 normal : TEXCOORD1;
                half4 coating : TEXCOORD2;
                float4 edges : TEXCOORD3;
            };

            Varying Vertex(Input i)
            {
                Varying o;
                o.world = TransformObjectToWorld(i.position);
                o.clip = TransformWorldToHClip(o.world);
                o.normal = TransformObjectToWorldNormal(i.normal);
                o.coating = i.coating;
                o.edges = i.edges;
                // The clear car panes run from the brass rail to the ring
                // diffuser. Read the real pane ends after cabin height fitting.
                if (_LiftLaminate > .5 && i.coating.r > .99)
                {
                    float bottom = GetCameraRelativePositionWS(unity_RendererBounds_Min.xyz).y;
                    float top = GetCameraRelativePositionWS(unity_RendererBounds_Max.xyz).y;
                    o.edges.yw = max(0,float2(o.world.y-bottom,top-o.world.y));
                }
                // Each original stock display is a single vertical quad
                // with blank UV0. Recover its distances from the actual
                // renderer, even on the opposing bank. Leave curved tile
                // and door measurements from the master untouched.
                if (_CourtLaminate > .5 && dot(i.edges,i.edges) < 1e-6)
                {
                    float3 lo = GetCameraRelativePositionWS(unity_RendererBounds_Min.xyz);
                    float3 hi = GetCameraRelativePositionWS(unity_RendererBounds_Max.xyz);
                    float3 p = o.world - .5*(hi + lo);
                    float3 size = .5*(hi - lo);
                    float2 axis = float2(o.normal.z,-o.normal.x);
                    float2 radius = float2(dot(abs(axis),size.xz),size.y);
                    float2 local = float2(dot(axis,p.xz),p.y);
                    o.edges = max(0,float4(radius+local,radius-local));
                }
                return o;
            }

            // An oblique projection in the sheet's own metres keeps the
            // roll registered when the arcade turns. The imported detail
            // is linear, mip-filtered slope (RG) and grain (B).
            float2 SheetPoint(float3 p)
            {
                return float2(p.x + .47*p.z, p.y + .83*p.z);
            }

            half4 Fragment(Varying i, FRONT_FACE_TYPE facing : FRONT_FACE_SEMANTIC) : SV_Target
            {
                float side = IS_FRONT_VFACE(facing, 1.0, -1.0);
                // Only the authored blue light guide carries alpha 255.
                // A white default colour on an ordinary pane stays neutral.
                float blue = saturate(2 * (i.coating.b - i.coating.g));
                float insert = step(.99,i.coating.a) * step(.85,blue);
                float2 uv = GetNormalizedScreenSpaceUV(i.clip);
                float3 n = side * normalize(i.normal);
                float3 v = GetWorldSpaceNormalizeViewDir(i.world);
                float3 dx = ddx(n), dy = ddy(n);

                // The new arcade supplies opposing distances in local metres.
                // A narrow gasket and a feathered light return follow the real
                // bevels. Sheets with unassigned UVs have no synthetic seams.
                const float seal = .014;
                float2 span = i.edges.xy + i.edges.zw;
                float2 dist = min(i.edges.xy,i.edges.zw);
                float2 pixel = max(.002,fwidth(i.edges.xy));
                float2 marked = step(.04,span);
                float2 rim = marked * saturate(.5 + (seal-dist)/pixel) * saturate(2*seal/pixel);
                float gasket = max(rim.x,rim.y);
                float2 lip = marked * exp2(-dist*17) * saturate(.15/pixel);
                float lightReturn = max(lip.x,lip.y);

                // Eight millimetres of polished return beside the seal.
                // Resolve the world-space surface gradient as in Shader Graph
                // Normal From Height. It averages down with pixel footprint.
                float height = .008*smoothstep(seal,seal+.022,min(dist.x,dist.y));
                if (_LiftLaminate > .5)
                {
                    // The vertical joint is the only scored edge on the
                    // shaft. A missing horizontal pair must not mask it.
                    float cut = lerp(dist.y,dist.x,marked.x);
                    float crown = 1-saturate(2*cut/max(.04,dot(span,marked)));
                    height = .006*smoothstep(seal,seal+.024,cut) - .005*Sq(crown);
                }
                if (_CourtLaminate > .5)
                {
                    // A restrained crown between real pressure frames.
                    // Cap deflection at 4 mm on the widest shop windows.
                    float2 bow = 1-Sq(1-saturate(2*dist/max(.04,span)));
                    height += bow.x*bow.y*min(.004,.005*min(span.x,span.y));
                }
                float3 sx = ddx(i.world), sy = ddy(i.world);
                float area = dot(n,cross(sx,sy));
                float3 slope = cross(ddx(height)*sy - ddy(height)*sx,n);
                float3 grain = .5;
                float3 guide = 0;
                UNITY_BRANCH if (_CourtLaminate > .5)
                {
                    float3 sheet = TransformWorldToObject(i.world);
                    // CU-W01. Keep the shop windows on their original roll.
                    // On the cobalt return, resolve finer ripples along the
                    // underside and up the bend. They turn the reflection
                    // normal only. The light guide carries no printed grain.
                    float2 q = SheetPoint(sheet)*.21;
                    if (insert > .5) q = (sheet.xz + sheet.y*float2(.36,.80))*1.35;
                    grain = SAMPLE_TEXTURE2D_GRAD(_LaminateDetail,sampler_LaminateDetail,q,ddx(q),ddy(q)).rgb;
                    float2 tilt = (grain.rg-.5)*lerp(.032,.168,insert);
                    float3 roll = float3(tilt,dot(tilt,float2(.47,.83)));
                    if (insert > .5) roll = float3(tilt.x,dot(tilt,float2(.36,.80)),tilt.y);
                    float3 warp = TransformObjectToWorldNormal(roll,false);
                    n = normalize(n + warp - n*dot(warp,n));
                }
                // Finish the screen derivatives before rejecting back faces.
                UNITY_BRANCH if (side < 0 && insert < .5) return 0;
                n = normalize(n - slope * (sign(area)/max(abs(area),1e-9)));
                float3 ray = reflect(-v, n);
                float edge = 1 - saturate(dot(n,v));
                float polish = 1 - _Smoothness;
                float rough = sqrt(saturate(polish*polish + min(.09,.15*(dot(dx,dx)+dot(dy,dy)))));

                // The neutral architectural sheets have white vertex paint.
                // Preserve the authored CU-U06 cobalt shell and CU-W01 lift
                // laminate across LODs. Only the inset has an internal light.
                float deep = saturate(1 - i.coating.r);
                float3 tint = lerp(_BaseColor.rgb, i.coating.rgb, deep);
                tint = lerp(tint, _EdgeColor.rgb, edge*edge);
                float density = saturate(_BaseColor.a + .085*deep + .15*blue + .32*insert + .23*edge*edge);

                // Use URP's shadowed dielectric specular term. A black diffuse
                // lobe leaves transmission to the actual scene behind the pane.
                BRDFData finish = InitializeBRDFData(0, 0, 0, 1-rough, 1, false, false);
                float4 coord = TransformWorldToShadowCoord(i.world, true);
                Light sun = GetMainLight(coord, true, true);
                sun.color *= RidgeSunWindow(i.world,sun.direction);
                sun.shadowAttenuation = lerp(sun.shadowAttenuation, 1, GetMainLightShadowFade(i.world));
                float3 glint = LightingPhysicallyBased(finish, sun, n, v, true, false);
                #if defined(_ADDITIONAL_LIGHTS)
                    InputData inputData = (InputData)0;
                    inputData.positionWS = i.world;
                    inputData.normalizedScreenSpaceUV = uv;
                    uint count = GetAdditionalLightsCount();
                    LIGHT_LOOP_BEGIN(count)
                        Light lamp = GetAdditionalLight(lightIndex, i.world, half4(1,1,1,1), true);
                        glint += LightingPhysicallyBased(finish, lamp, n, v, true, false);
                    LIGHT_LOOP_END
                #endif
                // Keep real lamp colour, falloff and shadows, but soften
                // the point-source hotspot on the two overlapping sheets.
                float peak = Luminance(glint);
                glint *= rcp(1 + (_CourtLaminate > .5 ? 1.65*peak : .32*max(0,peak-1)));

                float3 sky = Dusk(ray, 7*rough*(1.7-.7*rough));
                float3 env = RidgeReflection(ray, i.world, uv, rough, sky);
                // The one-shot probes precede weather changes. Respond to
                // the live key while leaving the lit interior untouched.
                float key = saturate(Luminance(sun.color));
                float3 fill = RidgeSkyFill(i.world,n)*max(0, SampleSH(n)) + .17*sun.color*saturate(dot(n,sun.direction))*sun.shadowAttenuation;
                float reflected = lerp(finish.specular.r, 1, Pow4(edge)*edge);
                if (_LiftLaminate > .5)
                {
                    // A curved second interface returns the sky in narrow
                    // vertical strips. Preserve a view through both layers.
                    float shaft = marked.x;
                    float rimReturn = smoothstep(.04,.62,edge);
                    // The passenger looks through both the moving door
                    // and a fixed screen. Keep the cobalt return at the
                    // folds and reveal the warm cabin in the flatter centre.
                    float band = exp2(-dist.x*37) * saturate(.085/pixel.x);
                    float bevel = max(rimReturn,band);
                    reflected += (1-reflected) * lerp(.035,.049+.224*rimReturn,shaft);
                    density = lerp(.14+.15*edge,.225+.43*bevel,shaft);
                    env *= lerp(float3(1,1,1),float3(.37,.65,1.19),shaft);
                    tint = lerp(tint,float3(.009,.094,.68),shaft*(.53+.21*bevel));
                    guide = shaft * (float3(.002,.012,.053)*(1+1.35*bevel) + float3(.024,.18,.63)*band);
                    // Light enters the car sheet through the warm ceiling
                    // diffuser and picks up a softer return off the handrail.
                    float spill = exp2(-7*i.edges.w) + .24*exp2(-11*i.edges.y);
                    float core = exp2(-abs(.032-i.edges.w)*48)*saturate(.085/pixel.y);
                    guide += (1-shaft)*float3(1,.46,.112)*(.29*spill+1.35*core);
                }
                if (_CourtLaminate > .5)
                {
                    // Single internal return. Cross the front face twice,
                    // losing light in the tint. Reuse the filtered probe.
                    density = saturate(density + lightReturn*.11 + .036*(grain.b-.5));
                    // The cobalt panel is backed by a dark liner. Give the
                    // clear vestibule a second, cooler dielectric return.
                    // Show the liner through the face. Only the clamped
                    // margin and the grazing return approach full density.
                    density = lerp(density, .62+.21*lightReturn+.10*edge, insert);
                    reflected += reflected * Sq(1-reflected) * (1-density);
                    // Two clear sheets overlap at the stocked bays. Keep
                    // the oblique return without veiling them head on.
                    float clearReturn = lerp(.018,.077,smoothstep(.17,.75,edge));
                    reflected += (1-reflected)*lerp(clearReturn,.088,insert);
                    fill *= 1-.86*insert;
                }
                UNITY_BRANCH if (_CourtLaminate > .5 && insert > .5)
                {
                    // CU-W01. Resolve highlights on the rolled face against
                    // the wider reflection from the smooth side of the panel.
                    // Both rays sample the actual district. A flat field has
                    // no contrast and the guide carries no texture.
                    float3 backRay = reflect(-v,normalize(i.normal));
                    float blur = min(1,rough+.16);
                    float3 broad = Dusk(backRay,7*blur*(1.7-.7*blur));
                    broad = RidgeReflection(backRay,i.world,uv,blur,broad);
                    float incident = Luminance(env);
                    float detail = max(0,incident-Luminance(broad));
                    float highlight = smoothstep(.035,.36,detail/(.035+incident));
                    float resolved = saturate(.055/max(pixel.x,pixel.y));
                    float gain = highlight * resolved * (1-lightReturn) * incident/(.046+incident);
                    env *= float3(.36,.83,1);
                    env += float3(.044,.24,.88) * gain/max(.16,reflected);

                    // The turned lip of the light guide also returns an
                    // image from higher in the street. Trace that second
                    // reflection through the roll of the glass. The ribs
                    // shade it, and a uniform sky gives no sharp glint.
                    float3 back = side * normalize(i.normal);
                    float3 axis = TransformObjectToWorldDir(float3(1,0,0));
                    float3 roll = cross(back,axis);
                    float2 cell = saturate(i.edges.xy/max(.04,span));
                    float bend = .49+.16*(cell.y-.5)+.06*Sq(2*cell.x-1);
                    float3 turn = back + bend*roll;
                    // The rolled edge is most distorted inside the bent
                    // shoulders. Keep the centre of each sheet calm enough
                    // to return one continuous reflection. As the fine roll
                    // falls below a pixel the filtered normal loses slope.
                    float shoulder = 1-smoothstep(.045,.39,min(dist.x,dist.y));
                    float unresolved = smoothstep(.008,.022,max(pixel.x,pixel.y));
                    float ripple = lerp(1.91,2.74,shoulder);
                    float3 lifted = reflect(-v,normalize(turn + lerp(ripple,3.22,unresolved)*(n-back)));
                    float3 calm = reflect(-v,normalize(turn));
                    float3 sharp = RidgeReflection(lifted,i.world,uv,.11,Dusk(lifted,1.25));
                    float3 soft = RidgeReflection(calm,i.world,uv,.34,Dusk(calm,3.42));
                    float flux = Luminance(sharp);
                    float spread = Luminance(soft);
                    float contrast = (flux-spread)/(.021+flux);
                    float caustic = smoothstep(lerp(.078,.023,unresolved),.43,contrast);
                    float panel = saturate(.024/max(pixel.x,pixel.y)) * (1-lightReturn) * saturate(dot(roll,roll));
                    // Only the second return carries the strong daylight
                    // catch. The guide and pendant lamps light the bay
                    // after dark, even under a daytime district probe.
                    float daylight = saturate(1-_RidgeClimate.z-.63*_RidgeClimate.x-.28*_RidgeClimate.w);
                    float ribbon = caustic * panel * flux/(.029+flux) * daylight;
                    env += float3(.15,.59,2.65) * ribbon/max(.16,reflected);
                }
                float coating = density * (1 - reflected);
                float opacity = reflected + coating;
                float3 lit = (env*reflected + fill*tint*coating) * lerp(.38,1,key) + glint;
                if (_LiftLaminate > .5)
                    lit += _LightGuide*guide*(1-reflected);
                if (_CourtLaminate > .5)
                {
                    if (insert > .5)
                    {
                        // The opaque liner returns a warm image of the lamps.
                        // It crosses the pigment twice. Keep the front face
                        // and the light within the glass clear of that loss.
                        opacity = 1-(1-opacity)*(1-density);
                        // Light enters the cobalt interlayer between ribs.
                        // The backing dims through the longer path at grazing
                        // angles. The frame casts a soft shadow into the core.
                        float3 back = side * normalize(i.normal);
                        float through = (5 + 4*Sq(saturate(dot(v,back))))/9;
                        float2 shade = marked * exp2(-dist*7) * saturate(.28/pixel);
                        float core = (1-.68*shade.x)*(1-.54*shade.y);
                        guide = i.coating.rgb * float3(.73,.69,.72)
                              * core * through * (.84+.16*key);

                        // A second return of the live reflection catches at
                        // the polished shoulder and near the critical angle
                        // (cosine .745 for glass to air). Fade subpixel lines.
                        float2 bead = marked * exp2(-abs(dist-.039)*93) * saturate(.031/pixel);
                        float catchLight = max(bead.x,bead.y);
                        float3 inside = refract(-v,n,1.0/1.5);
                        float oblique = 1-smoothstep(.74,.81,-dot(inside,back));
                        float3 bounce = env/(.14+env);
                        guide += bounce * lerp(.22,1,key) * float3(.054,.19,.56)
                               * (core*(.32+1.18*oblique) + 2.1*catchLight);
                    }
                    lit += _LightGuide * guide * density * (1-.65*reflected);
                }
                else
                    lit += insert * _LightGuide * i.coating.rgb * float3(.31,.44,1)
                         * (.44 + 1.06*lightReturn) * coating;
                lit *= 1 - .76*gasket;
                opacity = lerp(opacity,1,.72*gasket);
                // Apply aerial perspective only to this sheet's own radiance.
                // Its background is already shaded and will be blended once.
                float3 pane = AerialPerspective(lit/max(.001,opacity), i.world, v, 1);
                return half4(pane * opacity, opacity);
            }
            ENDHLSL
        }
    }
}
