"""Guard ValleySurface before paying for a player build. These are source spaces.
Unity's build log still owns the retained counts and strict matching needs a player.
"""
from pathlib import Path
import json
import math
import re
import unittest

PROJECT = Path(__file__).resolve().parents[1]
SHADER = PROJECT / 'Assets/Valley/Resources/Valley/ValleySurface.shader'
URP = 'com.unity.render-pipelines.universal'
# URP 17.7.0 ShaderKeywordStrings. A renamed or missing keyword can keep
# the same variant count while losing the exact pass used by the renderer.
KEYWORDS = {
    'Valley': set("""
        _ADDITIONAL_LIGHTS _CLUSTER_LIGHT_LOOP _ADDITIONAL_LIGHT_SHADOWS
        _REFLECTION_PROBE_BLENDING _REFLECTION_PROBE_BOX_PROJECTION _REFLECTION_PROBE_ATLAS
        _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
        _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
    """.split()),
    'ShadowCaster': {'_CASTING_PUNCTUAL_LIGHT_SHADOW'},
    'DepthOnly': set(),
    'DepthNormals': {'_GBUFFER_NORMALS_OCT', '_WRITE_RENDERING_LAYERS'},
    'MotionVectors': set(),
    'ParcelSurvey': set(),
}
# DOTS.hlsl adds a global multi_compile axis to both stages for GPU
# Resident Drawer. Plant indirect remains a separate local vertex axis.
# These are source products before Unity strips unsupported combinations.
BUDGET = {'Valley': (32, 5120), 'ShadowCaster': (16, 4), 'DepthOnly': (8, 4),
          'DepthNormals': (8, 16), 'MotionVectors': (8, 4), 'ParcelSurvey': (1, 1)}
INDIRECT = 'CROSSING_PLANT_INDIRECT'
DOTS = f'"Packages/{URP}/ShaderLibrary/DOTS.hlsl"'
LAYERS = f'"Packages/{URP}/ShaderLibrary/RenderingLayers.hlsl"'
INCLUDES = {
    DOTS: ('multi_compile', ['_', 'DOTS_INSTANCING_ON']),
    LAYERS: ('multi_compile_fragment', ['_', '_WRITE_RENDERING_LAYERS']),
}


def verify(source):
    source = re.sub(r'/\*.*?\*/|//[^\n]*', '', source, flags=re.S).replace('\\\n', ' ')
    shared = '\n'.join(re.findall(r'\bHLSLINCLUDE\b(.*?)\bENDHLSL\b', source, re.S))
    programs = re.findall(r'\bName\s+"([^"]+)"(.*?)\bENDHLSL\b', source, re.S)
    for name, budget in BUDGET.items():
        bodies = [body for label, body in programs if label == name]
        if len(bodies) != 1:
            raise ValueError(f'{name} pass missing or repeated')
        words, vertex, fragment = set(), [], []
        plants = name != 'ParcelSurvey'
        required = {DOTS} if plants else set()
        if name == 'DepthNormals':
            required.add(LAYERS)
        local = targets = instancing = 0
        for line in re.findall(r'^\s*#\s*(pragma|include_with_pragmas)\s+([^\n]+)', shared + '\n' + bodies[0], re.M):
            directive, content = line
            kind, *choices = content.split()
            if directive == 'include_with_pragmas':
                if kind not in required or choices:
                    raise ValueError(f'{name} review included keyword groups in {kind}')
                required.remove(kind)
                kind, choices = INCLUDES[kind]
            if kind == 'target' and INDIRECT in choices:
                if choices != ['4.5', INDIRECT]:
                    raise ValueError(f'{name} changed indirect target')
                targets += 1
            if not kind.startswith(('multi_compile', 'shader_feature', 'skip_variants', 'dynamic_branch')):
                continue
            if kind == 'multi_compile_instancing' and not choices:
                instancing += 1
                vertex.append(2)
                fragment.append(2)
            elif kind == 'multi_compile_local_vertex' and choices == ['_', INDIRECT]:
                local += 1
                vertex.append(2)
            elif kind in ('multi_compile', 'multi_compile_vertex', 'multi_compile_fragment') and choices[:1] == ['_']:
                words.update(choices[1:])
                if kind != 'multi_compile_fragment':
                    vertex.append(len(choices))
                if kind != 'multi_compile_vertex':
                    fragment.append(len(choices))
            else:
                raise ValueError(f'{name} review pragma {kind}')
        if required:
            raise ValueError(f'{name} missing required pragma includes {sorted(required)}')
        if instancing != int(plants):
            raise ValueError(f'{name} changed instancing axis')
        if local != targets or local != int(plants):
            raise ValueError(f'{name} changed indirect axis or target')
        actual = math.prod(vertex), math.prod(fragment)
        if actual != budget:
            raise ValueError(f'{name} variant space changed from {budget} to {actual}')
        expected = KEYWORDS[name] | ({'DOTS_INSTANCING_ON'} if plants else set())
        if words != expected:
            raise ValueError(f'{name} changed URP keywords {sorted(words ^ expected)}')


class PublicReflectionInputs(unittest.TestCase):
    # Parcel paving reads the current public roof bounds even in dry weather.
    # The Editor's CaptureSurvey controls start inside the capture. This cheap
    # check covers the caller until that boundary moves or the shader drops
    # the dependency. The player still proves the values bound at each face.
    @staticmethod
    def check_order(source):
        code = re.sub(r'/\*.*?\*/|//[^\n]*', '', source, flags=re.S)
        body, = re.findall(r'^        public void Present\(DuelView\? match\b(.*?)^        }', code, re.M | re.S)
        calls = re.findall(r'\b(?:valley\.BindSurvey|weather\.BindCourts|PresentReflections|weather\.Present)\([^;]*?\);',
                           re.sub(r'\s+', '', body))
        if calls != ['valley.BindSurvey(match);', 'weather.BindCourts(valley.PublicCourts);',
                     'PresentReflections(capture);', 'weather.Present(lighting.Conditions,Lens,workload.Rain,EffectsDetail);']:
            raise ValueError(f'Review reflection survey bindings and order {calls}')

    def test_current_courts_before_capture(self):
        source = (PROJECT / 'Assets/Client/RidgeField.cs').read_text()
        self.check_order(source)
        bind = 'weather.BindCourts(valley.PublicCourts);'
        capture = 'PresentReflections(capture);'
        missing = source.replace(bind, '')
        for bad in (missing, missing.replace(capture, capture + bind),
                    source.replace(bind, f'/*{bind}*/ weather.BindCourts(null);'),
                    source.replace(bind, bind + bind)):
            with self.assertRaisesRegex(ValueError, 'reflection survey'):
                self.check_order(bad)


    # A copied water elevation can agree today and drift on a new survey.
    # Check the few CPU-to-material boundaries before the Metal air probe.
    # Revisit with the river owner if the planar mirror or mesh inputs change.
    def test_shared_water_plane(self):
        assets = PROJECT / 'Assets'
        terms = {
            'Valley/ValleyFall.cs': ('const float Water = RidgeCoast.Water * .001f;',),
            'Valley/RiverBanks.cs': ('new Vector3(cross,ValleyFall.Water,down)',),
            'Valley/ValleySea.cs': ('new Vector3(worldX,ValleyFall.Water,',),
            'Client/RiverMirror.cs': ('new Vector3(0,ValleyFall.Water,4)', 'new Vector3(0,ValleyFall.Water,0)',
                                      'new Vector4(mirror.x,mirror.y,mirror.z,ValleyFall.Water)',
                                      '2 * ValleyFall.Water - origin.y'),
            'Client/RidgeShroud.cs': ('mist.SetFloat("_WaterLevel",ValleyFall.Water);',),
            'Valley/Resources/Valley/RidgeShroud.shader': ('(eye.y - _WaterLevel)/(eye.y - world.y)',),
            'Client/RidgeFleetView.cs': ('const float Water = ValleyFall.Water;', 'spray.SetFloat("_Waterline",Water);'),
            'Resources/RidgeWhitewater.shader': ('world.y-_Waterline',),
        }
        for name, bindings in terms.items():
            code = re.sub(r'/\*.*?\*/|//[^\n]*|\s+', '', (assets / name).read_text(), flags=re.S)
            required = [''.join(term.split()) for term in bindings]
            def check(text):
                if any(text.count(term) != 1 for term in required):
                    raise ValueError(f'Missing or repeated water plane binding in {name}')
            with self.subTest(file=name):
                check(code)
                for term in required:
                    with self.assertRaisesRegex(ValueError, 'water plane'):
                        check(code.replace(term, ''))
                if name == 'Valley/ValleyFall.cs':
                    for stale in ('-4f', 'RidgeCoast.Water*.01f'):
                        with self.assertRaisesRegex(ValueError, 'water plane'):
                            check(code.replace('RidgeCoast.Water*.001f', stale))

    # The two stone writers encode opposite signs. Check the shared finish and
    # both rain consumers before a Watch build. Revisit if the vertex payload
    # changes. The player still owns the transmission and visible edge checks.
    def test_submerged_stone(self):
        def code(text):
            return re.sub(r'/\*.*?\*/|//[^\n]*|\s+', '', text, flags=re.S)
        valley = PROJECT / 'Assets/Valley'
        self.assertIn('newVector4(gap,1,h-water,21)', code((valley/'ValleyCoast.cs').read_text()))
        self.assertIn('newVector4(0,0,Water-p.y,22)', code((valley/'RidgeBanks.cs').read_text()))
        def check(source):
            body = code(source)
            shore = body.partition('abs(i.edges.w-21)<.1)')[2].split('elseif(_Surface<.5', 1)[0]
            stone = body.partition('abs(i.edges.w-22)<.1)')[2].split('}', 1)[0]
            if ('floattidalImmersion=0;' not in body or
                not re.search(r'roughness=lerp\(roughness,[^,]+,immersed\);returnimmersed;', body) or
                'tidalImmersion=SubmergedStone(-i.edges.z,roughness);' not in shore or
                'floatimmersed=SubmergedStone(i.edges.z,roughness);' not in stone or
                'floatskyAccess=RidgeOpenSky(i.world)*(1-tidalImmersion);' not in body or
                'waterAccess=courtExposure<0?skyAccess:courtExposure;' not in body or
                '*(top*skyAccess*_RidgeClimate.y)*paved;' not in body):
                raise ValueError('Review submerged stone or rain binding')
        source = SHADER.read_text()
        check(source)
        for old, new in (('SubmergedStone(-i.edges.z', 'SubmergedStone(i.edges.z'),
                         ('SubmergedStone(i.edges.z', 'SubmergedStone(-i.edges.z'),
                         ('return immersed;', 'return 0;'),
                         (' * (1-tidalImmersion)', ''), ('top * skyAccess', 'top')):
            with self.subTest(omitted=old), self.assertRaisesRegex(ValueError, 'submerged stone'):
                check(source.replace(old, new))

    # The Metal probe exercises the same segment function, but cannot detect
    # an omitted production hook. Check this small call chain before a player
    # build. Revisit when URP camera ownership or the shared air path changes.
    @staticmethod
    def mirror_air(rig, mirror, atmosphere):
        def code(text):
            return re.sub(r'/\*.*?\*/|//[^\n]*|\s+', '', text, flags=re.S)
        source = code(rig)
        for event, method, bind in (('beginCameraRendering', 'BeginRendering', 'Begin'),
                                    ('endCameraRendering', 'EndRendering', 'End')):
            body = source.partition('void' + method + '(')[2].partition('privatevoid')[0]
            if (source.count(f'RenderPipelineManager.{event}+={method};') != 1 or
                    source.count(f'RenderPipelineManager.{event}-={method};') != 1 or
                    body.count(f'mirrorAir.{bind}(camera);') != 1):
                raise ValueError(f'Missing or repeated reflected air hook {event}')
        air = code(atmosphere).partition('float3AerialPerspective(')[2]
        if ('Shader.PropertyToID("_RiverAirOrigin")' not in code(mirror) or
                'float4_RiverAirOrigin;' not in code(atmosphere) or
                air.count('ValleyAirColumn(_WorldSpaceCameraPos,positionWS)') != 1 or
                'floatdepth=columnInAir.x;' not in air or 'floataltitude=columnInAir.y;' not in air):
            raise ValueError('Missing reflected air segment in the material')

    def test_mirror_air(self):
        assets = PROJECT / 'Assets'
        files = [(assets / name).read_text() for name in (
            'Client/ViewRig.cs', 'Client/RiverMirror.cs', 'Valley/Resources/Valley/Atmosphere.hlsl')]
        self.mirror_air(*files)
        for index, lost in ((0, 'mirrorAir.Begin(camera);'), (0, 'mirrorAir.End(camera);'),
                            (0, 'endCameraRendering += EndRendering;'), (1, '_RiverAirOrigin'),
                            (2, 'ValleyAirColumn(_WorldSpaceCameraPos,positionWS)'),
                            (2, 'columnInAir.x')):
            changed = files.copy()
            changed[index] = changed[index].replace(lost, '/*' + lost + '*/')
            with self.subTest(lost=lost), self.assertRaisesRegex(ValueError, 'reflected air'):
                self.mirror_air(*changed)

    # Cheap source check for this fixed sky cube and the live Patina binding.
    # The two walker LOD paths and the rider must share public sky loss.
    # Revisit the order if the diffuse cube becomes a local capture. The
    # Editor and the two player cameras still have to exercise the material.
    @staticmethod
    def shared_sky(walker, rider):
        def body(text):
            return re.sub(r'/\*.*?\*/|//[^\n]*|\s+', '', text, flags=re.S)
        shader = body(walker).split('half4WalkerFragment(', 1)[-1]
        tactical = 'f.paint*(ambient*RidgeSkyFill(i.world,n)+sun.color'
        loss = 'floatopenSky=RidgeSkyFill(i.world,f.normal);ambient*=openSky;'
        # The equipment fill reuses this factor. A separate unmasked
        # addition would restore brightness below a reported deck.
        if (tactical not in shader or shader.count(loss) != 1 or shader.count('RidgeSkyFill(') != 2 or
                shader.count('ambient*=openSky;') != 1 or
                shader.count('RidgeEquipmentSky(f.paint,n.y,f.emission,skyVisibility*f.visibility)') != 1 or
                shader.count('RidgeEquipmentSky(f.paint,f.normal.y,f.emission,openSky*skyVisibility)') != 1):
            raise ValueError('Missing or repeated public sky on a walker tier')
        if not (0 <= shader.find('ProbeReflection(f.normal,1)') < shader.find('ambient=lerp(ambient,diffuseProbe,') <
                shader.index(loss) < shader.find('ambient+=bounce') < shader.find('EnvironmentBRDF(brdf,ambient,')):
            raise ValueError('Diffuse sky must include the global cube and exclude ground bounce')
        scope = shader[:shader.index(loss)]
        if scope.count('{') - scope.count('}') != 1:
            raise ValueError('Apply sky outside the detailed finish block')
        rider = body(rider)
        if (rider.count('data.bakedGI=SampleSH(bumped)*RidgeSkyFill(v.world,bumped);') != 1 or
                rider.count('RidgeSkyFill(') != 1):
            raise ValueError('Missing or repeated public sky on the rider')

    # A terrain-only fix leaves moving actors lit below the same bed, or
    # rain on sheltered water. Revisit these cheap binding checks if the
    # shader entry points change. Verify lighting in the packaged player.
    @staticmethod
    def reported_shelter(weather, river, stone, glass, atmosphere):
        # Public sky on equipment must respect reported cover and exclude
        # signed emission, including the walker's negative timed flash.
        def body(text):
            return re.sub(r'/\*.*?\*/|//[^\n]*|\s+', '', text, flags=re.S)
        equipment = body(atmosphere).partition('float3RidgeEquipmentSky(')[2].partition('}')[0]
        for shader, terms in (
            (weather, ('min(ArcadeSky(world,n),DeckLight(world,n))',
                       'float open = DeckRain(world,edgeRange);',
                       'PolygonFormFactor(corners,', 'dot(up,sky)')),
            (river, ('RidgeRainContact(i.world,_ValleySeconds,pixel) * RidgeOpenSky(i.world)',
                     'DeckLight(i.world,n)', 'lerp(deep,shallows,shelf)')),
            (stone, ('float openSky = RidgeSkyFill(i.world,n); ambient *= openSky;',
                     'RidgeSkyFill(', 'ambient *= openSky;',
                     'RidgeEquipmentSky(albedo,n.y,emission,openSky*skyVisibility)')),
            (glass, ('RidgeSkyFill(i.world,n)*max(0, SampleSH(n))',)),
            (equipment, ('saturate(access)', '(emission == 0 ? 1 : 0)')),
        ):
            active = body(shader)
            if any(active.count(''.join(t.split())) != 1 for t in terms):
                raise ValueError('Missing or repeated deck shelter binding')

    def test_reported_shelter(self):
        source = PROJECT / 'Assets/Valley/Resources/Valley'
        files = [(source / name).read_text() for name in
                 ('RidgeWeather.hlsl', 'ValleyRiver.shader', 'ValleySurface.shader', 'RidgeGlass.shader', 'Atmosphere.hlsl')]
        self.reported_shelter(*files)
        for i, lost in ((0, 'DeckRain(world,edgeRange)'), (1, ' * RidgeOpenSky(i.world)'),
                        (1, 'DeckLight(i.world,n)'), (2, 'RidgeSkyFill('), (2, 'ambient *= openSky;'),
                        (2, 'openSky*skyVisibility'), (3, 'RidgeSkyFill('),
                        (4, 'saturate(access)'), (4, 'emission == 0')):
            changed = files.copy()
            changed[i] = changed[i].replace(lost, '')
            with self.subTest(lost=lost), self.assertRaisesRegex(ValueError, 'deck shelter'):
                self.reported_shelter(*changed)

    # Catch a second sun on wet plates before compiling the player. Revisit
    # with RidgeField if another directional joins the clustered bank fill.
    # Actual glint and material response still need opposite player views.
    def test_bank_bounce(self):
        def check(source):
            code = re.sub(r'/\*.*?\*/|//[^\n]*|\s+', '', source, flags=re.S)
            key, _, extra = code.partition('URP_FP_DIRECTIONAL_LIGHTS_COUNT')
            fill, _, local = extra.partition('LIGHT_LOOP_BEGIN(')
            if ('LightingPhysicallyBased(finish,sun,n,v,true,false)' not in key or
                    'LightingPhysicallyBased(finish,lamp,n,v,_FlushDeck<.5,false)' not in fill or
                    'LightingPhysicallyBased(finish,lamp,n,v,true,false)' not in local):
                raise ValueError('Review key, bank bounce and local highlights')

        source = SHADER.read_text()
        check(source)
        for old, new in (('v, _FlushDeck < .5, false', 'v, true, false'),
                         ('v, true, false', 'v, false, false')):
            with self.subTest(change=old), self.assertRaisesRegex(ValueError, 'bank bounce'):
                check(source.replace(old, new))

    def test_shared_sky(self):
        assets = PROJECT / 'Assets'
        walker = (assets / 'Walkers/Resources/WalkerSurface.hlsl').read_text()
        rider = (assets / 'Client/Resources/RidgePatina.shader').read_text()
        self.shared_sky(walker, rider)
        loss = 'ambient *= openSky;'
        before = walker.replace(loss, '').replace('FinishWalker(i, v, f);', loss+' FinishWalker(i, v, f);')
        blend = 'ambient = lerp(ambient, diffuseProbe, .52);'
        detailed = walker.replace(loss, '').replace(blend, blend+loss)
        for name, changed in {
            'before cube': before,
            'detailed only': detailed,
            'missing': walker.replace(loss, '// '+loss),
            'twice': walker.replace(loss, loss+loss),
            'no tactical': walker.replace('ambient * RidgeSkyFill(i.world,n)', 'ambient'),
            'uncovered tactical': walker.replace('skyVisibility*f.visibility', 'f.visibility'),
            'uncovered full': walker.replace('openSky*skyVisibility', 'skyVisibility'),
        }.items():
            with self.subTest(walker=name), self.assertRaisesRegex(ValueError, 'sky'):
                self.shared_sky(changed, rider)
        for name, changed in {
            'missing': rider.replace('*RidgeSkyFill(v.world,bumped)', ''),
            'twice': rider.replace('data.shadowMask=1;', 'data.bakedGI*=RidgeSkyFill(v.world,bumped); data.shadowMask=1;'),
        }.items():
            with self.subTest(rider=name), self.assertRaisesRegex(ValueError, 'rider'):
                self.shared_sky(walker, changed)


class ValleyVariants(unittest.TestCase):
    # ValleyCoast writes a public v15 outcrop weight in dry tag-21 alpha.
    # Protect the receiver before a build. Mesh tests own profile isolation.
    # Revisit with the producer if survey packing or signal lighting changes.
    def test_tidal_exposure(self):
        def check(shader):
            code = re.sub(r'/\*.*?\*/|//[^\n]*|\s+', '', shader, flags=re.S)
            branch = code.partition('elseif(_Surface==1&&_FlushDeck>.5&&abs(i.edges.w-21)<.1){')[2]
            body = branch.partition('elseif(_Surface<.5')[0]
            gate = 'UNITY_BRANCHif(dryTop&&i.color.a>0){'
            head, _, rest = body.partition(gate)
            rock = rest.partition('}')[0]
            if (not head.startswith('emission=0;') or body.count('emission') != 1 or
                    'booldryTop=i.edges.y>.5&&i.edges.z>0;' not in head or
                    body.count('i.color.a') != 2 or 'floatrib=i.color.a*dryShelf;' not in rock or
                    any(key in rock for key in ('clip(', 'discard', 'wetness', 'i.color.rgb'))):
                raise ValueError('Review tidal exposure and coverage')
        source = SHADER.read_text()
        check(source)
        for old, new in (('dryTop && i.color.a > 0', 'i.color.a > 0'),
                         ('i.color.a*dryShelf', 'i.color.g*dryShelf'),
                         ('float rib =', 'emission = i.color.a; float rib ='),
                         ('float rib =', 'clip(i.edges.x); float rib =')):
            with self.subTest(change=new), self.assertRaisesRegex(ValueError, 'tidal exposure'):
                check(source.replace(old, new))

    # ValleySurface is shared by indirect vegetation, pooled fittings and
    # instanced rigid roles. Guard the last group's opt-in before a player
    # build. Revisit with RidgeCollectors if another producer owns a prior
    # pose. Only a requested URP velocity texture can prove actual vectors.
    @staticmethod
    def role_vectors(source):
        code = re.sub(r'/\*.*?\*/|//[^\n]*|\s+', '', source, flags=re.S)
        body = code.partition('Name"MotionVectors"')[2].partition('ENDHLSL')[0]
        if (not re.search(r'_RidgeRoleHistory\("[^"]*",Float\)=0(?![\d.])', code) or
                'return_Surface==3&&' not in code or body.count('o.previousCS=') != 2):
            raise ValueError('Review role motion defaults, coverage and history')
        for term in (
            'Tags{"LightMode"="MotionVectors"}ZWriteOnColorMaskRG',
            '#pragmavertexRoleMotion#pragmafragmentRoleVelocity',
            f'#include"Packages/{URP}/ShaderLibrary/MotionVectorsCommon.hlsl"',
            '#ifdefined(UNITY_INSTANCING_ENABLED)&&!defined(UNITY_DOTS_INSTANCING_ENABLED)&&!defined(CROSSING_PLANT_INDIRECT)',
            'UNITY_DEFINE_INSTANCED_PROP(float,_RidgeRoleHistory)',
            'o.positionCS=float4(0,0,0,-1);#ifdefined(RIDGE_ROLE_INSTANCED)',
            'UNITY_SETUP_INSTANCE_ID(v);floatstate=UNITY_ACCESS_INSTANCED_PROP(RoleHistory,_RidgeRoleHistory);',
            'if(state!=1&&state!=-1)returno;',
            'if(_Surface!=2||_FlushDeck<=.5||_RidgeEquipment<=.5)returno;',
            'Varyingpose=DepthVertex(v);o.positionCS=pose.clip;o.world=pose.world;',
            'o.currentCS=mul(_NonJitteredViewProjMatrix,float4(pose.world,1));',
            'o.previousCS=o.currentCS;if(state==1&&_RidgeScar.w==0&&_RidgeLoss==0)',
            'o.previousCS=mul(_PrevViewProjMatrix,mul(UNITY_PREV_MATRIX_M,float4(v.local,1)));',
            'RidgeCutGround(i.world);RidgeAperture(i.world);',
            'if(i.previousCS.w<=0)return0;',
            'returnfloat4(CalcNdcMotionVectorFromCsPositions(i.currentCS,i.previousCS),0,0);',
        ):
            _, found, body = body.partition(term)
            if not found:
                raise ValueError(f'Review role motion input {term}')

    def test_role_vectors(self):
        material = (PROJECT / 'Assets/Valley/Resources/Valley/RidgeWorks.mat').read_text()
        for term in ('m_EnableInstancingVariants: 1',
                     '_Surface: 2', '_FlushDeck: 1', '_RidgeEquipment: 1'):
            self.assertIn(term + '\n', material)
        self.assertNotIn('motionvectors', material.partition('disabledShaderPasses:')[2].split('m_', 1)[0].lower())
        source = SHADER.read_text()
        self.role_vectors(source)
        start, body = source.split('Name "MotionVectors"')
        for old, new in (('"LightMode"="MotionVectors"', '"LightMode"="Other"'),
                         ('!defined(CROSSING_PLANT_INDIRECT)', '1'),
                         ('state != -1', 'state != 0'),
                         ('_NonJitteredViewProjMatrix', 'UNITY_MATRIX_VP'),
                         ('state == 1', 'true'), ('_RidgeLoss == 0', 'true'),
                         ('UNITY_PREV_MATRIX_M', 'UNITY_MATRIX_M'),
                         ('RidgeAperture(i.world);', ''), ('i.previousCS.w <= 0', 'false'),
                         ('i.currentCS,i.previousCS', 'i.previousCS,i.currentCS')):
            with self.subTest(omitted=old), self.assertRaisesRegex(ValueError, 'role motion'):
                self.role_vectors(start + 'Name "MotionVectors"' + body.replace(old, new, 1))

    def test_source(self):
        packages = json.loads((PROJECT / 'Packages/manifest.json').read_text())
        self.assertEqual(packages['dependencies'][URP], '17.7.0', 'Review URP pragma includes and keyword groups')
        verify(SHADER.read_text())

    def test_required_pass_includes(self):
        source = SHADER.read_text()
        dots = '#include_with_pragmas ' + DOTS
        for name in BUDGET:
            if name == 'ParcelSurvey':
                continue
            start, program = source.split(f'Name "{name}"', 1)
            with self.subTest(name=name), self.assertRaisesRegex(ValueError, f'{name} missing required'):
                verify(start + f'Name "{name}"' + program.replace(dots, '', 1))
        # An inline keyword alone matches the counts but drops URP's target.
        for include, replacement in ((DOTS, '#pragma multi_compile _ DOTS_INSTANCING_ON'),
                                     (LAYERS, '#pragma multi_compile_fragment _ _WRITE_RENDERING_LAYERS')):
            with self.subTest(include=include), self.assertRaisesRegex(ValueError, 'missing required'):
                verify(source.replace('#include_with_pragmas ' + include, replacement, 1))

    def test_unreviewed_or_duplicate_includes(self):
        source = SHADER.read_text()
        dots = '#include_with_pragmas ' + DOTS
        for old, new in ((dots, dots.replace('DOTS.hlsl', 'Other.hlsl')),
                         (dots, dots + ' extra'),
                         (dots, dots + '\n' + dots),
                         ('#pragma vertex SurveyVertex', dots + '\n#pragma vertex SurveyVertex')):
            with self.subTest(change=new), self.assertRaisesRegex(ValueError, 'review included keyword groups'):
                verify(source.replace(old, new, 1))

    def test_dots_and_classic_instancing_are_distinct(self):
        source = SHADER.read_text()
        with self.assertRaisesRegex(ValueError, 'Valley changed instancing axis'):
            verify(source.replace('#pragma multi_compile_instancing',
                                  '#pragma multi_compile _ DOTS_INSTANCING_ON', 1))

    def test_equal_size_stale_keyword(self):
        with self.assertRaisesRegex(ValueError, 'Valley changed URP keywords'):
            verify(SHADER.read_text().replace('_CLUSTER_LIGHT_LOOP', '_FORWARD_PLUS'))

    def test_shared_axis(self):
        with self.assertRaisesRegex(ValueError, 'Valley review pragma'):
            verify(SHADER.read_text().replace('HLSLINCLUDE', 'HLSLINCLUDE\n#pragma shader_feature_local _ EXTRA'))

    def test_indirect_keywords_stay_vertex_only_with_matching_target(self):
        source = SHADER.read_text()
        axis = '#pragma multi_compile_local_vertex _ ' + INDIRECT
        for old, new in ((axis, ''), (axis, axis.replace('vertex', 'fragment')),
                         (axis, axis.replace(INDIRECT, 'UNKNOWN')),
                         ('#pragma target 4.5 '+INDIRECT, '#pragma target 3.5 '+INDIRECT),
                         ('Name "ParcelSurvey"', 'Name "ParcelSurvey"\n'+axis)):
            with self.subTest(change=new), self.assertRaises(ValueError):
                verify(source.replace(old, new, 1))

    def test_accidental_extra_axis(self):
        with self.assertRaisesRegex(ValueError, rf'Valley variant space changed .*{2 * BUDGET["Valley"][1]}'):
            verify(SHADER.read_text().replace('#pragma fragment Fragment',
                                             '#pragma multi_compile_fragment _ EXTRA\n#pragma fragment Fragment'))


if __name__ == '__main__':
    unittest.main()
