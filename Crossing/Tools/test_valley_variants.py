"""Guard ValleySurface before paying for a player build. These are source spaces.
Unity's build log still owns the retained counts and strict matching needs a player.
"""
from pathlib import Path
import math
import re
import unittest

SHADER = Path(__file__).resolve().parents[1] / 'Assets/Valley/Resources/Valley/ValleySurface.shader'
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
    'ParcelSurvey': set(),
}
# The indirect path is one local vertex axis in the plant passes only.
# Keep the fragment budgets independent of that axis.
BUDGET = {'Valley': (16, 2560), 'ShadowCaster': (8, 2), 'DepthOnly': (4, 2),
          'DepthNormals': (4, 8), 'ParcelSurvey': (1, 1)}
INDIRECT = 'CROSSING_PLANT_INDIRECT'
LAYERS = 'Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl'


def verify(source):
    source = re.sub(r'/\*.*?\*/|//[^\n]*', '', source, flags=re.S).replace('\\\n', ' ')
    shared = '\n'.join(re.findall(r'\bHLSLINCLUDE\b(.*?)\bENDHLSL\b', source, re.S))
    programs = re.findall(r'\bName\s+"([^"]+)"(.*?)\bENDHLSL\b', source, re.S)
    for name, budget in BUDGET.items():
        bodies = [body for label, body in programs if label == name]
        if len(bodies) != 1:
            raise ValueError(f'{name} pass missing or repeated')
        words, vertex, fragment = set(), [], []
        local = targets = 0
        for line in re.findall(r'^\s*#\s*(pragma|include_with_pragmas)\s+([^\n]+)', shared + '\n' + bodies[0], re.M):
            directive, content = line
            kind, *choices = content.split()
            if directive == 'include_with_pragmas':
                if kind != f'"{LAYERS}"' or choices:
                    raise ValueError(f'{name} review included keyword groups in {kind}')
                kind, choices = 'multi_compile_fragment', ['_', '_WRITE_RENDERING_LAYERS']
            if kind == 'target' and INDIRECT in choices:
                if choices != ['4.5', INDIRECT]:
                    raise ValueError(f'{name} changed indirect target')
                targets += 1
            if not kind.startswith(('multi_compile', 'shader_feature', 'skip_variants', 'dynamic_branch')):
                continue
            if kind == 'multi_compile_instancing':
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
        if local != targets or local != int(name != 'ParcelSurvey'):
            raise ValueError(f'{name} changed indirect axis or target')
        actual = math.prod(vertex), math.prod(fragment)
        if actual != budget:
            raise ValueError(f'{name} variant space changed from {budget} to {actual}')
        if words != KEYWORDS[name]:
            raise ValueError(f'{name} changed URP keywords {sorted(words ^ KEYWORDS[name])}')


class ValleyVariants(unittest.TestCase):
    def test_source(self):
        verify(SHADER.read_text())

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
        with self.assertRaisesRegex(ValueError, r'Valley variant space changed .*5120'):
            verify(SHADER.read_text().replace('#pragma fragment Fragment',
                                             '#pragma multi_compile_fragment _ EXTRA\n#pragma fragment Fragment'))


if __name__ == '__main__':
    unittest.main()
