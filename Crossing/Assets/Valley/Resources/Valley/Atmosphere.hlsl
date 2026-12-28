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
// These projections are unset in a normal game. Keep the field continuous
// across bank, water and understory. The world-space inputs are in metres.
float4 _RidgeStudyField, _RidgeStudyFold, _RidgeStudyTurns;
float RidgeStudyAt(float2 p,int family)
{
    float4 u = _RidgeStudyField;
    if (u.z == 0) return 0;
    float a = _RidgeStudyTurns[family]-dot(p,u.xy) - .52*sin(dot(p,_RidgeStudyFold.xy)) - .25*cos(dot(p,_RidgeStudyFold.zw));
    float i = floor(a);
    float start = i-3*floor(i/3)-1;
    return lerp(start,start==1 ? -1 : start+1,smoothstep(u.w,1-u.w,a-i));
}
// Rain carries the public cloud deck. A dry relight may introduce
// cover independently, without setting the rain or surface film fields.
float _RidgeDryCloud;
float RidgeCloudCover()
{
    return max(_RidgeClimate.x,saturate(_RidgeDryCloud));
}
float4 _RiverAirOrigin; // Active Ridge mirror eye XYZ and its mean plane Y.

// Weather components share one phase weight. Rain fading into night
// must not open a second sun at the midpoint of the transition.
float RidgeClearAir()
{
    return 1-saturate(RidgeCloudCover()+_RidgeClimate.z);
}

float RidgeClearDay()
{
    return saturate(RidgeClearAir()-_RidgeClimate.w);
}

// Fraction of the low beam already treated as diffuse under the
// estuary's cloud deck. Follow the same public transition over land.
// A point on a sun ray has one address on the mean water plane, even
// across tilted crowns, cliffs and their reflections. Use the public field
// clock, never a viewer, a shadow caster list or the render frame count.
// The sky's clear gaps are bluer than neutral cloud. Compare each patch
// with its broad neighbourhood to separate thick cloud from bright edges.
float RidgeSunWindow(float3 world, float3 lightDir)
{
    float day = RidgeClearDay()*smoothstep(.08,.30,lightDir.y);
    UNITY_BRANCH if (_ValleySun.w < .5 || day <= 0) return 1;
    float2 land = world.xz - world.y*lightDir.xz / max(.08,lightDir.y);
    // Advection follows the public shower lean. The warped swath stays in
    // the upper sky (v=.575 to .941) and cannot sample the sun disc.
    land += float2(.71,-.32)*_ValleySeconds;
    float u = .59961 + dot(land,float2(1,.31)) / 1440;
    float2 phase = float2(dot(land,float2(-.004,.0087)),dot(land,float2(.0059,.0168)));
    float2 uv = float2(u,.7578 + dot(sin(phase),float2(.117,.066)));
    float3 patchSky = SAMPLE_TEXTURE2D_LOD(_RidgeClouds,sampler_RidgeClouds,uv,3).rgb;
    float3 wideSky = SAMPLE_TEXTURE2D_LOD(_RidgeClouds,sampler_RidgeClouds,uv,6).rgb;
    const float3 sensitivity = float3(.2126,.7152,.0722);
    float power = max(.001,dot(patchSky,sensitivity));
    float veil = power/max(.001,dot(wideSky,sensitivity))-1;
    float gap = smoothstep(.18,1.04,(patchSky.b-patchSky.r)/power-1.55*veil);
    // Redistribute the clear key, retaining open skylight and the full
    // authored storm, dawn and night response. Exposure stays fixed.
    return lerp(1,lerp(.50,1.21,gap),day);
}


float RidgeCloudReturn()
{
    return RidgeCloudCover() * (1 - saturate(_ValleySun.y));
}

// Trial weights for diffuse dome, foliage, ground and glossy sky.
// The ordinary candidate uses the complete transport model.
float4 RidgeTransport()
{
    return float4(1,1,1,1);
}

float3 RidgeFilteredDome(float3 ray, float daylight);

// A mineral bank and leaf litter return more long-wave light than the
// cool sky. About 18% photopic reflectance across the visible hemisphere.
static const float3 RidgeBankAlbedo = float3(.245,.175,.103);

// The clear key is calibrated at ground level. Keep that beam on the
// shadow map. Only overcast redistributes it into the local sky below.
// One diffuse hemisphere per receiver, with the disc kept out of its
// filtered sky. Distance scattering belongs to AerialPerspective.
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
        // Filter the same daylight radiance as the visible sky. The
        // glossy mip response rolls the gap down to avoid a second glint.
        // Applying that roll-off to diffuse irradiance also extinguished
        // the open sky above shaded clearings. The solar disc is separate.
        float3 axis = normalize(n + float3(0,.65,0));
        float day = RidgeClearDay();
        float3 radiance = RidgeFilteredDome(axis,day);
        float energy = dot(radiance,float3(.2126,.7152,.0722));
        float3 diffuse = radiance / (.31+energy);
        // Integrate the broad sky lobe over the projected hemisphere.
        // Wasteland Clouds mip 7 has zenith luminance .1544 at the
        // reference elevation before the daylight response. Keep that
        // shoulder fixed so the brighter vault retains headroom.
        const float zenith = .1544;
        float3 vault = diffuse * (3.14159265 * (.31 + zenith));
        // An open face receives the vault above and a lit bank below.
        // A sheltered face also sees adjacent slopes and crowns across
        // the horizon. Project the return onto the sides of the receiver.
        // Keep the true beam in the shadow pass, including under cloud.
        float3 bank = RidgeBankAlbedo * (vault + key*saturate(direction.y)*RidgeBeam());
        float lateral = saturate(1-n.y*n.y);
        float sheltered = 1-saturate(shade)*saturate(1+dot(n,direction));
        // Warm light scattered by the bank reaches the lower hemisphere.
        // The upper hemisphere sees cooler skylight away from the bright
        // gap. Rotate this broad gradient with the sun. Its horizontal
        // component vanishes on flat ground and at solar zenith.
        float bearing = .5+.5*dot(n.xz,direction.xz);
        float3 tint = lerp(float3(.68,.89,1.37),float3(1.18,1.09,.94),bearing);
        float3 landscape = lerp(bank,vault*tint,up);
        float3 dry = lerp(clear*.62,landscape,air);
        // A broad cloud scatters the incident sky across the hemisphere.
        // Keep its directional variation but avoid dyeing the diffuse return
        // twice with the cool tint of the specular rain sky.
        float cover = RidgeCloudCover();
        float3 veil = lerp(diffuse,(energy/(.31+energy)).xxx,cover);
        // The overcast study and a shower share the same attenuated
        // key. Integrate the whole cloud deck in both. Surface film
        // cannot close the diffuse horizon when the ground is dry.
        float drizzle = min(cover,saturate(_RidgeClimate.y));
        float cloudCosine = .20+.53*up;
        float vaultWeight = (.31+zenith)*3.14159265;
        float cloudIntegral = lerp(cloudCosine,vaultWeight*(.36+.64*up),cover);
        float3 lightCloud = lerp(veil,veil*float3(1.11,1.025,.95),drizzle);
        float3 storm = clear*.62 + cloud*.82 + lightCloud*(cloudIntegral*air);
        float3 sky = lerp(storm,dry,day);
        float daylight = saturate(day+cover);
        // A cast shadow must not switch on a matching bright patch of
        // ground return. Clear air already has a lit lower hemisphere
        // in landscape. Add only the side return seen by upright faces,
        // continuous across the shadow edge. Keep the wet sky response.
        float openingAngle = .5*up+.8*lateral;
        float sideLight = (.27+.41*lateral)*drizzle;
        float bankView = lerp(sheltered*(openingAngle+sideLight),lateral*(.54-.36*opening),day);
        sky += bank*(air*daylight*bankView);
        result = lerp(result,sky,skyWeight);
    }
    return result;
}

// Blue in the public floor is the surveyed horizon above the tangent
// plane. Green records old litter and cannot say whether a tree stands.
// Fade the outer survey margin in metres on both ground and rooted blades.
float RidgeHorizonSpan(float2 p, float4 area)
{
    float2 site = p-area.xy;
    float2 border = min(site,area.zw-site);
    return smoothstep(0,6,min(border.x,border.y));
}

// RidgeDome already integrates the lower hemisphere and RidgeDiffuseAccess
// returns scattered skylight. Only return incident beam energy from the
// terrain rising into the upper hemisphere. A level plain adds none.
// Do not project a receiver's own shadow back onto the facing bank.
float3 RidgeBankReturn(float3 key, float3 direction, float3 n, float horizon)
{
    float upper = saturate(.5+.5*n.y);
    float projected = saturate(horizon)*upper*saturate(direction.y);
    float day = saturate(RidgeClearDay()+RidgeCloudCover());
    return key*RidgeBankAlbedo*(day*RidgeBeam()*projected);
}

// The opposite side of the leaf already received its diffuse sky. A
// neighbouring crown can scatter sunlight into the gap it occupies, but
// an open shoot cannot assume a second illuminated canopy around it.
// Use only the live aperture for that solid angle. The roof and local
// diffuse visibility are applied once to the total at the receiver.
float3 RidgeWoodReturn(float3 key, float3 direction, float3 n, float aperture,
                       float leaf, float reach)
{
    float daylight = saturate(1-_RidgeClimate.z-_RidgeClimate.w);
    float slope = saturate(.5+.5*n.y);
    float side = saturate(1-n.y*n.y);
    // Preserve the variation of the filtered vault in a shower. Only
    // a clear key has a preferred direction here. Keep a cast shadow
    // out of this projection to avoid an inverse penumbra.
    float beam = RidgeClearDay()*saturate(dot(n,direction));
    float3 field = key*(saturate(direction.y)*RidgeBeam()*(1-saturate(aperture)));
    // Reflectance of soft growth and its dry woody support. Undersides
    // see the warm foot. Exposed shoulders receive light from adjacent
    // leaves, strongest on the folded side away from the direct beam.
    float3 scatter = lerp(RidgeBankAlbedo,float3(.217,.272,.124),leaf*slope);
    float projected = saturate(.24+.31*side+.28*slope+.29*reach);
    return field*scatter*(daylight*projected*(1-.71*beam));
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
    float3 local = saturate(GTAOMultiBounce(saturate(access),diffuse));
    // A dark needle is a poor model of the sunlit material around it.
    // Let either of two lateral apertures return diffuse bank light to
    // the remaining solid angle. The chance of an opening is 1-(1-a)^2.
    // Zero and full sky, sealed roofs and the specular aperture stay exact.
    float a = saturate(access);
    float side = a*(2-a)*(1-saturate(metal))*saturate(RidgeClearDay()+RidgeCloudCover());
    return local + (1-local)*(side*RidgeBankAlbedo);
}
#endif

// The original leaf and pine tiles carry local heel-to-tip V. The fir
// uses its registered FirSocket coordinate even on the unsplit mip.
// Only the fern still supplies packed sheet V, never a stem coordinate.
float RidgeLeafSpan(float tip, float kind)
{
    return abs(kind-4)<.001 ? .5 : saturate(tip);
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
    // Reflection on this face already carries the green pigment. The
    // opposite side shares the available diffuse energy. A second full
    // green lobe made even inward-facing shoots shine in closed crowns.
    float3 optical = lerp(float3(.48,.61,.32),float3(.64,.75,.51),RidgeTransport().y);
    return opposite * optical * (thin/(1+thin));
}

// One-sided Smith visibility for the unresolved spread of microfacets
// within the filtered sky lobe. The directional BRDF has its own mask.
float RidgeProjectedVisibility(float angle, float spread)
{
    float projected = sqrt(lerp(spread*spread,1,angle*angle));
    return 2*angle/(angle+projected);
}

// A spray is a porous assembly of folded leaves. At a grazing angle
// neighbouring needles hide most of the sky-facing cuticle. Apply this
// to the grazing term only, retaining the normal-incidence wax reflection.
float RidgeLeafFresnel(float nv)
{
    float rim = 1-saturate(abs(nv));
    return rim*rim*rim*rim * RidgeProjectedVisibility(1-rim,.56);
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
    // Orient the optical path toward the observer on either winding.
    // Edge-on views used to erase the incidence angle, then add a bright
    // outline even on the lit face. Keep a narrow diffuse wrap, with a
    // broader forward lobe only on backlit, genuinely exposed laminae.
    float back = -nl * clamp(nv*8,-1,1);
    float wrapped = saturate((back+.12)/1.12);
    float transmitted = thin*(.85*wrapped + saturate(back)*(.92*scatter+.52*edge));
    leaf = lerp(leaf,transmitted,RidgeTransport().y);
    float3 filterColour = float3(.92,1,.64);
    if (kind < 2.5 || abs(kind-5)<.001)
    {
        // A twig, a deep vein and a blade do not transmit equally.
        // Use local pigment after age and wetting. Keep this a response
        // to actual incident light: no view-dependent emission or second
        // lit face when both sides of the same spray carry one normal.
        float tissue = smoothstep(.085,.32,(pigment.g-.5*(pigment.r+pigment.b))/(.035+pigment.g));
        float exposure = smoothstep(.024,.19,pigment.g);
        bool broad = kind<1.5;
        float optical = broad ? lerp(.08,1,tissue) : lerp(.33,.85,tissue);
        float facing = 1-saturate(nl);
        leaf *= optical * lerp(.52,1.05,exposure) * facing;
        filterColour = broad ? float3(.86,1,.48) : float3(.79,.96,.57);
    }
    // Cap the combined wrap and forward response in the tissue, before
    // the lens-facing colour and the shadowed beam. Keep the thin tip
    // distinct without adding a second unbounded highlight.
    return pigment * filterColour * light * (visibility*(leaf/(1+leaf)));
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
            // Below a shadow texel the two taps can straddle one stored
            // depth for an entire strip across the ground. Such a sample
            // does not establish full local cover. Use the directional
            // cascade's actual metre-to-texel scale for the short chord.
            // Keep the full blocker at a resolved diameter of two texels.
            loss = saturate(nearLight-farLight);
            // URP only uploads this atlas size for a soft-shadow pipeline.
            if (_MainLightShadowParams.y > 0 && _MainLightShadowmapSize.z > 1)
            {
                float3 texelAxis = projection[0].xyz*_MainLightShadowmapSize.z;
                float reach2 = radius*radius*dot(texelAxis,texelAxis);
                loss *= smoothstep(.0625,1,reach2);
            }
        }
    }
    return loss;
}

float RidgeSkyWeight(float keyFade)
{
    return _ValleySun.w >= .5 && MainLightShadowsAvailable() &&
        !MainLightScreenShadowsAvailable() ? (1-keyFade)*saturate(_MainLightShadowParams.x) : 0;
}

static const float RidgeContactReach = .125;

// Share the upper footprint between terrain and its low vegetation.
// All three chords stay inside the existing viewer shadow envelope.
// A remote ridge blocking both ends has no local weight.
float RidgeUpperCover(float3 p, float3 axis, float3 lateral, float3 lightDir,
                      float reach, float chord)
{
    float crown = RidgeSkyBlocker(p+axis*reach, reach*chord, lightDir);
    float3 fork = p+axis*6;
    float left = RidgeSkyBlocker(fork-lateral, 6*chord, lightDir);
    float right = RidgeSkyBlocker(fork+lateral, 6*chord, lightDir);
    return .5*crown + .25*(left+right);
}

// A short and a long chord can hit the same limb. Count their shared
// angle once and preserve the stronger contact. No inverse sun shadow.
float RidgeSkyOpening(float nearLoss, float upper)
{
    float farLoss = .68*upper;
    float overlap = min(nearLoss,farLoss);
    return (1-max(nearLoss,farLoss))*(1-.36*overlap);
}

// A blade folds through both windings. Keep the contact axis upright
// through wind and LOD changes, with two lower samples and the same
// 10.125 m crown and lateral forks as the underlying ground.
float RidgeBladeAccess(float3 world, float3 lightDir, float shadowFade)
{
    float weight = RidgeSkyWeight(shadowFade);
    float aperture = 1;
    UNITY_BRANCH if (weight > 0)
    {
        const float low = RidgeContactReach*3;
        const float high = low*3*3;
        float3 axis = float3(0,1,0);
        float3 lateral = cross(axis,lightDir)*2.75;
        float canopyWeight = smoothstep(0,.25,abs(lightDir.y));
        float stem = RidgeSkyBlocker(world+axis*low,low,lightDir);
        float crown = RidgeSkyBlocker(world+axis*high,high,lightDir);
        float upper = RidgeUpperCover(world,axis,lateral,lightDir,high*3,1);
        float contact = max(.58*stem,.44*crown*canopyWeight);
        aperture = RidgeSkyOpening(contact,upper*canopyWeight);
    }
    return lerp(1,aperture,weight);
}

float RidgeLocalSky(float3 p, float3 normalWS, float3 lightDir, float keyFade)
{
    float visibility = 1;
    float skyWeight = RidgeSkyWeight(keyFade);
    UNITY_BRANCH if (skyWeight > 0)
    {
        // Bias probes into the outward hemisphere. Limit the half chord so
        // neither endpoint falls behind the receiver's own tangent plane.
        float3 axis = .5*(float3(0,1,0)+normalWS);
        float projected = saturate(axis.y);
        float incidence = abs(dot(normalWS,lightDir));
        float chord = min(1,projected / max(.001,incidence));
        // A directional texel stretches by 1 / incidence on this plane.
        // Beyond 4:1 it no longer locates a crown reliably overhead. At
        // tangency a single twig can cover the entire slope. Fade just
        // that indirect estimate, retaining nearby contact and direct sun.
        float canopyWeight = smoothstep(0,.25,incidence);
        // Log-spaced world metres, from low growth and feet through chassis,
        // eaves and lower crowns. These depths share one overhead axis.
        float blocked = 0, overhead = 0;
        float reach = RidgeContactReach;
        [unroll] for (int i=0;i<4;i++)
        {
            float loss = RidgeSkyBlocker(p+axis*reach, reach*chord, lightDir);
            // The first three chords reach 0.125, 0.375 and 1.125 m.
            // The last one enters the crowns at 3.375 m.
            if (i==3) loss *= canopyWeight;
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
        float upper = RidgeUpperCover(p,axis,lateral,lightDir,reach,chord)*canopyWeight;
        float localCover = .5*overhead + .125*blocked;
        float aperture = RidgeSkyOpening(.82*localCover,upper);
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
        float weight = projected*skyWeight;
        visibility = lerp(1,aperture,weight);
    }
    return visibility;
}
#endif

float3 RidgePanorama(float3 direction, float lod, float daylight)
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
        radiance *= (.286+.25*daylight)/(1+(.119+.052*daylight)*value);
        radiance *= lerp(.085,1,smoothstep(-.20,.025,direction.y));
    }
    else radiance = SAMPLE_TEXTURECUBE_LOD(_CrossingReflection, sampler_CrossingReflection, direction, lod).rgb;
    float horizon = pow(1 - saturate(direction.y), 5);
    float alignment = saturate(dot(direction, _ValleySun.xyz));
    float3 sky = radiance * float3(.92, .89, .86);
    // Wet overcast and night share one horizon with the river.
    float luma = dot(sky,float3(.213,.715,.072));
    sky = lerp(sky,float3(.63,.76,.92)*luma,RidgeCloudCover()*.74);
    sky *= lerp(1,float3(.26,.34,.50),_RidgeClimate.z);
    float hazePower = _ValleySun.w > .5 ? .06 : 1;
    return sky + horizon * float3(.12, .114, .103) + pow(alignment, 43) * float3(.71, .44, .175)*hazePower;
}

float3 Dusk(float3 direction, float lod)
{
    return RidgePanorama(direction,lod,RidgeClearDay()*saturate(1-.4*lod));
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
float3 RidgeFilteredDome(float3 ray, float daylight)
{
    float elevation = length(float2(ray.y,_ValleySun.y));
    return RidgePanorama(normalize(float3(ray.x,elevation,ray.z)),7.,daylight);
}

float3 RidgeRainLight(float3 ray)
{
    return RidgeFilteredDome(ray,0);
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
        // Keep the first metres of working space clear. Retain the
        // denser rain, night and dawn columns across the same segment.
        float reach = max(0,depth-12);
        float lengthInAir = reach / (184 + 2.6*altitude);
        lengthInAir *= 1 + .68*_RidgeClimate.x + .24*_RidgeClimate.w;
        // Clear air has a thin long-range layer and a denser marine
        // layer. The segment mean of (H/(H+h))^2 is the product of the
        // two endpoint factors, even on a horizontal ray. This separates
        // low wooded shelves from the high skyline without fogging the
        // entire extent of a high command camera. Distances in metres.
        // Both layers thin with height. A fixed per-metre overhead loss
        // still extinguishes the board when the camera climbs kilometres.
        // H is the column scale. Divisors are sea-level half-ranges (m).
        const float marineH = 42, upperH = 400;
        float height = max(0,positionWS.y);
        float marine = (marineH*marineH)/((marineH+altitude)*(marineH+height));
        float upperAir = (upperH*upperH)/((upperH+altitude)*(upperH+height));
        float optical = reach*(upperAir/6400 + marine/560);
        float clear = RidgeClearDay();
        float dryAir = 1-exp2(-optical);
        float weather = (1-exp2(-1.78*lengthInAir*lengthInAir))*RidgeLowAir(view.y);
        // The public weather column adds extinction to the clear path.
        // A dry cover changes the source of scattered light only.
        float mist = saturate(_RidgeClimate.x+_RidgeClimate.z+_RidgeClimate.w);
        float air = dryAir + (1-dryAir)*mist*weather;
        // Sample the same broad, above-horizon patch for a clear valley
        // and a shower. Scattered light changes with sky bearing. Do not
        // project the solar disc or sharp cloud outlines onto the terrain.
        // CommandReach moves the far plane with the public board bounds.
        // Blend into the sky only at that plane, measured on the view axis
        // so a wide lens does not erase its corners. A reflected ray with
        // no segment above water cannot pick up a sky blend here.
        float axialAir = min(depth,max(0,-TransformWorldToView(positionWS).z));
        float end = smoothstep(.94,.995,axialAir/_ProjectionParams.z);
        float diffuse = clear*(1-end);
        float cover = _ValleySun.w>.5 ? RidgeCloudCover()*(1.-end) : 0.;
        float3 beyond = 0;
        if (diffuse < 1 && cover < 1) beyond = ValleySky(-view);
        if (diffuse > 0 || cover > 0)
        {
            float3 cloudLight = RidgeRainLight(-view);
            float energy = dot(cloudLight,float3(.2126,.7152,.0722));
            float lit = saturate(dot(-view,_ValleySun.xyz));
            float forward = lit*lit;
            float3 scatter = cloudLight*((1+forward*forward)/(.31+energy));
            beyond = lerp(beyond,scatter,diffuse);
            beyond = lerp(beyond,cloudLight,cover);
        }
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
