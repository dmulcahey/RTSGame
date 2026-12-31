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
    # A missed fallback or a detached proof branch can report an empty
    # cliff even when the river is visible. Check the depth-tested colour
    # path before import. Actual coverage still needs matched Watch pairs.
    def test_receiver_proof(self):
        source = SHADER.with_name('ValleyRiver.shader').read_text()

        def check(shader):
            code = re.sub(r'/\*.*?\*/|//[^\n]*|\s+', '', shader, flags=re.S)
            reflected = code.partition('float3Reflected(')[2].partition('floatFrontDepth(')[0]
            fragment = code.partition('half4Fragment(')[2]
            if ('ZWriteOnZTestLEqualBlendOneZero' not in code or
                    not re.search(r'mirrorShare=0;.*?returnfarSky;.*?mirrorShare=valid\*rolloff;'
                                  r'returnlerp\(farSky,reflected,valid\);', reflected) or
                    'facets*(.5*lee),mirrorShare);' not in fragment or
                    code.count('_RidgeReceiverProof') != 4 or
                    'if(_Sheltered>.5&&_RiverAirOrigin.w==0&&(_RidgeReceiverProof==1||_RidgeReceiverProof==2))'
                    '{floatprojectedWeight=mirrorShare*fresnel*(1-spreadSky)*(1-.93*foam);'
                    'color=.25*(_RidgeReceiverProof-1)*float3(1,mirrorShare>0?1:0,saturate(projectedWeight));}'
                    'returnhalf4(AerialPerspective(color,i.world,v,_Sheltered),1);' not in fragment):
                raise ValueError('Review water receiver proof')

        check(source)
        for lost in ('ZTest LEqual', 'mirrorShare = 0;', 'valid * rolloff', '_RiverAirOrigin.w==0',
                     '_RidgeReceiverProof==1', '(1-spreadSky)', 'mirrorShare>0', 'AerialPerspective(color'):
            with self.subTest(lost=lost), self.assertRaisesRegex(ValueError, 'receiver proof'):
                check(source.replace(lost, '/*' + lost + '*/'))

    # An eager survey also allocates a second upper channel before the
    # first report. Check the owner before import. Revisit with the scene
    # binding boundary or strip layout. Runtime controls own mesh lifetime.
    def test_single_survey_binding(self):
        valley = PROJECT / 'Assets/Valley'
        scene = (valley / 'ValleyScene.cs').read_text()
        river = (valley / 'RiverBanks.cs').read_text()

        def check(owner, strips):
            def compact(source):
                return re.sub(r'/\*.*?\*/|//[^\n]*|\s+', '', source, flags=re.S)

            code = compact(owner)
            channel = compact(strips)
            # The mirror borrows the picker's readable ground. A successful
            # cut and a failed bind must release that loan before detaching
            # the picker. Watershed tiles share the visible mesh with the
            # picker. Release both references before the next survey cooks.
            picker = code.partition('internalstaticvoidDetachPicker(')[2].partition('internalstaticMeshDetachTile(')[0]
            tile = code.partition('internalstaticMeshDetachTile(')[2].partition('privatevoidRetireShelf(')[0]
            retire = code.partition('privatevoidRetireShelf(){')[2].partition('privatevoidBindShelf(')[0]
            # Trace the binding, independent of signed-only diagnostics and
            # extra instrumentation parameters. Runtime fog controls prove
            # the report contents. A reused picker still needs fresh verges.
            bind = code.partition('internalvoidBindSurvey(')[2]
            shelf = code.partition('privatevoidBindShelf(')[2].partition('){')[2]
            dispose, _, release = code.partition('privatevoidReleaseOwned(){')
            dispose = dispose.partition('publicvoidDispose(){')[2]
            def ordered(body, *steps):
                for step in steps:
                    _, found, body = body.partition(step)
                    if not found:
                        return False
                return True

            if (code.count('BindShelf(') != 2 or code.count('DrawWatershed(') != 2 or
                    code.count('DrawWatershed(next);') != 1 or
                    code.count('ValleyTerrain.Cliffs(') != 1 or
                    not ordered(bind, 'boolrebuild=NeedsShelf(shelfMap,layout,chart==null,state!=null);',
                        'boolkeepTerrain=rebuild&&KeepTerrain(shelfMap,layout,chart!=null&&state!=null,'
                        'dockBank?.surface!=null&&northTrees!=null);',
                        'CheckCut(cutFrame,Time.frameCount,Application.isPlaying);',
                        'varpublicMap=layout.DepositGround();try{',
                        'if(keepTerrain){shelfMap=null;RetireVerges();northTrees!.ClearOccupied();'
                        'SurveyWater.PendingCuts=true;PresentAprons(state);observed.Clear();}elseBindShelf(publicMap',
                        'BindDistrict(publicMap);', 'shelfMap=publicMap;}'
                        'catch{shelfMap=null;if(!ValleyComposite.Outstanding)RetireShelf();throw;}',
                        'northTrees?.ClearOccupied();verges?.ClearOccupied();',
                        'northTrees?.Occupied(state,cutting);verges?.Occupied(state,cutting);') or
                    not re.search(r'elseBindShelf\(publicMap(?:,[^;]+)?\);', bind) or
                    'groundCover?.Retire();groundCover=null;verges=null;' not in code or
                    'RetireVerges();northTrees=null;' not in retire or
                    'sample.Field=verges;' not in code or
                    'DrawRooted(plants,masked,northTrees);DrawRooted(plants,masked,verges);' not in code or
                    'verges.AddVerges(ValleyTerrain.Verges(layout,habitat),basin,groundCover);' not in code or
                    code.count('.AddVerges(') != 1 or
                    code.count('RiverBanks.UpperSurface(next,SurveyWater)') != 1 or
                    code.count('RiverBanks.FixedSurfaces(') != 1 or
                    code.count('RiverBanks.Bottom(') != 1 or
                    code.count('DrawOutlet(') != 2 or
                    not ordered(code, 'if(!flushDeck){Draw("Approaches",',
                        'DrawChannel(null,float.PositiveInfinity);',
                        'privatevoidDrawChannel(', 'if(WideRiver!=(map!=null))throw',
                        'boolwet=map==null||map.SouthOutletHalf>0;',
                        'if(wet)DrawOutlet(map,mouth,banks);', 'flow=banks.Bake(WideRiver,flow);',
                        'privatevoidDrawOutlet(',
                        'RiverBanks.FixedSurfaces(map,WideRiver?SurveyWater:FixedWater)',
                        'if(WideRiver)northTiles.Add(current);',
                        'RiverBanks.Bottom(map),fieldStone,false);if(WideRiver)northTiles.Add(bed);',
                        'ValleyTerrain.Cliffs(', 'RidgeBanks.Bars(') or
                    code.count('ValleySea.Build(basin,next,riverMaterial,chart,SurveyWater)') != 1 or
                    code.count('SurveyWater.Clear();') != 2 or
                    code.count('SurveyWater.BindBank(filter,visual,collider,fieldStone);') != 1 or
                    code.count('RetireShelf();') != 2 or
                    not ordered(picker, 'picker.gameObject.activeSelf||!ground||picker.sharedMesh!=ground',
                        'picks.RemoveAll(r=>r.surface==picker);', 'picker.sharedMesh=null;',
                        'if(ground.isReadable)ground.UploadMeshData(true);') or
                    not ordered(tile, 'if(filter.gameObject.activeSelf)throw',
                        'Meshmesh=filter.sharedMesh;',
                        'if(filter.TryGetComponent<MeshCollider>(outvarpicker)&&picker.sharedMesh!=null)'
                        'DetachPicker(picker,mesh,picks);', 'filter.sharedMesh=null;returnmesh;') or
                    'return;' in retire or not ordered(retire,
                        'northTrees=null;SurveyWater.Clear();if(dockBankis{}previous){',
                        'previous.filter.gameObject.SetActive(false);',
                        'DetachPicker(picker,previous.ground,ridges);', 'RetireNative(previous.ground);',
                        'tile.gameObject.SetActive(false);', 'Meshmesh=DetachTile(tile.GetComponent<MeshFilter>(),ridges);',
                        'RetireNative(mesh);', 'northTiles.Clear();') or
                    not shelf.startswith('varretiredBank=dockBank?.surface;RetireShelf();') or
                    not ordered(shelf,
                        'DrawChannel(next,mouth);', 'RiverBanks.UpperSurface(', 'ValleySea.Build(',
                        'ValleyTerrain.Estuary(next,coast,InstallPage,canopy,chart,retiredBank);',
                        'SurveyWater.BindBank(', 'publicvoidDispose()') or
                    # Immediate and idle release share one cleanup. A failed
                    # reader must not enter either path or clear its owners.
                    code.count('ReleaseOwned();') != 2 or code.count('FixedWater.Clear();') != 1 or
                    not ordered(dispose, 'boolheld=initialized&&ValleyComposite.Owns(parcelTint,parcelRelief);',
                        'held|=initialized&&WideRiver&&!lifetime.CanRelease(window,supervised);',
                        'if(held){interrupted=(owned,shelter,waves);',
                        'window.WhenIdle(()=>{if(!lifetime.CanRelease(window,false))return;'
                        'ReleaseOwned();interrupted=null;});return;}',
                        'return;}ReleaseOwned();}') or
                    'return;' in release or not ordered(release,
                        'FixedWater.Clear();SurveyWater.Clear();', 'northTiles.Clear();',
                        'foreach(Objectassetinowned)RetireNative(asset);owned.Clear();') or
                    channel.count('UpperSurface(') != 1 or
                    not re.search(r'FixedSurfaces\(RidgeMap\?\w+,RiverMirror\.Footprint\w+\)', channel)):
                raise ValueError('Review public survey ownership')

        check(scene, river)
        call, = re.findall(r'\bBindShelf\(publicMap\b[^;]*\);', scene)
        diagnostic = re.sub(r'(private void BindShelf\([^)]*)\)', r'\1,bool trace=false)', scene)
        self.assertNotEqual(diagnostic, scene)
        check(diagnostic.replace(call, call[:-2] + ',false);'), river)
        for old, new in (('DrawWatershed(next);', 'DrawWatershed(null);DrawWatershed(next);'),
                         ('DrawWatershed(next);', 'DrawWatershed(RidgeMap.Reference);'),
                         (call, call + call),
                         (call, call.replace('publicMap', 'layout.Survey')),
                         ('layout.DepositGround();', 'layout.Survey;'),
                         ('if(keepTerrain)', 'if(true)'),
                         ('RetireVerges();', ''),
                         ('northTrees!.ClearOccupied();', ''),
                         ('PresentAprons(state);', ''),
                         ('BindDistrict(publicMap);', ''),
                         ('verges.AddVerges(', 'northTrees.AddVerges('),
                         ('verges?.Occupied(state,cutting);', ''),
                         ('sample.Field=verges;', 'sample.Field=northTrees;'),
                         ('DrawRooted(plants,masked,verges);', 'plants.Add(verges);'),
                         ('SurveyWater.Clear();', ''),
                         ('SurveyWater.Clear();', 'SurveyWater.Clear();SurveyWater.Clear();'),
                         ('SurveyWater.BindBank(filter,visual,collider,fieldStone);', ''),
                         ('FixedWater.Clear();\n            SurveyWater.Clear();', 'FixedWater.Clear();'),
                         ('northTrees=null;\n            SurveyWater.Clear();', 'northTrees=null;'),
                         ('SurveyWater.Clear();', 'if(dockBank!=null) SurveyWater.Clear();'),
                         ('var retiredBank=dockBank?.surface;\n            RetireShelf();',
                          'RetireShelf(); var retiredBank=dockBank?.surface;'),
                         ('canopy,chart,retiredBank);', 'canopy,chart,null);'),
                         ('DetachPicker(picker,previous.ground,ridges);', ''),
                         ('picks.RemoveAll(r=>r.surface==picker);', ''),
                         ('picker.sharedMesh=null;', ''),
                         ('ground.UploadMeshData(true);', ''),
                         ('DetachPicker(picker,mesh,picks);', ''),
                         ('filter.sharedMesh=null;', ''),
                         ('DetachTile(tile.GetComponent<MeshFilter>(),ridges)', 'tile.GetComponent<MeshFilter>().sharedMesh'),
                         ('if(held)', 'if(false)'),
                         ('if(!lifetime.CanRelease(window,false)) return;', ''),
                         ('ReleaseOwned();\n                        interrupted=null;', 'interrupted=null;'),
                         ('return;\n            }\n            ReleaseOwned();', '}\n            ReleaseOwned();'),
                         ('RetireShelf();', ''),
                         ('if(!ValleyComposite.Outstanding) RetireShelf();', 'RetireShelf();'),
                         ('RetireShelf();\n            // The new divide',
                          'DrawChannel(next,mouth); RetireShelf();\n            // The new divide'),
                         ('next,SurveyWater)', 'next,null)'),
                         ('chart,SurveyWater)', 'chart,null)'),
                         ('map.SouthOutletHalf>0', 'true'),
                         ('if(wet) DrawOutlet(', 'DrawOutlet('),
                         ('DrawChannel(next,mouth);', 'DrawChannel(null,mouth);'),
                         ('WideRiver ? SurveyWater : FixedWater', 'FixedWater'),
                         ('northTiles.Add(current);', ''),
                         ('northTiles.Add(bed);', ''),
                         ('FixedSurfaces(RidgeMap?', 'FixedSurfaces(bool '),
                         ('yield return Surface(OutletRow',
                          'yield return UpperSurface(RidgeMap.Reference);yield return Surface(OutletRow')):
            self.assertTrue(old in scene or old in river, old)
            with self.subTest(extra=old), self.assertRaisesRegex(ValueError, 'survey ownership'):
                check(scene.replace(old, new), river.replace(old, new))

        # Counts alone still pass when an exit clears its directory too late.
        for clear, destroy in (('SurveyWater.Clear();', 'DetachPicker(picker,previous.ground,ridges);'),
                               ('FixedWater.Clear();\n            SurveyWater.Clear();',
                                'foreach (Object asset in owned) RetireNative(asset);')):
            late = scene.replace(clear, '', 1).replace(destroy, destroy + clear, 1)
            self.assertEqual(late.count('SurveyWater.Clear();'), 2)
            with self.subTest(late=destroy), self.assertRaisesRegex(ValueError, 'survey ownership'):
                check(late, river)

    # The two original crossings were assumed to exist even on a dry shelf.
    # Check the scene owner before building. Geometry and legal observations
    # are exercised in the map and bridge fixtures with their own inputs.
    def test_reported_span_owners(self):
        scene = (PROJECT / 'Assets/Valley/ValleyScene.cs').read_text()
        def check(source):
            code = re.sub(r'/\*.*?\*/|//[^\n]*|\s+', '', source, flags=re.S)
            # A private repair or a breach cannot change the public probe.
            # The live deck, lights, picker and shelter follow that seat.
            if ('if(map==null){varmain=ValleyWorks.Foundations();' not in code or
                    'i/2<layout.Survey.PublicCount&&layout.Survey.Open(i/2)' not in code or
                    'Active(inspection[i],map.Open(i/2))' not in code or
                    'deck.InspectionPoint(side)' not in code or
                    'RiverBanks.InChannel(map,point)' not in code or
                    'RiverBanks.InChannel(map,level)?plane:distance' not in code or
                    'if(survey.DeckSection(crossing)<0)' not in code or
                    'i>=map.SpanCount||map.IsField(i)&&!open&&!site.Built&&bank==0' not in code or
                    'RidgeBridgePermit.EndOf(map,i,actor.X,actor.Y,site.Y,site.FarY)' not in code or
                    'surveyed[span]==permanent' not in code or
                    'SeatSills(i,default,false)' not in code or
                    'boolcoverChanged=shelter!.Pending;' not in code or
                    'boolclear=shelter?.Pending==true;' not in code or
                    'coverChanged|=HidePassage(i)' not in code or
                    'clear|=HidePassage(i);if(clear){shelter!.Begin();shelter.Publish();}inspection.Clear();' not in code or
                    'deck.ScaleAt(j)' not in code or
                    'shelter.Gather(crossings[i],shown[i]?.extension??0,map.PublicSpan(i))' not in code or
                    '(chart??shelfMap).TidalSupport(' not in code or
                    '(chart??shelfMap).TidalSpans' not in code):
                raise ValueError('Review surveyed crossing ownership')
        check(scene)
        for old,new in (('layout.Survey.Open(i/2)', 'layout.Open(i/2)'),
                        ('map.Open(i/2)', 'map.Open(0)'),
                        ('deck.InspectionPoint(side)', 'Vector3.zero'),
                        ('RiverBanks.InChannel(map,level)', 'true'),
                        ('survey.DeckSection(crossing)<0', 'true'),
                        ('map.IsField(i)', 'i>=2'),
                        ('RidgeBridgePermit.EndOf(', 'GuessBank('),
                        ('surveyed[span]==permanent', 'true'),
                        ('SeatSills(i,default,false)', ''),
                        ('clear|=HidePassage(i);', 'clear=HidePassage(i);'),
                        ('coverChanged|=HidePassage(i);', ''),
                        ('bool coverChanged=shelter!.Pending;', 'bool coverChanged=false;'),
                        ('bool clear=shelter?.Pending==true;', 'bool clear=false;'),
                        ('deck.ScaleAt(j)', 'deck.Scale'),
                        ('map.PublicSpan(i)', 'i<2'),
                        ('(chart ?? shelfMap).TidalSpans', 'shelfMap.Survey.TidalSpans')):
            self.assertIn(old,scene)
            with self.subTest(change=old), self.assertRaisesRegex(ValueError, 'crossing ownership'):
                check(scene.replace(old,new))

    # Parcel paving reads the current public roof bounds even in dry weather.
    # The Editor's CaptureSurvey controls start inside the capture. This cheap
    # check covers the caller until that boundary moves or the shader drops
    # the dependency. The player still proves the values bound at each face.
    @staticmethod
    def check_order(source):
        code = re.sub(r'/\*.*?\*/|//[^\n]*', '', source, flags=re.S)
        body, = re.findall(r'^        public void Present\(DuelView\? match\b(.*?)^        }', code, re.M | re.S)
        body = re.sub(r'\s+', '', body)
        calls = re.findall(r'\b(?:valley\.BindSurvey|weather\.BindCourts|CaptureDeck|industry\.Present|weather\.Present)\([^;]*?\);', body)
        # A deferred planting pass must never submit a partial public cube.
        # Capture precedes all viewer-specific industry and weather.
        if ('if(!acquire)plants.Submit();elseif(!plants.Deferred)CaptureDeck(slot,edge);' not in body or
                calls != ['valley.BindSurvey(match);', 'weather.BindCourts(valley.PublicCourts);',
                          'CaptureDeck(slot,edge);', 'industry.Present(match,motion.Groups);',
                          'weather.Present(lighting.Conditions,Lens,workload.Rain,EffectsDetail);']):
            raise ValueError(f'Review reflection survey bindings and order {calls}')

    def test_current_courts_before_capture(self):
        source = (PROJECT / 'Assets/Client/RidgeField.cs').read_text()
        self.check_order(source)
        bind = 'weather.BindCourts(valley.PublicCourts);'
        capture = 'CaptureDeck(slot,edge);'
        missing = source.replace(bind, '')
        for bad in (missing, missing.replace(capture, capture + bind),
                    source.replace(bind, f'/*{bind}*/ weather.BindCourts(null);'),
                    source.replace(bind, bind + bind), source.replace(capture, ''),
                    source.replace(capture, capture + capture),
                    source.replace('!plants.Deferred', 'true'),
                    source.replace(capture, 'industry.Present(match,motion.Groups);' + capture)):
            with self.assertRaisesRegex(ValueError, 'reflection survey'):
                self.check_order(bad)


    # A copied water elevation can agree today and drift on a new survey.
    # Check the few CPU-to-material boundaries before the Metal air probe.
    # Revisit with the river owner if the planar mirror or mesh inputs change.
    def test_shared_water_plane(self):
        assets = PROJECT / 'Assets'
        terms = {
            'Valley/ValleyFall.cs': ('const float Water = RidgeCoast.Water * .001f;',),
            'Valley/ValleyScene.cs': ('stone.SetFloat("_SurveyWater",ValleyFall.Water);',),
            'Valley/Resources/Valley/ValleySurface.shader': ('i.world.y-_SurveyWater;',),
            'Valley/RiverBanks.cs': ('new Vector3(cross,ValleyFall.Water,down)',),
            'Valley/ValleySea.cs': ('new Vector3(worldX,ValleyFall.Water,',),
            'Client/RiverMirror.cs': ('new Vector4(mirror.x,mirror.y,mirror.z,ValleyFall.Water)',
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

    # The rock mesh shares the native bank finish. Keep the opt-in,
    # projection basis and water datum together when the instance layout
    # changes. A player still has to check registration in both directions.
    def test_instanced_rock_contact(self):
        def check(source):
            code = re.sub(r'/\*.*?\*/|//[^\n]*|\s+', '', source, flags=re.S)
            vertex = code.partition('VaryingValleyVertex(')[2].partition('returno;')[0]
            hook = ('o.edges=v.edges;if(_Surface==1&&v.edges.w==21&&v.edges.y<0){'
                    'o.local=o.world;o.localNormal=o.normal;o.edges=float4(-1,0,o.world.y-v.edges.z,21);}')
            if vertex.count(hook) != 1:
                raise ValueError('Lost instance contact')
        source = SHADER.read_text()
        check(source)
        for token in ('v.edges.y < 0', 'o.local = o.world;', 'o.localNormal = o.normal;', '-v.edges.z,21'):
            with self.subTest(token=token), self.assertRaisesRegex(ValueError, 'instance contact'):
                check(source.replace(token, ''))

    # The material and its public mip bake used the old apron zero, leaving
    # metres of dry floodplain bare. Check source wiring before import. Keep
    # matched creek, upland and submerged views as the visual oracle. Revise
    # if the survey datum or parcel material path changes.
    def test_floodplain_material(self):
        def check(source):
            code = re.sub(r'/\*.*?\*/|//[^\n]*|\s+', '', source, flags=re.S)
            if ('floatfreeboard=height-_SurveyWater;' not in code or
                    not re.search(r'floatrooted=smoothstep\([^,]+,[^,]+,freeboard\)\*', code) or
                    'returnfloat4(rooted,freeboard,unit.xz);' not in code or
                    'InlandTurf(p,support.zw,moisture,' not in code or
                    'RidgeSoilProfile(station,downhill,local,talus);' not in code or
                    'BasinBedbasin=RidgeBasin(support.xy,habitat,' not in code or
                    'FieldCover(i.world.y,i.normal),meadowLight);' not in code or
                    'FieldCover(i.support.w,i.support.xyz),' not in code or
                    'returnmul(WashAxes,p)/_SoilMetres;' not in code or
                    'float2s=FieldSoilUV(p),' not in code or
                    'SAMPLE_TEXTURE2D(_Soil,sampler_Stone,FieldSoilUV(p))' not in code):
                raise ValueError('Disconnected floodplain surface')
        source = SHADER.read_text()
        check(source)
        for before,after in (('height-_SurveyWater;', 'height;'),
                             ('freeboard,unit.xz', 'freeboard,0,0'),
                             ('InlandTurf(p,support.zw', 'InlandTurf(p,p'),
                             ('FieldCover(i.support.w,', 'FieldCover(0,'),
                             ('FieldCover(i.world.y,i.normal),meadowLight)', 'FieldCover(0,i.normal),meadowLight)'),
                             ('s = FieldSoilUV(p)', 's = p*.258'),
                             ('sampler_Stone,FieldSoilUV(p)', 'sampler_Stone,p*.258')):
            with self.subTest(lost=before), self.assertRaisesRegex(ValueError, 'floodplain'):
                check(source.replace(before,after,1))

    # Catch dry or permanently wet receivers and cross-tier loss before
    # import. Revisit when weather channels or native wear masks change.
    # Source checks cannot establish the visible strength of a coating.
    def test_retained_weather(self):
        assets = PROJECT / 'Assets'
        sources = [SHADER.read_text(), SHADER.with_name('RidgeWeather.hlsl').read_text(),
                   (assets / 'Walkers/Resources/WalkerSurface.hlsl').read_text(),
                   (assets / 'Client/RidgeWeather.cs').read_text()]
        def check(files):
            terrain, weather, walker, clock = (
                re.sub(r'/\*.*?\*/|//[^\n]*|\s+', '', src, flags=re.S) for src in files)
            if ('Conditions=newVector4(rain,film,night,Weight(3));' not in clock or
                    'floatload=exposure*_RidgeClimate.y;' not in weather or
                    'floatcold=RidgeColdBelt(height);' not in weather or
                    'floatwater=load*(1-cold);' not in weather or
                    'floatsnow=load*cold*tray*' not in weather or
                    'floatfresh=spine*_RidgeClimate.y*' not in terrain or
                    'floatsnow=lerp(snowLine,1,fresh)*' not in terrain or
                    'floatmud=saturate(1.84*coat*fines);' not in terrain or
                    'RidgeWeatherCoat(i.world.y,i.normal.y,waterAccess,' not in terrain or
                    # Both public height grids enter the same water. A new
                    # receiver must join the wet and the submerged paths.
                    '(terrace||meadowVertex||divideGrid)' not in terrain or
                    'if(meadowVertex||divideGrid)tidalImmersion=SubmergedStone(-freeboard,roughness);' not in terrain or
                    'RidgeWeatherCoat(i.world.y,f.normal.y,RidgeOpenSky(i.world),' not in walker or
                    'f.emission==0&&i.surface.z==0' not in walker or
                    walker.count('WalkerWeather(i,f);') != 2):
                raise ValueError('Lost retained weather or receiver isolation')
        check(sources)
        for index, token in ((0, 'spine*_RidgeClimate.y'), (0, 'coat*fines'), (0, 'i.normal.y,waterAccess'),
                             (0, 'terrace || meadowVertex || divideGrid'),
                             (0, 'if (meadowVertex || divideGrid) tidalImmersion'),
                             (0, '-freeboard,roughness'), (1, 'exposure * _RidgeClimate.y'),
                             (1, 'load*cold'), (1, '1-cold'), (2, 'i.surface.z == 0'),
                             (2, 'WalkerWeather(i,f);'), (2, 'RidgeOpenSky(i.world)'),
                             (3, 'rain,film,night')):
            changed = sources.copy()
            changed[index] = changed[index].replace(token, '', 1)
            with self.subTest(lost=token), self.assertRaisesRegex(ValueError, 'retained weather'):
                check(changed)

    # The two stone writers encode opposite signs. Check the shared finish and
    # both rain consumers before a Watch build. Revisit if the vertex payload
    # changes. The player still owns the transmission and visible edge checks.
    def test_submerged_stone(self):
        def code(text):
            return re.sub(r'/\*.*?\*/|//[^\n]*|\s+', '', text, flags=re.S)
        valley = PROJECT / 'Assets/Valley'
        # Tag 21 carries the meadow above the top marker only on emergent
        # ground. Verify the datum stays signed on both the wet and dry paths.
        def check_top(coast):
            top = coast.partition('Vector4TopEdge(')[2].partition('intGroundPoint(')[0]
            if ('floatopening=0;if(emerged&&h>water){' not in top or
                    'opening=map.MeadowLight(u,v)*.001f;}returnnewVector4(gap,1+opening,h-water,21);' not in top or
                    'TopEdge(x,z,h,gap,tile==dry)' not in coast or
                    'TopEdge(X(x),Z(y),h,gap,true)' not in coast or
                    'TopEdge(wx,wz,level,gap,true)' not in coast or
                    'newVector4(sand*deposit,0,level-water,21)' not in coast):
                raise ValueError('Review submerged stone top binding')
        coast = code((valley/'ValleyCoast.cs').read_text())
        check_top(coast)
        for old, new in (('emerged&&h>water', 'emerged'), ('1+opening,h-water', '1,h-water'),
                         ('1+opening,h-water', '1+opening,water-h'), ('gap,tile==dry)', 'gap,true)'),
                         ('sand*deposit,0,level-water', 'sand*deposit,1,level-water')):
            with self.subTest(omitted=old), self.assertRaisesRegex(ValueError, 'submerged stone'):
                check_top(coast.replace(old, new))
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

    # The old radial fade erased the far playable corners before the
    # command camera's actual clip plane. Catch that binding on CPU before
    # a Metal build. Revisit with ViewRig.CommandReach or the air model.
    def test_command_horizon(self):
        def check(shader):
            text = re.sub(r'/\*.*?\*/|//[^\n]*|\s+', '', shader, flags=re.S)
            body = text.partition('float3AerialPerspective(')[2]
            axis = 'floataxialAir=min(depth,max(0,-TransformWorldToView(positionWS).z));'
            ramp = re.search(r'floatend=smoothstep\(([.\d]+),([.\d]+),axialAir/_ProjectionParams.z\);', body)
            if axis not in body or not ramp or 'air=lerp(air,1,end);' not in body:
                raise ValueError('Review command horizon binding')
            start, finish = map(float, ramp.groups())
            # Reproduce a steep full-board shot. A far corner exceeds the
            # former 4.27 km radial cutoff, well inside the visible frustum.
            pitch = math.radians(60)
            reach, x, z = 3420, 1747, 890
            far = reach + math.hypot(x, z)
            corner = reach + z * math.cos(pitch)
            vertical = z * math.sin(pitch)
            half_height = corner * math.tan(math.radians(39 / 2))
            self.assertGreater(math.hypot(corner, x, vertical), 4270)
            self.assertLess(max(vertical, x * 9/16), half_height)
            if not corner/far < start < finish <= 1:
                raise ValueError('Review command horizon ramp')

        source = SHADER.with_name('Atmosphere.hlsl').read_text()
        check(source)
        for before, after in (('axialAir/_ProjectionParams.z', 'depth/_ProjectionParams.z'),
                              ('_ProjectionParams.z', '4300'),
                              ('-TransformWorldToView(positionWS).z', 'depth')):
            with self.subTest(lost=before), self.assertRaisesRegex(ValueError, 'command horizon'):
                check(source.replace(before, after))
        with self.assertRaisesRegex(ValueError, 'horizon ramp'):
            check(re.sub(r'(float end = smoothstep\()[.\d]+', r'\g<1>.5', source))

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

    # A missing role silently turns the new crowns into opaque sheets in
    # depth or the sun map. Check the common shader path before import.
    # Revisit with the packed leaf roles, sampler layout or lighting model.
    def test_cutout_pages(self):
        def check(shader, scene, atmosphere):
            def compact(text):
                return re.sub(r'/\*.*?\*/|//[^\n]*|\s+', '', text, flags=re.S)
            code = compact(shader)
            owner = compact(scene)
            for slot, scan in (('_FrondMap', 'Understory'), ('_FrondBump', 'Understory_nor_gl')):
                if (f'foliage.SetTexture("{slot}",Load<Texture2D>("{scan}"));' not in owner or
                        f'SAMPLE_TEXTURE2D({slot},sampler_BranchMap,uv)' not in code):
                    raise ValueError('Missing cutout page')
            if (any(item not in code for item in (
                    'boolHasSpray(float4edges){return_Surface==3&&_FlushDeck>.5&&'
                    '(abs(edges.w-1)<.001||abs(edges.w-2)<.001||abs(edges.w-4)<.001||abs(edges.w-5)<.001);}',
                    'floatcolumn=round(edges.w)-(edges.w>3.5?4:1);',
                    'returnfloat2((edges.y+column)*.5,edges.z);',
                    'if(edges.w>3.5)texel=SAMPLE_TEXTURE2D(_FrondMap',
                    'if(i.edges.w>3.5)bump=UnpackNormal(SAMPLE_TEXTURE2D(_FrondBump',
                    'clip(texel.a-.45h);')) or
                    code.count('SprayColor(i.edges,i.local.xz)') != 4 or code.count('SprayNormal(i)') != 2 or
                    'boolneedles=abs(kind-2)<.001||abs(kind-5)<.001;' not in compact(atmosphere)):
                raise ValueError('Misrouted cutout page')

        sources = [SHADER.read_text(), (PROJECT / 'Assets/Valley/ValleyScene.cs').read_text(),
                   SHADER.with_name('Atmosphere.hlsl').read_text()]
        check(*sources)
        for i, old, replacement in ((0, 'edges.w - 4', 'edges.w - 3'), (0, '? 4 : 1', '? 5 : 1'),
                                    (0, 'SprayColor(i.edges,i.local.xz);', 'discard;'),
                                    (0, 'if (i.edges.w > 3.5)', 'if (i.edges.w > 4.5)'),
                                    (1, 'Understory_nor_gl', 'Grove_nor_gl'), (2, 'kind-5', 'kind-4')):
            changed = sources.copy()
            changed[i] = changed[i].replace(old, replacement, 1)
            with self.subTest(old=old), self.assertRaisesRegex(ValueError, 'cutout page'):
                check(*changed)

    # Highland broadleaf trunks arrive with the canopy. Both their wood and
    # ordinary untagged foliage have empty UV payloads. A lost byte check
    # paints entire crowns with bark. Keep this cheap pre-import check with
    # the two native kit conventions until their shader payload changes.
    def test_windbreak_limbs(self):
        def check(source):
            code = re.sub(r'/\*.*?\*/|//[^\n]*|\s+', '', source, flags=re.S)
            tag = re.search(r'boolLimbTag\(floatalpha\)\{returnalpha>=([.0-9]+)&&alpha<=([.0-9]+);\}', code)
            vertex = code.partition('VaryingValleyVertex(')[2].partition('returno;')[0]
            binding = ('if(forward&&_Surface==3&&_FlushDeck>.5&&_RidgeEquipment<.5&&'
                       'LimbTag(v.color.a)&&all(v.edges==0)){v.color.a=0;v.edges.w=3;}'
                       'o.color=v.color;o.edges=v.edges;')
            if (not tag or binding not in vertex or 'if(forward&&FirBark(v.edges.w))' not in
                    vertex.partition(binding)[2] or
                    'return_Surface==2&&_FlushDeck>.5&&LimbTag(alpha);' not in code):
                raise ValueError('Review windbreak wood binding')
            low, high = map(float, tag.groups())
            if [b for b in range(256) if low <= b/255 <= high] != [3]:
                raise ValueError('Review windbreak wood byte')

        source = SHADER.read_text()
        check(source)
        for old, new in (('alpha >= .0105', 'alpha >= 0'), ('alpha <= .013', 'alpha <= .016'),
                         ('LimbTag(v.color.a)', 'true'), ('_RidgeEquipment < .5 &&', ''),
                         ('all(v.edges == 0)', 'all(v.edges.xyz == 0)'),
                         ('all(v.edges == 0)', 'v.edges.w == 4'),  # fern page
                         ('v.edges.w = 3;', 'v.edges.w = 5;'),   # fir spray page
                         ('v.color.a = 0;', ''), ('forward && _Surface == 3', '_Surface == 2')):
            with self.subTest(lost=old), self.assertRaisesRegex(ValueError, 'windbreak wood'):
                check(source.replace(old, new))

    # The editable kits pack wind and UVs in the same channel as kind.
    # Conifer transfer owns the allowed families and homogeneous triangles.
    # Catch lost pose, registration and discontinuous projection before
    # import. A dominant-axis tie put a visible vertical seam on the bole.
    # Recheck with plant submission, wood layout or bark sampling changes.
    def test_conifer_grain(self):
        def compact(text):
            return re.sub(r'/\*.*?\*/|//[^\n]*|\s+', '', text, flags=re.S)

        def check(shader, scene):
            code = compact(shader)
            owner = compact(scene)
            if any(s not in code for s in (
                    'return_Surface==3&&_FlushDeck>.5&&abs(kind-3)<.001;',
                    'if(forward&&FirBark(v.edges.w))',
                    'if(any(v.edges.xyz!=0)||v.color.a!=0||v.edges.w!=3)o.edges.w=0;',
                    'PlantPoseaxes=_PlantPoses[plantIndex];',
                    'float3(length(axes.right.xyz),length(axes.up.xyz),length(axes.forward.xyz))',
                    'float3(length(axes._m00_m10_m20),length(axes._m01_m11_m21),length(axes._m02_m12_m22))',
                    'ValleyVertex(v,true,true)', 'ValleyVertex(v,_FlushDeck>.5,false)',
                    'elseif(BarkBand(i.color.a)||FirBark(i.edges.w))',
                    'all(abs(v.color.rgb*255-float3(32,17,8))<.5)',
                    'if(forward&&(FirBark(o.edges.w)||(_RidgeEquipment<.5&&BarkBand(v.color.a))))',
                    'o.local*=scale;', 'o.localNormal=normalize(v.normal/scale);',
                    'o.edges.xy=float2(rise,seed);',
                    'albedo=bark*(pine||i.edges.z<-.5?i.color.rgb/barkMean:')):
                raise ValueError('Review fir grain')
            wood = code.partition('elseif(BarkBand(i.color.a)||FirBark(i.edges.w)){')[2].partition('emission=0;')[0]
            if ('DominantUV(' in wood or any(s not in wood for s in (
                    'float3wood=i.local;', 'float3dx=ddx(wood),dy=ddy(wood);',
                    'abs(normalize(i.localNormal))', 'floatshare=weights[axis];',
                    'float2station=float2(dot(wood,a),dot(wood,b));',
                    'float2sx=float2(dot(dx,a),dot(dx,b));',
                    'float2sy=float2(dot(dy,a),dot(dy,b));',
                    'bark+=share*SAMPLE_TEXTURE2D_GRAD(_Bark,sampler_Bark,grain,sx*rate,sy*rate)',
                    'UnpackNormal(SAMPLE_TEXTURE2D_GRAD(_BarkBump,sampler_Bark,grain,sx*rate,sy*rate))',
                    'slopes+=share*(a*relief.x+b*relief.y);',
                    'cross(worldY,area)*dot(dx,slopes)+cross(area,worldX)*dot(dy,slopes)'))):
                raise ValueError('Review fir grain projection')
            # A diagonal must receive both projections and even the least
            # aligned unit normal needs positive total weight.
            blend = re.search(r'float3weights=smoothstep\(([.0-9]+),([.0-9]+),abs\(normalize\(i.localNormal\)\)\);', wood)
            if not blend or not 0 <= float(blend[1]) < 1/math.sqrt(3) < float(blend[2]) <= 1:
                raise ValueError('Review fir grain axis handoff')
            # Shared ground, trunk and foliage materials receive the same
            # physical litter scale once, before the first planting.
            if (owner.count('BindBankLitter(stone,alloy,foliage);') != 1 or
                    'Register(ground);Register(wood);Register(trees);' not in owner or
                    'if(_LitterMetres>0&&(pine||i.edges.z<-.5))' not in code or
                    'SAMPLE_TEXTURE2D_GRAD(_LitterResponse,sampler_Bark,imprint,sx/_LitterMetres,sy/_LitterMetres)' not in wood or
                    'floatrise=i.edges.x;' not in wood or 'floorScan+=share*fibre.rb;' not in wood):
                raise ValueError('Review fir grain floor response')
            for material in ('foliage', 'alloy'):
                for slot, scan in (('_Bark', 'bark'), ('_BarkBump', 'relief')):
                    if f'{material}.SetTexture("{slot}",{scan});' not in owner:
                        raise ValueError('Review fir grain binding')
        g = SHADER.read_text()
        s = (PROJECT / 'Assets/Valley/ValleyScene.cs').read_text()
        check(g, s)
        for old, new in (('abs(kind - 3)', 'abs(kind - 2)'), ('v.color.a != 0', 'false'),
                         ('length(axes.up.xyz)', '1'), ('axes._m00_m10_m20', 'axes._m00_m01_m02'),
                         ('BindBankLitter(stone,alloy,foliage)', 'BindBankLitter(stone,alloy,alloy)'),
                         ('Register(trees);', ''), ('(pine || i.edges.z<-.5)', 'pine'),
                         ('imprint,sx/_LitterMetres', 'grain,sx/_LitterMetres'),
                         ('o.local *= scale;', ''), ('normalize(v.normal/scale)', 'v.normal'),
                         ('float3(32,17,8)', 'float3(32,16,8)'),
                         ('station = float2(dot(wood,a),dot(wood,b))', 'station = DominantUV(wood,i.localNormal)'),
                         ('smoothstep(.23,.91,abs(normalize(i.localNormal)))', 'smoothstep(.71,.91,abs(normalize(i.localNormal)))'),
                         ('grain,sx*rate,sy*rate)).xy', 'grain,sy*rate,sy*rate)).xy'),
                         ('bark += share*', 'bark += '), ('slopes += share*', 'slopes += '),
                         ('o.edges.xy = float2(rise,seed)', 'o.edges.xy = float2(v.local.y,seed)'),
                         ('foliage.SetTexture("_BarkBump"', 'alloy.SetTexture("_BarkBump"')):
            self.assertTrue(old in g or old in s, old)
            with self.subTest(lost=old), self.assertRaisesRegex(ValueError, 'fir grain'):
                check(g.replace(old, new), s.replace(old, new))

    # The bank map is immutable for the survey. Its old woodland bed
    # can survive a clearing, so it must never occlude the live sky.
    # The Editor owns texel reconstruction and both widths. Revisit with
    # the packed format or the sky binding.
    def test_bank_horizon(self):
        def check(text):
            active = re.sub(r'/\*.*?\*/|//[^\n]*|\s+', '', text, flags=re.S)
            shore = active.partition('abs(i.edges.w-21)<.1)')[2].split('elseif(_Surface<.5', 1)[0]
            if (active.count('terrainOpen') != 3 or 'floatterrainOpen=1;' not in active or
                    'stand=SAMPLE_TEXTURE2D_GRAD(_BankFloor,sampler_Parcels,' not in shore or
                    'terrainOpen=1-influence*stand.b;' not in shore or
                    'skyVisibility*=terrainOpen;' not in active):
                raise ValueError('Review immutable terrain horizon')
        shader = SHADER.read_text()
        check(shader)
        for old, new in (('influence*stand.b', 'influence*stand.g'),
                         ('stand = SAMPLE_TEXTURE2D_GRAD(_BankFloor', 'stand = SAMPLE_TEXTURE2D_GRAD(_Habitat'),
                         ('skyVisibility *= terrainOpen;', ''), ('float terrainOpen = 1;', 'float terrainOpen = 0;')):
            with self.subTest(lost=old), self.assertRaisesRegex(ValueError, 'terrain horizon'):
                check(shader.replace(old, new))

    # A return inside the optional probe branch left Metal warning about
    # RidgeDome on both shared receivers. Check the fallback before import.
    # Revisit with the sky blend. The actual Metal compile remains decisive.
    def test_dome_fallback(self):
        def check(sky):
            body = re.sub(r'/\*.*?\*/|//[^\n]*|\s+', '', sky, flags=re.S)
            dome, end, _ = body.partition('float3RidgeDome(')[2].partition('}returnresult;}')
            base, branch, probe = dome.partition('UNITY_BRANCH')
            if ('float3result=clear+cloud;' not in base or not branch or
                    'result=lerp(result,sky,skyWeight);' not in probe or
                    'returnlerp(' in dome or not end):
                raise ValueError('Review sky fallback and probe exit')

        sky = SHADER.with_name('Atmosphere.hlsl').read_text()
        check(sky)
        for old, new in (('result = clear + cloud;', 'result;'),
                         ('result = lerp(result,sky,skyWeight);', 'return lerp(result,sky,skyWeight);'),
                         ('return result;', 'return sky;')):
            with self.subTest(change=old), self.assertRaisesRegex(ValueError, 'sky fallback'):
                check(sky.replace(old, new))

    # The old moving stone mask dimmed terrain independently of a walker.
    # Check shared illumination before import. Revisit with the two forward
    # paths or the bank light. Native motion still owns visible acceptance.
    def test_shared_illumination(self):
        walker = (PROJECT / 'Assets/Walkers/Resources/WalkerSurface.hlsl').read_text()
        surface = SHADER.read_text()

        def check(stone, actor):
            def body(text):
                return re.sub(r'/\*.*?\*/|//[^\n]*|\s+', '', text, flags=re.S)
            world, unit = body(stone), body(actor)
            beam = 'sun.color*=RidgeBeam();'
            if any(s.count(beam) != n or s.count('ambient=RidgeDome(') != n
                   for s, n in ((world, 1), (unit, 2))):
                raise ValueError('Unpaired beam and sky')
            if ('sun.shadowAttenuation=shadow;'+beam not in world or
                    'if(HasSpray(i.edges))lit+=RidgeLeafLight(albedo,n,v,sun.direction,sun.color,shadow,' not in world or
                    'LightingPhysicallyBased(brdf,lamp,f.normal,v,_ValleySun.w<.5,false)' not in unit):
                raise ValueError('Check shadowed leaves and diffuse bank light')

        check(surface, walker)
        for index, term in ((0, 'sun.shadowAttenuation = shadow;'), (0, 'sun.color,shadow,i.edges.z'),
                            (1, 'RidgeDome(ambient,n,'), (1, 'RidgeDome(ambient,f.normal,'),
                            (1, 'sun.color *= RidgeBeam();'), (1, '_ValleySun.w < .5, false')):
            pair = [surface, walker]
            pair[index] = pair[index].replace(term, '', 1)
            with self.subTest(lost=term), self.assertRaises(ValueError):
                check(*pair)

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

    # Low-cost guard against reintroducing a mirrored leaf underside or a
    # second unmasked sky. Update with the leaf payload or forward tiers.
    # Actual visibility, hue and specular behavior need two player views.
    def test_socket_transition(self):
        # Atlas UVs and rooted shoot coordinates are different, even on
        # coincident tips. Recheck if either packing or cutout coverage changes.
        def check(shader):
            text = re.sub(r'/\*.*?\*/|//[^\n]*|\s+', '', shader, flags=re.S)
            first = text.partition('half4Fragment(')[2].partition('ENDHLSL')[0]
            colour = text.partition('half3SprayColor(')[2].partition('float3Relief(')[0]
            detail = text.partition('float3SprayNormal(')[2].partition('returnfold;')[0]
            sizing = text.partition('voidSizeBranch(')[2].partition('float2BranchUV(')[0]
            if not (sizing and 'i.edges.yz=' not in sizing and
                    'NeedleUV(socket,false,leader)' in colour and
                    'float2cover=float2((1-split)*socketScan.a,split*texel.a);' in colour and
                    'texel.a=alpha;' in colour and 'NeedleUV(i.local.xz,' in detail and
                    'slope=lerp(baseSlope,slope,abs(i.edges.x));' in detail and
                    0 <= first.find('n=SprayNormal(i);') < first.find('i.edges.z=i.local.z;')
                    < first.find('RidgeLeafSpan(i.edges.z,i.edges.w)')):
                raise ValueError('Lost socket coverage, orientation or tip coordinate')
        source = SHADER.read_text()
        check(source)
        for old, replacement in [('(1-split)*socketScan.a','0'), ('texel.a = alpha;', ''),
                                 ('NeedleUV(i.local.xz,', 'NeedleUV(i.edges.yz,'),
                                 ('i.edges.z = i.local.z;', ''), ('baseSlope,slope,', 'slope,slope,')]:
            with self.subTest(old=old), self.assertRaisesRegex(ValueError, 'socket'):
                check(source.replace(old, replacement, 1))

    def test_leaf_response(self):
        assets = PROJECT / 'Assets'
        world = SHADER.read_text()
        sky = (assets / 'Valley/Resources/Valley/Atmosphere.hlsl').read_text()
        walker = (assets / 'Walkers/Resources/WalkerSurface.hlsl').read_text()

        def check(terrain, air, actor):
            def compact(code):
                return re.sub(r'/\*.*?\*/|//[^\n]*|\s+', '', code, flags=re.S)
            field, dome, unit = map(compact, (terrain, air, actor))
            forward = field.partition('half4Fragment(')[2].partition('ENDHLSL')[0]
            normals = field.partition('voidNormalsFragment(')[2].partition('ENDHLSL')[0]
            leaf = ('if(HasSpray(i.edges)){float3opposite=RidgeDome(ValleyAmbient(-n),-n,'
                    'sun.color,sun.direction,shadow,1);ambient+=RidgeLeafDiffuse(opposite,i.edges.z,i.edges.w);}')
            stop = 'ambient*=openSky;ambient*=RidgeDiffuseAccess(diffuseVisibility,albedo,metal);'
            if not (0 <= forward.find(leaf) < forward.find(stop) and
                    'float3SprayNormal(Varyingi){' in field and
                    'n=SprayNormal(i);' in forward and
                    'if(HasSpray(i.edges)){SprayColor(i.edges,i.local.xz);n=SprayNormal(i);}' in normals and
                    forward.count('RidgeLeafDiffuse(') == 1 and
                    'HasSpray(i.edges)?RidgeLeafFresnel(nv):Pow4(1-saturate(nv))' in forward and
                    'floatrim=1-saturate(abs(nv));' in dome and
                    'GTAOMultiBounce(saturate(access),diffuse)' in dome and
                    unit.count('ambient*=RidgeDiffuseAccess(skyVisibility,f.paint,f.metal);') == 2):
                raise ValueError('Review aperture and leaf transport')

        check(world, sky, walker)
        changed = 'SprayNormal(i, normalize(n + float3(0,1.21,0)));'
        before, _, after = world.rpartition('SprayNormal(i);')
        with self.assertRaisesRegex(ValueError, 'leaf transport'):
            check(before + changed + after, sky, walker)
        with self.assertRaisesRegex(ValueError, 'leaf transport'):
            check(world.replace('SprayNormal(i);', changed, 1), sky, walker)
        for index, token in ((0, 'ValleyAmbient(-n)'), (0, 'RidgeLeafFresnel(nv)'),
                             (0, 'diffuseVisibility,albedo,metal'), (1, 'abs(nv)'),
                             (1, 'GTAOMultiBounce('), (2, 'skyVisibility,f.paint,f.metal')):
            changed = [world, sky, walker]
            changed[index] = changed[index].replace(token, '', 1)
            with self.subTest(removed=token), self.assertRaisesRegex(ValueError, 'leaf transport'):
                check(*changed)

    def test_conifer_cohorts(self):
        # The conifer master encodes warmth in its needle tint. A second
        # RGB tint at the root or thresholds calibrated on the wrong
        # channel collapsed nearly all LarchWide into Fir. Exercise the
        # authored medians at source until the native encoding changes.
        code = re.sub(r'/\*.*?\*/|//[^\n]*|\s+', '', SHADER.read_text(), flags=re.S)

        def check(text):
            band = re.search(r'floatlarch=smoothstep\(([-.\d]+),([-.\d]+),warmth\);', text)
            if not (band and 'floatwarmth=(i.color.r-i.color.b)/max(.012,i.color.g);' in text
                    and re.search(r'o.color.rgb\*=lerp\([\d.]+,[\d.]+,cohort\);', text)
                    and 'lerp(fir,spring,larch)' in text):
                raise ValueError('Missing species pigment')
            lo, hi = map(float, band.groups())
            if not hi > lo:
                raise ValueError('Invalid species band')
            def mix(tint):
                x = min(1., max(0., (tint-lo)/(hi-lo)))
                return x*x*(3-2*x)
            fir, wide, larch = map(mix, (-.19, 0., .12))
            if not (fir < .1 and .15 < wide < .5 and larch > .65):
                raise ValueError('Collapsed species contrast')

        check(code)
        for bad in (code.replace('i.color.r-i.color.b', 'i.color.r'),
                    code.replace(',cohort);', ',float3(1,2,3)*cohort);'),
                    re.sub(r'floatlarch=smoothstep\([^;]*;', 'floatlarch=smoothstep(.58,.81,warmth);', code)):
            with self.assertRaisesRegex(ValueError, 'species'):
                check(bad)

    def test_wood_return(self):
        # Keep the indirect crown and bole response upstream of the
        # existing roof and local sky masks. Revisit if light ownership
        # moves out of ValleySurface. This check starts no player.
        code = re.sub(r'/\*.*?\*/|//[^\n]*|\s+', '', SHADER.read_text(), flags=re.S)

        def check(text):
            returned = text.find('if(canopySpray||wooded){')
            bounce = text.find('RidgeWoodReturn(sun.color,sun.direction,n,skyVisibility,')
            mask = text.find('ambient*=openSky;ambient*=RidgeDiffuseAccess(')
            bank = text.find('if(_FlushDeck>.5&&bankSurface){')
            rim = text.find('ambient+=RidgeBankReturn(sun.color,sun.direction,n,bankHorizon)')
            gap = text.find('if(_ValleySun.w<=.5||(_Surface==2&&!(canopySpray||wooded))){')
            if not (0 <= returned < bounce < text.find('ambient+=bounce', bounce) < bank < rim < mask < gap
                    and gap < text.find('ambient+=facingGround', gap)
                    and 'westShade' not in text):
                raise ValueError('Unmasked forest light')

        check(code)
        for token in ('ambient+=bounce', 'ambient*=openSky;', '!(canopySpray||wooded)', '&&bankSurface',
                      'ambient+=RidgeBankReturn', '_Surface==2&&!(canopySpray||wooded)'):
            with self.subTest(removed=token), self.assertRaisesRegex(ValueError, 'forest light'):
                check(code.replace(token, ''))

    # Fast source check before importing the three light consumers. A
    # short-only grass aperture leaves a bright carpet beneath dark crowns.
    # Revisit with the public floor channels or the caster sweep envelope.
    # Frame coverage, motion and cost still need the matched viewer.
    def test_ground_sky(self):
        def compact(source):
            return re.sub(r'/\*.*?\*/|//[^\n]*|\s+', '', source, flags=re.S)
        sources = [compact(SHADER.with_name(name).read_text()) for name in
                   ('Atmosphere.hlsl', 'ValleyBlades.shader', 'ValleySurface.shader')]

        def check(air, blade, field):
            upper = air.partition('floatRidgeUpperCover(')[2].partition('}')[0]
            if (upper.count('RidgeSkyBlocker(') != 3 or
                    'RidgeUpperCover(world,axis,lateral,lightDir,high*3,1)' not in air or
                    'RidgeUpperCover(p,axis,lateral,lightDir,reach,chord)' not in air or
                    'floatweight=RidgeSkyWeight(shadowFade);' not in air or
                    'RidgeSkyOpening(contact,upper*canopyWeight)' not in air or
                    'saturate(horizon)*upper' not in air or 'RidgeBeam()*(1-saturate(aperture))' not in air):
                raise ValueError('Missing live ground sky')
            if ('bank.b*RidgeHorizonSpan(p,_BankArea)' not in blade or
                    'floathorizon=i.normal.w;' not in blade or
                    'min(1-horizon,RidgeBladeAccess(i.world,sun.direction,shadowFade))' not in blade or
                    blade.count('sky*=RidgeDiffuseAccess(opening,pigment,0);') != 1 or
                    'float3direct=beam*shade;' not in blade or
                    'bankHorizon=refuge*stand.b;' not in field or
                    'uvBank,landDx.xz*scale,landDy.xz*scale).b;' not in field or
                    'diffuseVisibility=min(skyVisibility,1-bankHorizon);' not in field or
                    'RidgeSkySpecular(skyVisibility*openSky,' not in field):
                raise ValueError('Invalid terrain ground sky or receiver')

        check(*sources)
        for i, old, new in ((0, 'high*3,1)', 'high,1)'), (0, 'RidgeSkyBlocker(fork-lateral', 'fake('),
                            (0, 'RidgeSkyWeight(shadowFade)', '1'), (0, 'saturate(horizon)*upper', 'upper'),
                            (0, '1-saturate(aperture)', '1'), (1, 'bank.b*RidgeHorizonSpan', 'bank.g*RidgeHorizonSpan'),
                            (1, 'min(1-horizon,', 'lerp(1-horizon,'), (1, 'beam*shade', 'beam*opening'),
                            (2, 'refuge*stand.b', 'refuge*stand.g'), (2, 'min(skyVisibility,1-bankHorizon)',
                             'skyVisibility*(1-bankHorizon)'), (2, 'RidgeSkySpecular(skyVisibility',
                             'RidgeSkySpecular(diffuseVisibility')):
            changed = sources.copy()
            changed[i] = changed[i].replace(old, new)
            with self.subTest(lost=old), self.assertRaisesRegex(ValueError, 'ground sky'):
                check(*changed)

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


class LandscapeContinuity(unittest.TestCase):
    # One beam for objects, vegetation, sea and their reflections. The map is
    # public. Check binding on import and retain the real motion comparison.
    def test_public_beam(self):
        receivers = [SHADER, *(SHADER.with_name(f) for f in
            ('ValleyRiver.shader', 'ValleyBlades.shader', 'ValleySpray.shader', 'RidgeGlass.shader')),
            PROJECT / 'Assets/Walkers/Resources/WalkerSurface.hlsl']
        sky = SHADER.with_name('Atmosphere.hlsl').read_text()
        def wired(source, falloff):
            code = re.sub(r'/\*.*?\*/|//[^\n]*|\s+', '', source, flags=re.S)
            window = falloff.partition('float RidgeSunWindow(')[2].partition('}')[0]
            if (not window or any(x in window for x in ('Camera', 'Viewer', '_Time.', 'Study', 'screen')) or
                    not all(x in window for x in ('world.xz', 'world.y', '_ValleySeconds', '_RidgeClouds'))):
                return False
            terms = re.findall(r'Lightsun=GetMainLight\(([^;]*)\);([^;]+);', code)
            return bool(terms) and len(terms) == code.count('RidgeSunWindow(') and all(
                value == f'sun.color*=RidgeSunWindow({("i.world" if args else "center")},sun.direction)'
                for args, value in terms)
        for shader in receivers:
            src = shader.read_text()
            with self.subTest(shader=shader.name):
                self.assertTrue(wired(src, sky))
                self.assertFalse(wired(src.replace('RidgeSunWindow(', 'Other(', 1), sky))
                self.assertFalse(wired(src, sky.replace('_ValleySeconds', '_Time.y')))

    # A changed river fringe used to stay filled by a separate blade layer.
    # Keep geometry, cover and sediment coupled, including in regional trials.
    def test_bank_recruitment(self):
        def code(filename):
            return re.sub(r'/\*.*?\*/|//[^\n]*|\s+', '', SHADER.with_name(filename).read_text(), flags=re.S)
        def connected(blades, river, bed):
            return (all('#include"RidgeMarsh.hlsl"' in x for x in (blades,river)) and
                    all(f'RidgeStudyAt(p,{i})' in bed for i in (2,3)) and 'silt=SiltTongue(p);' in bed and
                    'o.silt=SiltTongue(p);' in river and 'i.silt' in river and
                    'shoal=MarshGrowth(p,above,ground.y,hollow,pocket);' in blades and
                    'marsh=shoal.x;' in blades and 'reed=marsh*channel*seep' in blades and
                    re.search(r'cover\*=lerp\([^;]*marsh[^;]*shoal\.y\);', blades) is not None)
        sources = [code(f) for f in ('ValleyBlades.shader','ValleyRiver.shader','RidgeMarsh.hlsl')]
        self.assertTrue(connected(*sources))
        for i, name in [(0, 'shoal.y'), (0, 'reed=marsh'), (1, 'SiltTongue(p)'), (2, 'RidgeStudyAt(p,3)')]:
            bad = sources.copy()
            bad[i] = bad[i].replace(name, '0')
            self.assertFalse(connected(*bad))



class ValleyVariants(unittest.TestCase):
    # These scans were bound and passed import checks while a zero study
    # offset erased them in ordinary play. Guard the production routing in
    # both readers before a player build. Revisit with the habitat encoding.
    # Coverage and visible quality still require a fresh game.
    def test_ordinary_meadow(self):
        def check(field, grass, bed):
            field, grass, bed = [re.sub(r'/\*.*?\*/|//[^\n]*|\s+', '', text, flags=re.S)
                                 for text in (field, grass, bed)]
            if ('float2MeadowBreaks(' not in bed or 'float3MeadowRuns(' not in bed or
                    'float4MeadowStand(' not in bed or
                    any('MeadowStand(runs,pocket,breaks,' not in reader or
                        'MeadowBreaks(runs,pocket,' not in reader or
                        'MeadowRuns(p,' not in reader for reader in (field, grass))):
                raise ValueError('Detached meadow gaps')
            if ('floatfloorChoice=RidgeStudyAt(i.world.xz,1);' not in field or
                    'floatduff=weight*catchment*(1-' not in field or
                    'lean=-patchSlope.yz*rsqrt(' not in field or
                    'n=normalize(n+rise*(hill-grade*dot(grade,hill)));' not in field or
                    'if(duff>.001&&_LoamMetres>0){float4peat,fibreBed;GroundBed(_Loam,_LoamResponse,' not in field or
                    'if(_TrackBedMetres>0&&max(workedSoil,screeSoil)>.001){float4stones,compacted;GroundBed(_TrackBed,_TrackBedResponse,' not in field or
                    'screeSoil=weight*stand.w;' not in field or
                    not re.search(r'inset=saturate\(max\(channels\*workedSoil,screeSoil\*\([^;]+\*chip\)\)\)\*resolvedBed;', field) or
                    'albedo=lerp(albedo,humus,grip);' not in field or 'albedo=lerp(albedo,dirt,inset);' not in field):
                raise ValueError('Disabled ordinary soil')
            if ('floatregion=RidgeStudyAt(p,1);' not in grass or
                    'floatmeadowMix=1-seep;floattuftMix=grass?meadowMix:0;' not in grass or
                    'cover*=lerp(colonyCover,1,seep);' not in grass or
                    'float2spread=-patchSlope.yz;' not in grass or
                    'float4tuftArc=GrassTuft(rideMix,' not in grass or
                    'lerp(lateral*lengthM,sweepAt,tuftMix)' not in grass or
                    'float3measured=GrassTint(t,dryMix);color=lerp(color,measured*' not in grass or
                    'clip(phase-pressure);' not in grass):
                raise ValueError('Detached grass profile or residual spikes')

        sources = [SHADER.read_text(), SHADER.with_name('ValleyBlades.shader').read_text(),
                   SHADER.with_name('SurfaceWear.hlsl').read_text()]
        check(*sources)
        for reader, old, bad in ((0, 'duff = weight', 'duff = abs(floorChoice)*weight'),
                                 (0, '&& max(workedSoil,screeSoil)', '&& abs(floorChoice)*workedSoil'),
                                 (0, 'weight*stand.w', 'weight'),
                                 (0, '.83*chip)', '.83)'),
                                 (0, 'rise*(hill', '0*(hill'),
                                 (1, 'MeadowStand(runs,pocket', 'MeadowStand(runs,0'),
                                 (1, 'lerp(colonyCover,1,seep)', '1'),
                                 (0, 'dirt,inset', 'dirt,0'),
                                 (1, 'meadowMix=1-seep', 'meadowMix=tussocks+rides'),
                                 (1, 'GrassTint(t,dryMix)', '0'),
                                 (1, 'phase-pressure', 'phase-.96*pressure'),
                                 (1, 'MeadowBreaks(runs,pocket', 'MeadowBreaks(runs,1')):
            changed = sources.copy()
            changed[reader] = changed[reader].replace(old, bad, 1)
            with self.subTest(lost=old), self.assertRaises(ValueError):
                check(*changed)

    # A smoothly changing normal must not move a fixed rock sample. Retire
    # this source check if the dipping basis or registered maps change.
    def test_rock_projection(self):
        def check(shader, wear):
            surface, bed = [re.sub(r'/\*.*?\*/|//[^\n]*|\s+', '', text, flags=re.S)
                            for text in (shader, wear)]
            patch = bed.partition('voidRidgeStonePatch(')[2].partition('RidgeRockProfileRidgeWeatheredFace(')[0]
            if (any(f'{source},sampler_Stone,station,gx,gy' not in patch
                    for source in ('_StoneHeight', '_Stone', '_StoneBump')) or
                    'mul(basis,dx),gy=mul(basis,dy)' not in patch or 'tilt+=w*mul(relief,basis);' not in patch or
                    'RidgeStonePatch(u*bed+origin,x*bed,y*bed,layer,ledge,relief);' not in bed or
                    'RidgeStonePatch(float2(dot(i.world,a),dot(i.world,b))' not in surface or
                    'tilt+=share*(a*slope.x+b*slope.y);' not in surface):
                raise ValueError('Lost fixed mineral projection')

        shader, wear = SHADER.read_text(), SHADER.with_name('SurfaceWear.hlsl').read_text()
        check(shader, wear)
        for old, bad in (('dot(i.world,b))*.166', 'dot(i.world,n))*.166'),
                         ('mul(relief,basis)', 'mul(basis,relief)'),
                         ('_StoneHeight,sampler_Stone,station,gx,gy', '_StoneHeight,sampler_Stone,uv,gx,gy'),
                         ('x*bed,y*bed,layer,ledge,relief', 'x,y,layer,ledge,relief')):
            with self.subTest(lost=old), self.assertRaisesRegex(ValueError, 'mineral projection'):
                check(shader.replace(old, bad), wear.replace(old, bad))

    # A broad bare face exposed a tiled second fracture scan at command
    # distance. Sample registered data and both footprints in each local
    # frame. Exercise changes here before paying for a Metal shader build.
    def test_outcrop_sections(self):
        def check(text):
            source = re.sub(r'/\*.*?\*/|//[^\n]*|\s+', '', text, flags=re.S)
            patch = source.partition('voidRidgePartings(')[2].partition('RidgeRockProfileRidgeWeatheredFace(')[0]
            if not ('RidgePartings(u,v,sx,sy,origin,split,edge,lode,wash);' in source and
                    'phase=RainColumn(key+' in patch and
                    'mul(basis,section*cut)+phase.xy' in patch and
                    'mul(basis,dx*cut),gy=mul(basis,dy*cut)' in patch and
                    'mul(slope,basis)' in patch and
                    all(texture+',sampler_Stone,station,gx,gy' in patch
                        for texture in ('_StoneHeight', '_StoneBump')) and
                    all('GroundBed(_Litter,_LitterResponse,_LitterMetres,p.'+plane in source
                        for plane in ('xz','zy','xy'))):
                raise ValueError('Unregistered cliff section')

        source = SHADER.with_name('SurfaceWear.hlsl').read_text()
        check(source)
        for old, replacement in (('+phase.xy;', ';'), ('mul(basis,dy*cut)', 'dy*cut'),
                                 ('mul(slope,basis)', 'slope'), ('p.zy,dx.zy,dy.zy,p.zy', 'p.xz,dx.xz,dy.xz,p.xz'),
                                 ('sx,sy,origin,split', 'dx,dy,origin,split')):
            with self.subTest(lost=old), self.assertRaisesRegex(ValueError, 'cliff section'):
                check(source.replace(old, replacement))

    # A plate at -1 and its interpolated neighbours must traverse exactly
    # one native scan path. Check both producers of projection normals before
    # import. Revisit if the cut payload or flake triangulation changes.
    def test_rock_contacts(self):
        def check(shader,wear,coast):
            surface,layer,mesh = [re.sub(r'/\*.*?\*/|//[^\n]*|\s+', '', txt, flags=re.S)
                                  for txt in (shader,wear,coast)]
            fan = mesh.partition('privatevoidRockFacet(')[2].partition('destination.Face(')[0]
            if ('returnsetback<-1.5;' not in layer or
                    'if(!plate||RidgeInletWall(i.edges.x))' not in layer or
                    'if(i.edges.y<.5&&!RidgeInletWall(i.edges.x))' not in surface or
                    'if(i.edges.y<.5&&RidgeInletWall(i.edges.x))' not in surface or
                    'bearing+=area;' not in fan or
                    'varnormal=bearing/bearing.magnitude;' not in fan or
                    # All copies of a shared corner start from the fan normal.
                    # Measured stone introduces a per-corner tilt and colour,
                    # indexed by the same corner as the position. The repeated
                    # diagonal cannot select a different sample or triangle.
                    'intcorner=t==0?0:j-2+t;varq=points[corner];' not in fan or
                    'vartint=stone;varface=normal;if(!scan.IsEmpty){ulongcell=scan[corner];' not in fan or
                    'tint=Color.Lerp(stone,sample,' not in fan or
                    'face=(normal+tilt).normalized;' not in fan or
                    'destination.Add(q,face,Weather(q,face,tint,shade)' not in fan):
                raise ValueError('Discontinuous rock contact')
        sources = [SHADER.read_text(),SHADER.with_name('SurfaceWear.hlsl').read_text(),
                   (PROJECT/'Assets/Valley/ValleyCoast.cs').read_text()]
        check(*sources)
        for index,before,after in ((0,'!RidgeInletWall(i.edges.x)','i.edges.x>=-1'),
                                   (1,'setback < -1.5','setback < -1'),
                                   (2,'bearing+=area;', 'bearing=area;'),
                                   (2,'q,face,Weather','q,area.normalized,Weather'),
                                   (2,'var face=normal;', 'var face=area.normalized;'),
                                   (2,'scan[corner]', 'scan[t]'),
                                   (2,'face=(normal+tilt)', 'face=(area.normalized+tilt)'),
                                   (2,'Weather(q,face,tint,shade)', 'Weather(q,normal,stone,shade)')):
            changed = sources.copy()
            changed[index] = changed[index].replace(before,after,1)
            with self.subTest(old=before), self.assertRaisesRegex(ValueError, 'rock contact'):
                check(*changed)

    # Only the dry cap can carry rock exposure in tag-21 alpha.
    # Fitted tidal facets retain chromatic RGB beside neutral shore faces.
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
            # Decode before any top-mask arithmetic. Only an emergent
            # apron may use the opening. Exposure remains a separate lane.
            prefix = 'meadowLight=saturate(i.edges.y-1);i.edges.y=saturate(i.edges.y);emission=0;'
            if (not head.startswith(prefix) or body.count('emission') != 1 or
                    'booldryTop=i.edges.y>.5&&i.edges.z>0;' not in head or
                    'floatapron=dryTop&&_LandscapeRim.z>0?fringe:0;UNITY_BRANCHif(apron>0){' not in head or
                    'floatglade=MeadowCover(meadowLight,FieldCover(i.world.y,i.normal).x);' not in head or
                    'field=lerp(field,MeadowSward(samples,retained,drying),glade);grass=lerp(grass,field,apron);' not in head or
                    body.count('i.color.a') != 2 or 'floatrib=i.color.a*dryShelf;' not in rock or
                    body.count('if(i.edges.y<.5&&i.edges.x<=0){') != 1 or
                    'floatfracture=i.edges.x<-.5?1:saturate(255*chroma);' not in body or
                    'plate*=lerp(1,plane,crownDry*fracture);' not in body or
                    any(key in rock for key in ('clip(', 'discard', 'wetness', 'i.color.rgb'))):
                raise ValueError('Review tidal exposure and coverage')
        source = SHADER.read_text()
        check(source)
        for old, new in (('saturate(i.edges.y-1)', 'i.color.a'),
                         ('i.edges.y = saturate(i.edges.y);', ''),
                         ('dryTop && _LandscapeRim.z>0', '_LandscapeRim.z>0'),
                         ('MeadowCover(meadowLight,FieldCover(i.world.y,', 'MeadowCover(meadowLight,FieldCover(0,'),
                         ('MeadowSward(samples,retained,drying),glade', 'MeadowSward(samples,retained,drying),0'),
                         ('dryTop && i.color.a > 0', 'i.color.a > 0'),
                         ('i.color.a*dryShelf', 'i.color.g*dryShelf'),
                         ('i.edges.y<.5 && i.edges.x<=0', 'i.edges.y<.5 && i.edges.x<-.5'),
                         ('255*chroma', 'i.color.a'), ('crownDry*fracture', 'crownDry'),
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
