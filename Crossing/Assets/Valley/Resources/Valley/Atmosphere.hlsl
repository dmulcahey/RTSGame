#ifndef CROSSING_ATMOSPHERE_INCLUDED
#define CROSSING_ATMOSPHERE_INCLUDED
#include "RidgeWeather.hlsl"

#ifndef CROSSING_LIGHT_PROBES
#define CROSSING_LIGHT_PROBES
TEXTURECUBE(_CrossingReflection);
SAMPLER(sampler_CrossingReflection);
#endif
TEXTURE2D(_RidgeClouds);
SAMPLER(sampler_RidgeClouds);
float4 _ValleySun;
float4 _RiverAirOrigin; // Active Ridge mirror eye XYZ and its mean plane Y.

// Weather components share one phase weight. Rain fading into night
// must not open a second sun at the midpoint of the transition.
float RidgeClearAir()
{
    return 1-saturate(_RidgeClimate.x+_RidgeClimate.z);
}

float RidgeClearDay()
{
    return saturate(RidgeClearAir()-_RidgeClimate.w);
}

// Fraction of the low beam already treated as diffuse under the
// estuary's cloud deck. Follow the same public transition over land.
float RidgeCloudReturn()
{
    return _RidgeClimate.x * (1 - saturate(_ValleySun.y));
}

// Trial weights for diffuse dome, foliage, ground and glossy sky.
// The ordinary candidate uses the complete transport model.
float4 RidgeTransport()
{
    return float4(1,1,1,1);
}

float3 RidgeRainLight(float3 ray);

// Split the same public source into a beam and diffuse cloud across land,
// foliage and equipment. A substantial beam remains through the opening.
// Deck, local cover and the surveyed horizon mask only the upper dome.
float RidgeBeam()
{
    return 1 - .5 * RidgeCloudReturn();
}

float3 RidgeDome(float3 ambient, float3 n, float3 key, float3 direction, float shade, float air)
{
    float up = saturate(.5 + .5*n.y);
    float opening = saturate(.5 + .5*dot(n,direction));
    // Blue zenith, more neutral toward the illuminated horizon. At night
    // keep the authored palette, including the walkers' visibility floor.
    float3 skylight = lerp(float3(.76,.93,1.10),float3(1.02,1.08,1.04),opening);
    float3 clear = ambient * lerp(skylight,float3(1,1,1),_RidgeClimate.z);
    // Overcast sky brightens toward zenith. Retain a wide penumbra in
    // the sunward lobe without projecting the same sharp shadow twice.
    float lobe = .27 + opening*(.19 + .12*shade);
    float3 cloud = key * (RidgeCloudReturn() * up * lobe * air);
    // Initialize a single result before the optional probe branch. Metal
    // must also return the original sky on the diagnostic zero path.
    float3 result = clear + cloud;
    float skyWeight = RidgeTransport().x;
    UNITY_BRANCH if (skyWeight > 0)
    {
        // A coarse lobe of the actual registered panorama. Steer it
        // between the projected receiving hemisphere and zenith. Its
        // angular width excludes the separately shadowed solar disc.
        float3 axis = normalize(n + float3(0,.65,0));
        float3 radiance = RidgeRainLight(axis);
        float energy = dot(radiance,float3(.2126,.7152,.0722));
        float3 diffuse = radiance / (.31+energy);
        // The dry probe already includes skylight. Replace its sky-facing
        // share with the registered lobe at the same open-ground energy.
        // Wasteland Clouds mip 7, ValleyScene.Sunlight: zenith luminance
        // .1544 before the compression above, .3325 after. Retain the
        // panorama gradient and leave aperture and roof to the receiver.
        const float zenithResponse = .3325;
        float3 registered = diffuse * (dot(clear,float3(.2126,.7152,.0722)) / zenithResponse);
        float3 dry = lerp(clear,registered,up);
        // Clear air has a stronger key. Return the sky-facing share of
        // the measured dome as diffuse fill too, before roof, canopy and
        // contact occlusion. A cast shadow still removes the entire beam.
        const float skyShare = .38;
        float3 day = (dry + up*diffuse)*(skyShare*air);
        float3 returned = lerp(diffuse*((.20+.53*up)*air), day, RidgeClearDay());
        float3 sky = clear*(1-skyShare) + cloud*.82 + returned;
        result = lerp(result,sky,skyWeight);
    }
    return result;
}

// Limit only sky reflections. A filtered rough lobe sees more of the
// blocked hemisphere. Local scene reflections and point lights are separate.
float RidgeSkySpecular(float access, float roughness, float rayY)
{
    float dome = saturate(.5 + .5*rayY);
    float lost = 1-saturate(access);
    float prior = 1-lost*dome*(.28+.72*saturate(roughness));
    // The fraction of a reflected lobe above the horizon depends on
    // its width. A narrow wet reflection sees an almost binary opening.
    float spread = min(1,.045+1.45*roughness*roughness);
    float exposed = smoothstep(-spread,spread,rayY);
    return lerp(prior,1-lost*exposed,RidgeTransport().w);
}

// Only the two forward lit passes require Unity Core's multi-bounce
// approximation. It redistributes blocked diffuse light by reflectance.
// The reported roof term is separate. Never lift it, direct shadows,
// local lights or specular visibility with the diffuse return.
#if defined(UNITY_COMMON_LIGHTING_INCLUDED)
float3 RidgeDiffuseAccess(float access, float3 pigment, float metal)
{
    float3 diffuse = saturate(pigment)*(1-saturate(metal));
    return saturate(GTAOMultiBounce(saturate(access),diffuse));
}
#endif

// Only the original two tiles are arranged heel-to-tip. On the new
// sheets each shoot occupies a different island. Use the middle of
// the response there so atlas position cannot change the material.
float RidgeLeafSpan(float tip, float kind)
{
    return kind > 3.5 ? .5 : saturate(tip);
}

float RidgeLeafThinness(float tip, float kind)
{
    bool needles = abs(kind-2) < .001 || abs(kind-5) < .001;
    return (.42 + .58*RidgeLeafSpan(tip,kind)) * (needles ? .63 : 1);
}

// Transmitted diffuse light samples the other side of this lamina. Do not
// infer transmission through the rest of the crown, a roof or a building.
// The same local and reported aperture masks both hemispheres afterwards.
float3 RidgeLeafDiffuse(float3 opposite, float tip, float kind)
{
    float thin = RidgeLeafThinness(tip,kind);
    // The folded leaf sees sky on both sides. A porous spray transmits
    // more diffuse green than the thick needle core or a woody stem.
    float3 optical = lerp(float3(.48,.61,.32),float3(.66,.91,.44),RidgeTransport().y);
    return opposite * optical * thin;
}

// Both windings use the same grazing angle. Clamping a negative N.V to
// zero turned whole back faces into mirrors in the wet canopy.
float RidgeLeafFresnel(float nv)
{
    float rim = 1-saturate(abs(nv));
    return rim*rim*rim*rim;
}

// Thin, cut-out foliage transmits a backlit lobe. The authored twig-to-tip
// gradient and species control optical thickness. Solid crowns, bark and
// untagged proxy geometry do not emit a uniform halo. Both sides use the
// posed, normal-mapped leaf and the actual directional light's visibility.
float3 RidgeLeafLight(float3 pigment, float3 n, float3 view, float3 lightDir,
                      float3 light, float visibility, float tip, float kind)
{
    float nl = dot(n,lightDir);
    float nv = dot(n,view);
    float forward = saturate(dot(-view,lightDir));
    float scatter = forward*forward;
    float through = saturate(.24 - .76*nl*nv);
    float edge = (1-abs(nv)) * scatter;
    float thin = RidgeLeafThinness(tip,kind);
    float leaf = thin * (through*(.48 + .74*scatter) + .36*edge);
    // Wrapped incidence illuminates the opposite side only where
    // the visible key actually crosses the blade. A broad forward
    // lobe carries sun through the thin outer lamina.
    float back = saturate((.24-nl*nv)/1.24);
    float forwardLobe = scatter*scatter;
    float transmitted = thin*(back*(1.24+1.58*forwardLobe)+.53*edge);
    leaf = lerp(leaf,transmitted,RidgeTransport().y);
    return pigment * float3(.92,1,.64) * light * (visibility*leaf);
}

// Public rain and night weights, independent of the hue of the key.
// Dark exposed plates also receive the clear dome. Keep a broad return
// in rain, with the same dry and wet night endpoint. A film can persist
// into a dry spell and therefore cannot select the incident sky.
float3 RidgeEquipmentSky(float3 pigment, float up, float emission, float access)
{
    float phase = saturate(.10 * RidgeClearAir() + .22 * _RidgeClimate.x + _RidgeClimate.z);
    float dark = 1 - smoothstep(.05,.38,dot(pigment,float3(.2126,.7152,.0722)));
    float sky = saturate(.52 + .48*up) * saturate(access);
    // A negative walker emission is an active timed flash.
    float response = phase * dark * sky * (emission == 0 ? 1 : 0) * step(.5,_ValleySun.w);
    return float3(.85,.89,1) * (2.05 * response);
}

// Fill only headroom below diffuse white. Preserve HDR peaks, direct light
// and emission. Diffuse sky and reflected sky enter their own BRDF lobes.
float3 RidgeEquipmentFill(float3 incident, float3 sky, float gain)
{
    float room = saturate(1-max(incident.r,max(incident.g,incident.b)));
    return incident + room*saturate(sky*gain);
}

float3 RidgeEquipmentDiffuse(float3 ambient, float3 sky, float metal)
{
    return RidgeEquipmentFill(ambient,sky,.12+.42*metal);
}

float3 RidgeEquipmentReflection(float3 env, float3 sky, float rayY)
{
    return RidgeEquipmentFill(env,sky,.48+.52*saturate(rayY));
}

#if defined(UNIVERSAL_SHADOWS_INCLUDED)
// Probe the upper hemisphere in the current viewer's directional shadow map.
// Two comparisons at the SAME UV bracket a short interval along the light ray.
// A distant caster wins both tests, so a long evening shadow cannot also
// black out the sky. Only the first layer visible to the key is available.
float RidgeSkyBlocker(float3 centre, float radius, float3 lightDir)
{
    int layer = _MAIN_LIGHT_SHADOWS_CASCADE ? (int)ComputeCascadeIndex(centre) : 0;
    float4x4 projection = _MainLightWorldToShadow[layer];
    float3 q = mul(projection,float4(centre,1)).xyz;
    // The signed depth derivative also handles reversed Z. Staying on one
    // ray keeps both comparisons on the same cascade, including at splits.
    float depth = radius * dot(projection[2].xyz,lightDir);
    // Clipped intervals and the no-op cascade carry no evidence of cover.
    float loss = 0;
    UNITY_BRANCH if (depth != 0 && min(q.z,1-q.z) > abs(depth))
    {
        float3 stepZ = float3(0,0,depth);
        float farLight = SAMPLE_TEXTURE2D_SHADOW(_MainLightShadowmapTexture,sampler_LinearClampCompare,q-stepZ);
        // A fully lit far endpoint implies an empty interval. Keep the second
        // comparison for partial coverage as well as fully shadowed endpoints.
        UNITY_BRANCH if (farLight < 1)
        {
            float nearLight = SAMPLE_TEXTURE2D_SHADOW(_MainLightShadowmapTexture,sampler_LinearClampCompare,q+stepZ);
            loss = saturate(nearLight-farLight);
        }
    }
    return loss;
}

float RidgeLocalSky(float3 p, float3 normalWS, float3 lightDir, float keyFade)
{
    float visibility = 1;
    UNITY_BRANCH if (_ValleySun.w >= .5 && MainLightShadowsAvailable() &&
                     !MainLightScreenShadowsAvailable() && keyFade < 1 && _MainLightShadowParams.x > 0)
    {
        // Bias probes into the outward hemisphere. Limit the half chord so
        // neither endpoint falls behind the receiver's own tangent plane.
        float3 axis = .5*(float3(0,1,0)+normalWS);
        float projected = saturate(axis.y);
        float chord = min(1,projected / max(.001,abs(dot(normalWS,lightDir))));
        // Log-spaced world metres, from low growth and feet through chassis,
        // eaves and lower crowns. These depths share one overhead axis.
        float blocked = 0, overhead = 0;
        float reach = .125;
        [unroll] for (int i=0;i<4;i++)
        {
            float loss = RidgeSkyBlocker(p+axis*reach, reach*chord, lightDir);
            blocked += loss;
            overhead = max(overhead,loss);
            reach *= 3;
        }
        // Sample the upper canopy on the same viewer's cascade, never
        // from a world tree list. The previous column stops at 3.375 m.
        // Offset two oblique chords along the receiver's tangent so their
        // endpoints stay outside its plane. Keep local contact if the
        // ground is sheltered, even where the high hemisphere is open.
        float3 lateral = cross(normalWS,lightDir) * 2.75;
        float crown = RidgeSkyBlocker(p+axis*reach, reach*chord, lightDir);
        float3 fork = p+axis*6;
        float left = RidgeSkyBlocker(fork-lateral, 6*chord, lightDir);
        float right = RidgeSkyBlocker(fork+lateral, 6*chord, lightDir);
        float upper = .5*crown + .25*(left+right);
        float localCover = .5*overhead + .125*blocked;
        float aperture = (1 - .82*localCover)*(1 - .68*upper);
        UNITY_BRANCH if (RidgeTransport().y > 0)
        {
            // Reuse the same authorized chord samples. Two high chords
            // covering the same crown are correlated. Preserve the darker
            // local contact and fill only their overlapping solid angle.
            float nearLoss = .82*localCover;
            float farLoss = .68*upper;
            float overlap = min(nearLoss,farLoss);
            float separate = (1-max(nearLoss,farLoss))*(1-.36*overlap);
            aperture = lerp(aperture,separate,RidgeTransport().y);
        }
        UNITY_BRANCH if (RidgeTransport().z > 0)
        {
            // Sample the shoulders of the short contact cone. Keep both
            // endpoints on the receiver's outward side and in the same
            // shadow-map cascade. No static tree or unit list is sampled.
            float3 elbow = p+axis*.48;
            float3 wing = lateral*.125;
            float lowA = RidgeSkyBlocker(elbow-wing,.48*chord,lightDir);
            float lowB = RidgeSkyBlocker(elbow+wing,.48*chord,lightDir);
            float fringe = saturate(.5*(lowA+lowB)-localCover);
            aperture *= 1-.72*fringe*RidgeTransport().z;
        }
        float weight = projected*(1-keyFade)*saturate(_MainLightShadowParams.x);
        visibility = lerp(1,aperture,weight);
    }
    return visibility;
}
#endif

float3 Dusk(float3 direction, float lod)
{
    float3 radiance;
    if (_ValleySun.w > .5)
    {
        // The opening in Wasteland Clouds falls at (1228,468) in the
        // 2048 x 1024 panorama. Turn that bearing onto the actual valley
        // light, in sky, atmospheric perspective and all reflecting views.
        float2 north = normalize(_ValleySun.xz);
        float azimuth = atan2(dot(direction.xz,float2(north.y,-north.x)),
                              dot(direction.xz,north)+.00001);
        float elevation = asin(clamp(direction.y,-.99999,.99999)) - asin(_ValleySun.y);
        float2 uv = float2(.59961,.54297) + float2(azimuth*.159155,elevation*.31831);
        radiance = SAMPLE_TEXTURE2D_LOD(_RidgeClouds,sampler_RidgeClouds,uv,lod).rgb;
        float value = dot(radiance,float3(.2126,.7152,.0722));
        // Open up the illuminated folds of the panorama, rolling off the
        // bright gap around the sun. Keep the broad roughness mips and
        // the light in a shower, at night and at dawn as authored.
        float daylight = RidgeClearDay()*saturate(1-.4*lod);
        radiance *= (.286+.25*daylight)/(1+(.119+.052*daylight)*value);
        radiance *= lerp(.085,1,smoothstep(-.20,.025,direction.y));
    }
    else radiance = SAMPLE_TEXTURECUBE_LOD(_CrossingReflection, sampler_CrossingReflection, direction, lod).rgb;
    float horizon = pow(1 - saturate(direction.y), 5);
    float alignment = saturate(dot(direction, _ValleySun.xyz));
    float3 sky = radiance * float3(.92, .89, .86);
    // Wet overcast and night share one horizon with the river.
    float luma = dot(sky,float3(.213,.715,.072));
    sky = lerp(sky,float3(.63,.76,.92)*luma,_RidgeClimate.x*.74);
    sky *= lerp(1,float3(.26,.34,.50),_RidgeClimate.z);
    float hazePower = _ValleySun.w > .5 ? .06 : 1;
    return sky + horizon * float3(.12, .114, .103) + pow(alignment, 43) * float3(.71, .44, .175)*hazePower;
}

// Use the same radiance at the end of a sightline and at the skybox. Two
// different horizon colours left a hard contour at the end of the river.
float3 ValleySky(float3 d)
{
    float sun = saturate(dot(d, _ValleySun.xyz));
    float3 haze = lerp(float3(.31,.414,.516), float3(.825,.623,.386), pow(sun, 5));
    float3 sky = lerp(haze, Dusk(d, 0), smoothstep(-.035, .105, d.y) * .95);
    if (_ValleySun.w > .5)
    {
        float clear = RidgeClearAir();
        // The panorama carries the low sun's gold. In daylight let
        // the lit edges tend towards white as they approach the opening.
        float warm = pow(sun,10)*clear*(1-.68*RidgeClearDay());
        sky *= lerp(1,float3(.93,.80,.74),_RidgeClimate.w*(1-saturate(d.y)));
        sky *= lerp(1,float3(.22,.29,.46),_RidgeClimate.z*(1-smoothstep(.0,.12,d.y)));
        sky = lerp(sky,sky*float3(1.09,.805,.723),warm);
        sky += float3(.18,.089,.047) * pow(sun,580) * clear;
        sky += float3(13,7.42,3.8)*smoothstep(.999918,.999955,sun)*clear;
    }
    else sky += float3(9,6.34,3.28) * smoothstep(.99984,.99994,sun);
    return sky;
}

// Rain scatters a broad patch of the actual cloud deck. Lift the
// bearing into the sky by the key elevation, continuously through the
// horizon. Main and reflected views see the same lobe. The roughest
// surface mip carries its radiance without projecting the solar disc.
float3 RidgeRainLight(float3 ray)
{
    float elevation = length(float2(ray.y,_ValleySun.y));
    return Dusk(normalize(float3(ray.x,elevation,ray.z)),7.);
}

float RidgeLowAir(float down)
{
    return 1.-.8*smoothstep(.18,.85,down);
}

float3 LowlandPerspective(float3 color, float depth, float altitude, float3 view, float3 lightDir)
{
    float haze = saturate((depth - 8) / (170 + altitude * 4));
    float sun = pow(saturate(dot(-view, lightDir)), 5);
    float3 fog = lerp(float3(.39, .46, .51), float3(.75, .55, .37), sun);
    return lerp(color, fog, haze * haze * (1 - .82 * saturate(view.y)));
}

float2 ValleyAirColumn(float3 eye, float3 positionWS)
{
    float depth = length(positionWS - eye);
    float altitude = max(0, eye.y);
    // The virtual eye is below the plane. Intersect the actual segment,
    // including grazing rays, without dividing by the ray's near-zero slope.
    // The clip bias may expose a narrow band *below* the plane: no air there.
    float plane = _RiverAirOrigin.w;
    if (eye.y < plane && all(eye == _RiverAirOrigin.xyz))
    {
        float above = max(0,positionWS.y - plane);
        depth *= above / (above + (plane - eye.y));
        altitude = max(0,plane);
    }
    return float2(depth,altitude);
}

float3 AerialPerspective(float3 color, float3 positionWS, float3 view, float ridge)
{
    // Haze belongs to the low river valley. Preserve the overhead command
    // camera's contrast even when a large army needs a very wide field of view.
    float2 columnInAir = ValleyAirColumn(_WorldSpaceCameraPos,positionWS);
    float depth = columnInAir.x;
    float altitude = columnInAir.y;
    float3 result = color;
    if (ridge > .5)
    {
        // Let the first inhabited ledges keep their colour. Fade the whole
        // outer valley continuously into the HDR horizon seen from this eye.
        float lengthInAir = max(0,depth-12) / (184 + 2.6*altitude);
        lengthInAir *= 1 + .68*_RidgeClimate.x + .24*_RidgeClimate.w;
        // Let the near quadratic falloff approach a gentler linear optical
        // depth in clear air. The same distance law crosses the shoreline.
        // Keep denser air at the foot of the terraces than on the ridges.
        // Only the downward command view needs the overhead treatment.
        // An upward ray should stay clear as a high peak fills the frame.
        float open = RidgeClearDay()*(1-smoothstep(.18,.66,view.y));
        float thinning = 3.75 + 1.6*smoothstep(0,84,positionWS.y)
                              + 6.2*smoothstep(55,350,positionWS.y);
        float column = lengthInAir*lengthInAir;
        float optical = column/(1+open*max(0,lengthInAir-.12)*thinning);
        float air = 1 - exp2(-1.78*optical);
        air *= RidgeLowAir(view.y);
        // Scatter broad skylight and a warmer forward lobe through the
        // valley. Projecting the clear sky directly onto the haze drew
        // clouds and even the solar disc through the mountains. Converge
        // to the exact sky only as the last divide fades out.
        float end = smoothstep(3360,4270,depth);
        float lit = saturate(dot(-view,_ValleySun.xyz));
        float forward = lit*lit;
        float3 beyond = lerp(float3(.22,.315,.49),float3(.90,.704,.508),forward*forward);
        float diffuse = open*(1-end);
        float rain = _ValleySun.w>.5 ? _RidgeClimate.x*(1.-end) : 0.;
        if (diffuse < 1 && rain < 1) beyond = lerp(ValleySky(-view),beyond,diffuse);
        if (rain > 0 && air > 0) beyond = lerp(beyond,RidgeRainLight(-view),rain);
        air = lerp(air,1,end);
        result = lerp(color,beyond,air);
    }
    else
    {
        result = LowlandPerspective(color, depth, altitude, view, _ValleySun.xyz);
    }
    return result;
}
#endif
