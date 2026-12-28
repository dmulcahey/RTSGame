#ifndef CROSSING_WALKER_SURFACE
#define CROSSING_WALKER_SURFACE

#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Random.hlsl"

#include "../../Valley/Resources/Valley/Atmosphere.hlsl"
TEXTURE2D(_Wear);
SAMPLER(sampler_Wear);
float _InspectionMatte;

struct WalkerVarying
{
    float4 positionCS : SV_POSITION;
    float3 world : TEXCOORD0;
    half3 normalWS : TEXCOORD1;
    half4 surface : TEXCOORD2;
    half4 color : TEXCOORD3;
    float4 local : TEXCOORD4;
    float4 detail : TEXCOORD5;
    half4 rest : TEXCOORD6;
    nointerpolation float3 identity : TEXCOORD7;
};

WalkerVarying WalkerForward(WalkerVertex input)
{
    SetupWalker(input);
    WalkerVarying output;
    float lod = input.joint.w < 0 ? -input.joint.w - 1 : input.joint.w;
    output.local = float4(input.positionOS, lod);
    output.rest.xyz = input.normalOS;
    output.detail = input.detail;
    // The Heavy lens and its filament share a continuous optical centre.
    // Build the crown normal in rest space so it follows pitch and heading.
    if (_HeavyFinish > .5 && _InspectionMatte < .5 && _StripeTint.a > .5 && input.joint.x == 0 &&
        input.positionOS.z > .691 && input.albedo.r > .8 && input.albedo.b < .03)
    {
        output.detail.y = 8;
        output.detail.zw = (input.positionOS.xy - float2(0, .57004)) / float2(.04473, .03444);
        input.normalOS = normalize(float3(.72 * output.detail.zw, 1));
    }
    PoseWalker(input.positionOS, input.normalOS, input.joint);
    output.rest.w = input.positionOS.y;
    output.world = WalkerWorld(input.positionOS);
    output.positionCS = TransformWorldToHClip(output.world);
    output.normalWS = WalkerNormal(input.normalOS);
    output.surface = input.surface;
    output.color = input.albedo;
    output.color.rgb = lerp(input.albedo.rgb, _StripeTint.rgb, input.surface.z);
    // The veteran's replacement skins use muted ochre. Keep the high-visibility
    // bands, exposed brackets, hinges and stencil backing separate from this coat.
    if (input.detail.y == 7)
        output.color.rgb = lerp(input.albedo.rgb, float3(.728, .281, .029), _StripeTint.a);
    if (_HeavyFinish > .5)
    {
        // Shared hinges and ram heads are steel in the original rescue kit.
        // Replace neutral alloys only. Preserve copper, lamps and optics.
        float shore = _StripeTint.a;
        if (input.detail.y == 0 && input.surface.y > .7 && input.albedo.r < input.albedo.b)
        {
            // The cylinder is satin bronze. Keep the partly exposed rod
            // lighter and smoother than the sleeve under grazing sun.
            float sleeve = input.joint.x == 3 ? 1 : 0;
            float3 bronze = lerp(float3(.98,.65,.33), float3(.63,.39,.18), sleeve);
            output.color.rgb *= lerp(float3(.77,.72,.66), bronze, shore);
            output.surface.x = lerp(input.surface.x, .39 + .15 * sleeve, shore);
        }
        if (input.detail.y == 1 && input.surface.z == 0)
        {
            // A warm white glaze over primer versus browned iron oxide.
            output.color.rgb *= lerp(float3(1, .955, .891), float3(1.34, 1.19, 1.08), shore);
        }
    }
    float serial = input.joint.w > 1.5 ? 0 : WalkerSerial();
    float loss = input.joint.x == 0 ? WalkerLoss() : 0;
    output.identity = float3(serial, frac(serial * .618034), loss);
    return output;
}

// Stencilled fleet suffix, printed on a small service plate with a registration
// stripe. Signed distances give antialiased strokes at the actual inset size.
float InkLine(float2 p, float2 a, float2 b)
{
    float2 span = b - a;
    return length(p - a - span * saturate(dot(p - a, span) / dot(span, span)));
}

float StencilDigit(float2 p, uint digit)
{
    float2 q = abs(p) - float2(.102, .319);
    float outside = length(max(q, 0)) + min(max(q.x, q.y), 0);
    float rim = abs(outside - .129);
    if (digit == 0) return rim;
    if (digit == 1)
        return min(InkLine(p, float2(.04, -.448), float2(.04, .448)),
                   InkLine(p, float2(.04, .448), float2(-.155, .285)));
    if (digit == 2)
    {
        float top = max(rim, min(.205 - p.y, -.02 - p.x + .8 * (.277 - p.y)));
        float stem = InkLine(p, float2(.231, .196), float2(-.226, -.393));
        return min(top, min(stem, InkLine(p, float2(-.226, -.448), float2(.231, -.448))));
    }
    if (digit == 4)
    {
        float slope = InkLine(p, float2(.078, .448), float2(-.244, -.151));
        return min(slope, min(InkLine(p, float2(-.244, -.151), float2(.232, -.151)),
                         InkLine(p, float2(.133, .152), float2(.133, -.448))));
    }
    if (digit == 7)
        return min(InkLine(p, float2(-.238, .448), float2(.232, .448)),
                   InkLine(p, float2(.232, .448), float2(-.146, -.448)));
    float middle = InkLine(p, float2(-.167, 0), float2(.167, 0));
    if (digit == 3)
        return min(max(rim, min(-p.x, .282 - abs(p.y))),
                   InkLine(p, float2(-.073, 0), float2(.212, 0)));
    if (digit == 5)
    {
        float left = InkLine(p, float2(-.208, .448), float2(-.208, 0));
        float low = max(rim, max(p.y, min(-p.x, .277 + p.y)));
        return min(min(left, middle), min(low,
            InkLine(p, float2(-.208, .448), float2(.225, .448))));
    }
    if (digit == 6) rim = max(rim, min(p.x, min(p.y, .241 - p.y)));
    if (digit == 9) rim = max(rim, min(-p.x, min(-p.y, .241 + p.y)));
    return min(rim, middle);
}

float PlateInk(float2 uv, float serial)
{
    float2 p = float2((uv.x - .59) * 4.31, (uv.y - .5) * 1.45);
    float w = max(.002, length(fwidth(p)) * .41);
    float place = clamp(floor(p.x + 1.5), 0, 2);
    // Exact integer digits on Metal. A floating remainder can fall just
    // off the integer and miss every glyph comparison except the fallback.
    uint fleet = (uint)serial + 1u;
    uint digit = (place == 0 ? fleet / 100u : place == 1 ? fleet / 10u : fleet) % 10u;
    float distanceToInk = StencilDigit(float2((p.x - place + 1) * .71, p.y), digit);
    float ink = 1 - smoothstep(.067 - w, .067 + w, distanceToInk);
    float mark = abs(uv.x - .126) - .047;
    float cut = abs(uv.y + (uv.x - .126) * 2 - .5) - .065;
    float flag = max(max(mark, -cut), abs(uv.y - .5) - .352);
    float stripes = 1 - smoothstep(-.22 * w, .22 * w, flag);
    return lerp(max(ink, stripes), .24, smoothstep(.11, .34, w));
}

float3 WalkerHaze(float3 color, float3 world, float3 view, float3 sunlight)
{
    // A fitted weapon, its carrier and its reflection share the same
    // column of air. Other scenes supply their own light direction.
    float3 result = color;
    if (_ValleySun.w > .5)
        result = AerialPerspective(color, world, view, 1);
    else
        result = LowlandPerspective(color, distance(world, _WorldSpaceCameraPos),
                                    max(0, _WorldSpaceCameraPos.y), view, sunlight);
    return result;
}

struct FinishData
{
    float3 paint;
    float3 normal;
    float metal;
    float roughness;
    float visibility;
    float emission;
    float weatherGrain;
};

void WalkerWeather(WalkerVarying i, inout FinishData f)
{
    // Respect inspection, lenses, illuminated elements, badges and
    // ownership stripes at every detail tier. Lower rigid parts carry
    // rain-darkened road dirt through the stride in rest coordinates.
    float kind = round(i.detail.y);
    UNITY_BRANCH if (_ValleySun.w > .5 && _RidgeClimate.y > .001 && f.emission == 0 &&
        i.surface.z == 0 && (kind < 3 || kind == 6 || kind == 7))
    {
        float leg = 1-smoothstep(.04,.57,i.local.y+.16*(.5-f.weatherGrain));
        float soil = leg*((kind == 2 || kind == 6) ? .69 : .39);
        RidgeWeatherCoat(i.world.y,f.normal.y,RidgeOpenSky(i.world),f.weatherGrain,soil,
            f.paint,f.metal,f.roughness);
    }
}

// The volume behind a real spherical element, seen through its physical rim.
// Eye displacement is measured in the lens plane. The pupil shifts with the
// viewing direction, while reflected highlights come from the scene cubemap.
float3 LensInterior(WalkerVarying i, float3 v, float3 n)
{
    float2 uv = i.detail.zw;
    float2 du = ddx(uv), dv = ddy(uv);
    float3 dx = ddx(i.world), dy = ddy(i.world);
    float hand = sign(du.x * dv.y - du.y * dv.x);
    float3 s = SafeNormalize((dx * dv.y - dy * du.y) * hand);
    float3 t = SafeNormalize((dy * du.x - dx * dv.x) * hand);
    float3 axis = SafeNormalize(n - .552 * (uv.x * s + uv.y * t));
    float2 slope = float2(dot(s, v), dot(t, v)) / max(.54, dot(axis, v));
    // The retaining ring sits just behind the glass. The aperture moves farther
    // across it when viewed obliquely. The outer crown still reflects the probe.
    float2 aperture = uv - .32 * slope;
    float r = length(aperture);
    float ring = length(uv - .093 * slope);
    float edge = max(.012, .53 * fwidth(r));
    float pupil = smoothstep(.326 - edge, .326 + edge, r);
    float opening = 1 - smoothstep(.701 - edge, .701 + edge, ring);
    float rim = 1 - smoothstep(.013, .024 + edge, abs(ring - .765));
    float shoulder = 1 - smoothstep(.021, .04 + edge, abs(r - .397));
    float3 coating = lerp(float3(.024, .236, .263), float3(.107, .083, .159),
                          pow(1 - saturate(dot(n, v)), .72));
    float transmission = saturate(.87 - .53 * aperture.y - .31 * r);
    float3 iris = coating * (.15 + transmission) * pupil;
    iris += float3(.086, .112, .105) * shoulder;
    float3 barrel = float3(.229, .163, .088) * rim * saturate(.8 - .62 * uv.y);
    return .005 + (iris * opening + barrel) * (1 - smoothstep(.81, 1, length(uv)));
}

// The existing hatch, screw seats and work lamp seals interrupt the painted
// skins. Distances are relative to their mounting faces in the unposed mesh.
float WalkerSealDistance(float2 offset, float2 halfSize, float radius)
{
    float2 q = abs(offset) - halfSize + radius;
    return abs(length(max(q, 0)) + min(max(q.x, q.y), 0) - radius);
}

float WalkerDeposits(float3 p)
{
    float gap = 1;
    if (p.y > 1.23)
    {
        // Instrument hood, hatch and four captive bolts.
        float hatch = WalkerSealDistance(p.xz - float2(.044, .362), float2(.1345, .115), .032);
        float bolt = abs(length(abs(p.xz - float2(0, .416)) - float2(.205, .145)) - .008);
        gap = min(hatch, bolt) + abs(p.y - 1.248);
    }
    else if (p.y > 1.03)
    {
        float pivot = abs(length(p.yz - float2(1.116, .318)) - .067) + abs(abs(p.x) - .229);
        gap = min(pivot, abs(p.y - 1.201));
    }
    else if (abs(p.x) > .285)
    {
        // Retaining clips and upper sockets on the four mudguards.
        float2 top = float2(abs(p.x) - .469, abs(abs(p.z) - .319) - .142);
        float bolt = abs(length(top) - .009) + abs(p.y - .932);
        float2 bracket = float2(abs(abs(p.z) - .319) - .131, p.y - .886);
        float seat = WalkerSealDistance(bracket, float2(.0155, .041), .005) + abs(abs(p.x) - .504);
        float2 marker = float2(abs(p.x) - .395, p.y - .88);
        float surround = WalkerSealDistance(marker, float2(.0595, .0215), .017) + abs(abs(p.z) - .503);
        gap = min(min(bolt, seat), surround);
    }
    else if (p.z > .512)
    {
        float2 lamp = float2(abs(p.x) - .193, p.y - .879);
        gap = WalkerSealDistance(lamp, float2(.058, .0205), .01) + abs(p.z - .5415);
    }
    return 1 - smoothstep(.001, .017, gap);
}

// Keep every mark fixed to the part, including through the stride. Use Unity's
// hash once per cell to vary position, shape, run length and pressure.
float4 WalkerCell(float2 tile)
{
    uint bits = JenkinsHash((uint2)(int2)floor(tile));
    return float4(bits & 255u, (bits >> 8u) & 255u, (bits >> 16u) & 255u, bits >> 24u) / 255.0;
}

float2 WalkerScars(float2 plane, float pixel, float fleck)
{
    // An occasional dragged line, 0.5–1.8 mm wide. Integrate its coverage as
    // it passes below pixel width instead of leaving bright one-pixel dashes.
    float2 tile = plane / float2(.123, .076);
    float4 pen = WalkerCell(tile);
    float2 p = (frac(tile) - .5) * float2(.123, .076);
    p += (pen.xy - .5) * float2(.025, .023);
    float span = .008 + .036 * pen.z;
    float run = saturate(1 - abs(p.x) / span);
    float width = (.00026 + .00064 * pen.w) * saturate(run * 4);
    float off = abs(p.y + p.x * (pen.x - .5) * .97 + .00074 * (fleck - .5));
    float score = 1 - smoothstep(max(0, width - pixel * .55), width + pixel * .55, off);
    score *= saturate(2 * width / pixel) * smoothstep(.23, .61, pen.y);

    // Small irregular flakes in clusters. The scan breaks up each perimeter.
    float2 chips = plane / float2(.021, .017);
    float4 flake = WalkerCell(chips);
    float2 q = (frac(chips) - .5 + (flake.xy - .5) * .42) * float2(.021, .017);
    q.x += q.y * (flake.y - .5);
    float extent = .0006 + .0034 * flake.z * flake.z + .00145 * (fleck - .5);
    float loss = 1 - smoothstep(extent - pixel * .52, extent + pixel * .52, length(q * float2(.87, 1.24)));
    loss *= smoothstep(.71, .91, flake.w) * saturate(2 * extent / pixel);
    return float2(score, loss) * (1 - smoothstep(.004, .013, pixel));
}

void FinishWalker(WalkerVarying i, float3 v, inout FinishData f)
{
    float3 local = i.local.xyz;
    float kind = round(i.detail.y);
    if (kind == 3)
    {
        f.paint = LensInterior(i, v, f.normal);
        f.roughness = .094 + .082 * smoothstep(.72, 1, length(i.detail.zw));
        return;
    }
    if (kind == 8)
    {
        // Dark annulus, amber reflector, white-hot centre. The curved
        // normal above supplies view-dependent highlights from URP.
        float radius = length(i.detail.zw);
        float core = 1 - smoothstep(.08, .30, radius);
        float halo = 1 - smoothstep(.18, .78, radius);
        float ring = smoothstep(.69, .76, radius) * (1 - smoothstep(.76, .86, radius));
        f.paint = lerp(float3(.058,.015,.002), float3(.68,.147,.006), halo);
        f.paint += ring * float3(.084,.032,.008) + core * float3(.30,.36,.13);
        f.emission = .08 + 1.72 * halo + 6.5 * core;
        f.roughness = .135 + .16 * smoothstep(.74, 1, radius);
        return;
    }
    if (_HeavyFinish > .5 && _StripeTint.a < .5 && f.emission > 0 && f.paint.b > f.paint.r)
    {
        // The blue insert is set behind the physical return. Preserve
        // a dark reveal behind the lip, with richer light in the well.
        float well = 1 - smoothstep(.624, .654, local.z);
        f.paint = float3(.003, .028, .28);
        f.emission = .29 + .47 * well;
        f.roughness = .185;
        return;
    }
    // Protect the lamp glass, indicator output and readable lettering.
    if (f.emission != 0 || f.roughness < .145)
        return;
    if (kind == 4)
    {
        float ink = PlateInk(i.detail.zw, i.identity.x);
        f.paint = lerp(f.paint, float3(.021, .031, .034), ink);
        return;
    }
    if (kind == 5)
    {
        float diagonal = i.detail.z * 5 + i.detail.w * .63;
        float blur = min(.249, fwidth(diagonal) * .51);
        float bands = smoothstep(.24 - blur, .26 + blur, abs(frac(diagonal) - .5));
        f.paint = lerp(f.paint, float3(.025, .029, .028), bands);
        return;
    }
    if (kind == 6)
    {
        float ribs = i.detail.z * 169.0 + i.detail.w * .32;
        float grooves = .5 + .5 * cos(2.0 * PI * ribs);
        f.paint *= 1 - .45 * grooves * (1 - smoothstep(.17, .63, fwidth(ribs)));
    }

    // Both layers use the existing linearized scan and mip chain. Keep the
    // large features in metres. On machined parts stretch the fine layer
    // around the shaft, with a tighter pitch across the direction of travel.
    float3 weight = ComputeTriplanarWeights(normalize(i.rest.xyz));
    float seed = i.identity.y;
    float2 bias = frac(float2(.173 + seed, .473 + seed * 2.37));
    float3 coarse;
    coarse.x = SAMPLE_TEXTURE2D(_Wear, sampler_Wear, local.zy * .93 + bias).g;
    coarse.y = SAMPLE_TEXTURE2D(_Wear, sampler_Wear, local.xz * .93 + bias).g;
    coarse.z = SAMPLE_TEXTURE2D(_Wear, sampler_Wear, local.xy * .93 + bias).g;
    float machined = smoothstep(.58, .82, f.metal);
    float2 grainScale = lerp(float2(3.81, 3.81), float2(14.1, .69), machined);
    float3 fine;
    fine.x = SAMPLE_TEXTURE2D(_Wear, sampler_Wear, local.yz * grainScale + bias.yx).r;
    fine.y = SAMPLE_TEXTURE2D(_Wear, sampler_Wear, local.xz * grainScale + bias.yx).r;
    fine.z = SAMPLE_TEXTURE2D(_Wear, sampler_Wear, local.xy * grainScale + bias.yx).r;
    float film = saturate((dot(weight, coarse) - .034) * 13.6);
    float fleck = saturate((dot(weight, fine) - .051) * 12.5);
    float grain = fleck - .48;
    f.weatherGrain = saturate(.72*(1-film)+.28*fleck);

    float enamel = (kind == 1 || kind == 7) ? 1 : 0;
    float rubber = (kind == 2 || kind == 6) ? 1 : 0;
    float age = _StripeTint.a;
    float grit = saturate((.76 - local.y) * 1.41);
    float raised = saturate(i.detail.x);
    float2 scars = 0;
    if (enamel + machined > 0)
    {
        float2 plane = weight.x > .5 ? local.zy : (weight.y > .5 ? local.xz : local.xy);
        float2 angled = float2(.939 * plane.x + .344 * plane.y, .939 * plane.y - .344 * plane.x);
        float pixel = max(.0001, .5 * (length(ddx(local)) + length(ddy(local))));
        // Fade scored marks near a projection change on curved corners.
        float flatness = smoothstep(.52, .83, max(weight.x, max(weight.y, weight.z)));
        scars = WalkerScars(angled + bias, pixel, fleck) * flatness;
    }

    float recess = smoothstep(.08, .75, 1 - i.color.a);
    float seal = kind == 7 ? WalkerDeposits(local) : 0;
    float shelter = saturate(recess + seal);
    float grease = shelter * saturate(.22 + .52 * (1 - film) + .31 * grain);
    float powder = saturate(.045 + grit * (.17 + .26 * fleck) + .083 * recess);
    powder *= 1 - grease;
    // Frequent contact exposes the dark primer first, then narrow lands of
    // bare alloy. Keep the orange field intact between isolated flakes.
    float stress = .67 * raised + .38 * fleck + .33 * film + .092 * age + .065 * grit;
    float edge = smoothstep(.911, 1.16, stress);
    float chip = scars.y * saturate(.31 + .47 * age + .55 * raised + .37 * grain);
    float cut = scars.x * (.60 + .37 * age);
    float damage = enamel * saturate(max(edge, chip) + cut);
    float plate = _HeavyFinish * enamel * (1 - i.surface.z);
    float iron = plate * age;
    // Break up the chamfers with the existing scan. Keep intact areas of
    // glaze between isolated chips and a rubbed land on cast iron.
    float rubbed = raised * smoothstep(.31, .86, film + .28 * grain);
    // Glazed shoulders keep a continuous coating. Restrict exposed
    // primer to isolated impacts where both scan scales coincide.
    float fracture = smoothstep(.63, .96, fleck) * smoothstep(.61, .95, film);
    float chipped = max(rubbed * lerp(.055 + .54 * fracture, .64, age),
                        scars.y * lerp(.36, .82, age) * (.64 + .36 * raised));
    damage = lerp(damage, saturate(chipped + lerp(.22, .47, age) * cut), plate);
    // Chips collect on convex lips. The cast shoulders develop fine
    // buffed patches where a hard edge meets the rough oxide layer.
    float lip = smoothstep(.05, .91, raised);
    float polished = lip * smoothstep(.36, .81, film + .27 * grain);
    float grazingChip = smoothstep(.69, .91, film) * smoothstep(.64, .94, fleck);
    damage = max(damage, plate * grazingChip * (.22 + .57 * lip));
    float glaze = plate * (1-age);
    // Recess dust and chipped paint are different signals. Keep the
    // panel break continuous but restrict losses to isolated flecks.
    float abrasion = 0;
    if (glaze > 0)
    {
        float shellY = .785 + (local.y - .765) / .85;
        float rim = min(abs(shellY-.693),abs(shellY-.774));
        float2 deck = abs(local.xz) / float2(.98, .933);
        float across = min(abs(deck.y-.410),abs(deck.y-.305));
        float gasket = min(max(across,deck.x-.288),max(abs(deck.x-.256),deck.y-.41));
        float jointWear = (1-smoothstep(.001,.006,gasket))*smoothstep(.78,.784,shellY);
        float rolled = (1-smoothstep(.0005,.003,rim))*smoothstep(.05,.13,raised);
        abrasion = max(jointWear,rolled*.42)*glaze;
        float breakUp = smoothstep(.63,.95,film+.46*grain);
        damage = max(.63*damage, abrasion * (.057 + .39*breakUp));
        f.roughness += .13 * jointWear;
    }
    // Scuff the lower corners of the toe blocks. The sheltered upper
    // faces retain their finish and the dark tread stays rubber.
    float scuff = plate * (1 - smoothstep(.028,.092,local.y)) * lip;
    damage = max(damage, scuff * smoothstep(.32,.84,film+.51*grain)*.76);
    float steel = smoothstep(.61, .98, damage);
    float primer = smoothstep(.06, .56, damage);
    float3 undercoat = lerp(float3(.102, .068, .043), float3(.438, .419, .374), steel);
    undercoat = lerp(undercoat, lerp(float3(.048, .032, .019), float3(.337, .249, .163), steel), iron);
    float carbon = enamel * (1 - smoothstep(.13, .24, f.paint.g)) * (1 - i.surface.z);
    // The old ochre fades most where exposed between fasteners.
    float fade = kind == 7 ? age * (.22 + .43 * film) * (1 - shelter) : 0;
    f.paint = lerp(f.paint, float3(.884, .405, .062), fade);
    f.paint *= 1.07 + .32 * carbon + .30 * (film - .43) + .22 * grain + .064 * (seed - .5);
    // The broad faces should read as intact enamel at command distance.
    // Rough cast scales get a stronger grain response than the glaze.
    f.paint *= 1 + iron * (.48 * (film - .43) + .43 * grain);
    // Retain tonal headroom for the sunlit ceramic shoulder.
    f.paint = lerp(min(f.paint, .94 - .23 * glaze), undercoat, primer);
    f.paint *= 1 - glaze*(.14+.28*shelter+.14*raised+.21*(.53-film));
    f.paint *= 1 - .43*abrasion;
    f.paint *= 1 - .12*glaze*smoothstep(.73,.763,local.y);
    f.paint = lerp(f.paint, float3(.211, .165, .119), powder);
    f.paint = lerp(f.paint, float3(.078, .053, .034), grease);
    f.metal = lerp(f.metal, .89, steel) * (1 - powder) * (1 - grease);
    float oxide = iron * saturate(.24 + .66 * polished + .31 * scars.y);
    f.paint = lerp(f.paint, float3(.188, .122, .068), oxide * (.36 + .42 * grain));
    f.metal = lerp(f.metal, .72, oxide);
    // Narrow reflected light on the glaze, broader on abraded areas.
    f.roughness -= plate * lerp(.075 * (1 - damage), .22 * polished, age);
    float brush = machined * (.31 * grain + .09 * scars.x);
    f.roughness -= .14 * scuff;
    f.roughness = clamp(f.roughness + .196 * (film - .48) + .114 * grain + brush +
        .29 * powder - .124 * grease + .073 * primer - .26 * steel, .145, .93);

    if (_HeavyFinish > .5 && age > .5 && machined > .5)
        f.roughness = max(f.roughness, .33);
    // Screen derivatives convert relief in model metres to a world-space normal.
    // No view-locked grain, and no texture sliding as an actuator pivots.
    float height = .00038 * film + (.00023 + rubber * .00025) * grain
                 + .00027 * powder - .00029 * damage - .00012 * machined * scars.x;
    height += iron * (.00066 * film + .00054 * grain - .00041 * damage);
    float3 dx = ddx(i.world), dy = ddy(i.world);
    float3 a = cross(dy, f.normal), b = cross(f.normal, dx);
    float det = dot(dx, a);
    float3 slope = (ddx(height) * a + ddy(height) * b) * sign(det) / max(abs(det), 1e-9);
    f.normal = SafeNormalize(f.normal - slope * rsqrt(1 + 12 * dot(slope, slope)));
}

float3 ProbeReflection(float3 direction, float roughness)
{
    float mip = PerceptualRoughnessToMipmapLevel(roughness, 7u);
    return SAMPLE_TEXTURECUBE_LOD(_CrossingReflection, sampler_CrossingReflection, direction, mip).rgb;
}

half4 WalkerFragment(WalkerVarying i) : SV_Target
{
    float3 v = GetWorldSpaceNormalizeViewDir(i.world);
    float3 n = normalize(i.normalWS);
    float4 coord = TransformWorldToShadowCoord(i.world, false);
    Light sun = GetMainLight(coord, true, false);
    sun.color *= RidgeSunWindow(i.world,sun.direction);
    float keyFade = GetMainLightShadowFade(i.world);
    float shadow = lerp(sun.shadowAttenuation, 1.0, keyFade);
    if (_InspectionMatte > .5)
    {
        // Neutral inspection excludes texture relief, colour, emission, flash,
        // baked occlusion and probe reflections. Preserve actual cast shadows.
        float nl = saturate(dot(n, sun.direction));
        float nh = saturate(dot(n, SafeNormalize(v + sun.direction)));
        float energy = dot(sun.color, float3(.2126, .7152, .0722));
        float gray = .073 + shadow * nl * energy * (.36 + .115 * pow(nh, 42));
        return half4(gray, gray, gray, 1);
    }

    float skyVisibility = RidgeLocalSky(i.world,n,sun.direction,keyFade);
    FinishData f;
    f.paint = i.color.rgb;
    f.normal = n;
    f.metal = i.surface.y;
    f.roughness = i.surface.x;
    f.emission = i.surface.w;
    f.weatherGrain = .5;
    // Ground occlusion uses animated height. A swinging foot leaves the dark
    // contact zone and the landing pad returns to it at the end of each stride.
    float contact = .29 + .71 * smoothstep(.002, .172, i.rest.w);
    f.visibility = i.color.a * contact;
    float3 ambient = lerp(float3(.108, .111, .12), float3(.36, .423, .508), .5 + n.y * .5);
    // Keep Heavy armour, its independent turret and the lamp in the same
    // lighting model. The distant rescue silhouettes retain their cheap path.
    if (i.local.w > 1.5 && _HeavyFinish < .5)
    {
        WalkerWeather(i,f);
        RidgeScar(i.local.xyz,_RidgeScar,i.identity.z,f.paint,f.metal,f.roughness);
        if (_ValleySun.w > .5)
        {
            ambient = RidgeDome(ambient,n,sun.color,sun.direction,shadow,1);
            sun.color *= RidgeBeam();
        }
        ambient *= RidgeDiffuseAccess(skyVisibility,f.paint,f.metal);
        float3 returnSky = RidgeEquipmentSky(f.paint,n.y,f.emission,skyVisibility*f.visibility);
        ambient = RidgeEquipmentDiffuse(ambient,returnSky,f.metal);
        float3 tactical = f.paint * (ambient * RidgeSkyFill(i.world,n) + sun.color * saturate(dot(n, sun.direction)) * shadow);
        return half4(WalkerHaze(tactical, i.world, v, sun.direction), 1);
    }
    // At reduced size retain the broad finish response without the
    // six wear samples, scratches or relief. Use the same nominal glaze
    // and oxide as FinishWalker with the grain at its neutral value.
    if (_HeavyFinish > .5 && i.local.w > .5 && i.detail.y == 1)
    {
        float age = _StripeTint.a;
        float3 glaze = min(f.paint * 1.07, .71) * .86 *
                       (1 - .12 * smoothstep(.73, .763, i.local.y));
        float3 iron = f.paint * (1.07 + .32);
        f.paint = lerp(glaze, iron, age);
        f.roughness -= .075 * (1 - age);
    }
    if (i.local.w < .5 || i.detail.y == 8)
    {
        FinishWalker(i, v, f);
        f.roughness = 1 - GeometricNormalFiltering(1 - f.roughness, f.normal, .121, .251);
        float3 diffuseProbe = lerp(ProbeReflection(f.normal, 1), clamp(SampleSH(f.normal),.064,.9), .52);
        ambient = lerp(ambient, diffuseProbe, .52);
    }

    WalkerWeather(i,f);
    if (f.emission == 0 && i.detail.y != 8)
        RidgeScar(i.local.xyz,_RidgeScar,i.identity.z,f.paint,f.metal,f.roughness);

    // This single instanced mesh carries many material finishes. Feed each one
    // into URP Lit's metallic workflow and use the supplied filtered valley probe.
    BRDFData brdf = InitializeBRDFData(f.paint, f.metal, half3(0, 0, 0),
                                      1 - f.roughness, 1, false, false);
    float3 reflected = reflect(-v, f.normal);
    float3 reflection = ProbeReflection(reflected, f.roughness);
    // A low camera sees dark asphalt through downward reflections rather
    // than the far mountains. The warm road and cool water return diffuse
    // light to the underside without adding a light attached to the walker.
    float onBridge = 1-smoothstep(8,13,abs(i.world.x));
    float3 bounce = lerp(float3(.204,.158,.109),float3(.08,.17,.188),onBridge);
    // The diffuse cube is the global sky. Both detail paths must
    // lose its covered lobe before the separate ground return.
    if (_ValleySun.w > .5)
    {
        ambient = RidgeDome(ambient,f.normal,sun.color,sun.direction,shadow,1);
        sun.color *= RidgeBeam();
    }
    float openSky = RidgeSkyFill(i.world,f.normal);
    ambient *= openSky;
    ambient *= RidgeDiffuseAccess(skyVisibility,f.paint,f.metal);
    if (_ValleySun.w > .5)
        reflection *= RidgeSkySpecular(skyVisibility * openSky,f.roughness,reflected.y);
    ambient += bounce * saturate(.65-.65*f.normal.y);
    reflection = lerp(reflection, bounce, .46*smoothstep(.07,.79,-reflected.y));
    float3 equipmentSky = RidgeEquipmentSky(f.paint,f.normal.y,f.emission,openSky*skyVisibility);
    ambient = RidgeEquipmentDiffuse(ambient,equipmentSky,f.metal);
    reflection = RidgeEquipmentReflection(reflection,equipmentSky,reflected.y);
    half fresnel = Pow4(1 - saturate(dot(f.normal, v)));
    float3 color = EnvironmentBRDF(brdf, ambient, reflection, fresnel) * f.visibility;
    sun.shadowAttenuation = shadow;
    color += LightingPhysicallyBased(brdf, sun, f.normal, v, true, false);
    #if defined(_ADDITIONAL_LIGHTS)
    InputData inputData = (InputData)0;
    inputData.positionWS = i.world;
    inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(i.positionCS);
    #if USE_CLUSTER_LIGHT_LOOP
    [loop] for (uint lightIndex = 0; lightIndex < min(URP_FP_DIRECTIONAL_LIGHTS_COUNT, MAX_VISIBLE_LIGHTS); ++lightIndex)
    {
        CLUSTER_LIGHT_LOOP_SUBTRACTIVE_LIGHT_CHECK
        Light lamp = GetAdditionalLight(lightIndex, i.world, half4(1,1,1,1), true);
        lamp.color *= skyVisibility;
        color += LightingPhysicallyBased(brdf, lamp, f.normal, v, _ValleySun.w < .5, false);
    }
    #endif
    uint lights = GetAdditionalLightsCount();
    LIGHT_LOOP_BEGIN(lights)
        Light lamp = GetAdditionalLight(lightIndex, i.world, half4(1,1,1,1), true);
        if (lamp.distanceAttenuation > 0.0001)
            color += LightingPhysicallyBased(brdf, lamp, f.normal, v, true, false);
    LIGHT_LOOP_END
    #endif
    if (f.emission < 0)
    {
        float t = frac(_FieldTime * .74 + i.identity.y);
        float dt = min(abs(t - .08), abs(t - .26));
        f.emission = -f.emission * (1.0 - .93 * smoothstep(.025, .064, dt));
    }
    color += f.paint * f.emission;
    // Output scene-linear radiance. The camera handles exposure and tonemapping.
    return half4(WalkerHaze(color, i.world, v, sun.direction), 1);
}
#endif
