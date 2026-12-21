"""Small synthetic paired captures. No Unity, device, recording or personal profile."""
import gzip
import json
from pathlib import Path
import tempfile
from unittest import TestCase
from unittest.mock import patch
from PIL import Image

import watch_metal as metal


class MetalHistory(TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory(prefix='watch-metal-')
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.folder = self.root/'metal'
        self.folder.mkdir()
        size = patch.object(metal, 'SIZE', (4, 2))
        size.start()
        self.addCleanup(size.stop)
        self.create('temporal')

    def create(self, arm, masked=False):
        temporal = arm in ('temporal', 'combined')
        generated = arm in ('interpolation', 'combined')
        dims = (2, 1) if temporal else (4, 2)
        self.rows, self.events, self.shots = {}, [], []
        self.request = dict(arm=arm, opaque='full', mask='on' if masked else 'off')
        for generation, name in enumerate(('fresh', 'repeat', 'east', 'returning'), 1):
            east = name == 'east'
            shot = dict(name=name, action='seek' if generation <= 2 else 'switch')
            self.shots.append(shot)
            sample = dict(arm=arm, opaque='full', shot=name, action=shot['action'], packet='east' if east else 'west',
                          pov=int(east), tick=19, generation=generation, device='test', unity='fixture',
                          worldToCamera=[0]*16, projection=[1]*16, allocated=temporal, dispatchReady=temporal,
                          requested=masked, produced=masked, contextMask=masked, jitterX=0., jitterY=0.,
                          preExposure=1., postExposure=0., exposureTexture=False, hdrInput=True, tonemap='ACES',
                          resolvedSha=metal.sha(b'linear') if temporal else '',
                          interpolationSourceSha=metal.sha(b'real') if generated else '', maskSha='', alphaCopySha='',
                          mapping='NDC/PreviousFrameToCurrentFrame', source='Color', scale=1., threshold=False,
                          componentMax=False, reactiveThreshold=.2, reactiveBinaryValue=1.,
                          depth='D32_SFloat', formats='half', reversed=True, inputW=dims[0], inputH=dims[1],
                          motionW=dims[0], motionH=dims[1], opaqueW=dims[0], opaqueH=dims[1], outputW=4, outputH=2)
            for index in range(3):
                state = ('reset', 'warmup', 'candidate')[index] if generated else 'off'
                event = dict(sample, sequence=len(self.events)+1, submitted=index, reset=index==0, eventState=state,
                             candidateSha='', candidateLinearSha='')
                for key, suffix, stride in (('depthSha', 'r32f', 4), ('velocitySha', 'rg16f', 4),
                                            ('opaqueSha', 'opaque.rgba16f', 8), ('prePostSha', 'alpha.rgba16f', 8)):
                    self.plane(event, key, suffix, bytes(dims[0]*dims[1]*stride))
                self.plane(event, 'preEffectsSha', 'presky.rgba16f',
                           bytes([east, 0x3c])+bytes(dims[0]*dims[1]*8-2))
                if masked:
                    # Half float one in red tonemaps to 0.5 in the HDR shader.
                    self.plane(event, 'opaqueSha', 'opaque.rgba16f', b'\x00\x3c'+bytes(14))
                    self.plane(event, 'maskSha', 'r8', bytes([128, 0]))
                    event.update(maskFormat='R8_UNorm', nonzeroMask=1, alphaCopySha=event['prePostSha'],
                                 maskW=2, maskH=1, contextFormat='R8_UNorm')
                self.image(event, east)
                if state == 'candidate':
                    event['eventState'] = 'copy'
                    self.image(event, east, 'candidate')
                    event['candidateLinearSha'] = metal.sha(b'candidate')
                self.events.append(event)
            self.rows[name] = dict(sample, gpu=sample['device'], rendered=3, pixelsSha256=event['realSha'])

    def image(self, event, marker, kind='real'):
        # The only private blue code is in a single east pixel. Varying
        # the marker must not affect an earlier or reacquired west frame.
        data = bytes([0, 0, int(marker)])+bytes(21)
        with Image.frombytes('RGB', (4, 2), data) as im:
            im.transpose(Image.Transpose.FLIP_TOP_BOTTOM).save(self.folder/f"{event['sequence']:04d}-{kind}.png")
        event[kind+'Sha'] = metal.sha(data)

    def plane(self, event, key, suffix, data):
        event[key] = metal.sha(data)
        (self.folder/f"{event['sequence']:04d}.{suffix}.gz").write_bytes(gzip.compress(data))

    def verify(self):
        (self.folder/'evidence.jsonl').write_text(''.join(json.dumps(e)+'\n' for e in self.events))
        return metal.verify(self.root, self.rows, self.shots, [['fresh', 'repeat', 'returning']], self.request)

    def test_offscreen_paths(self):
        for arm in ('native', 'temporal', 'combined', 'interpolation'):
            with self.subTest(arm=arm):
                self.create(arm, arm == 'combined')
                outcome = self.verify()
                self.assertEqual(outcome['execution']['active'], arm)
                self.assertEqual(outcome['presentation'], 'untested')

    def test_hidden_marker(self):
        self.verify()
        self.image(self.events[-2], True)
        with self.assertRaisesRegex(ValueError, '2/11 in realSha'):
            self.verify()

    def test_stale_generation_even_with_equal_pixels(self):
        self.events[-3]['generation'] -= 1
        with self.assertRaisesRegex(ValueError, 'Stale MetalFX history'):
            self.verify()

    def test_missing_reset(self):
        self.events[-3]['reset'] = False
        with self.assertRaisesRegex(ValueError, 'Missing or stale MetalFX reset'):
            self.verify()

    def test_first_input_not_last_pixel(self):
        self.plane(self.events[-3], 'opaqueSha', 'opaque.rgba16f', b'\1'+bytes(15))
        self.image(self.events[-2], True)
        with self.assertRaisesRegex(ValueError, '1/10 in opaqueSha'):
            self.verify()

    def test_changed_depth(self):
        self.plane(self.events[-3], 'depthSha', 'r32f', b'\1'+bytes(7))
        with self.assertRaisesRegex(ValueError, '1/10 in depthSha'):
            self.verify()

    def test_witness_before_opaque_draws(self):
        # A background may vary with the viewer even on a misplaced pass.
        for event in self.events:
            pixel = bytes([event['pov'], 0x3c]) + bytes(6)
            self.plane(event, 'preEffectsSha', 'presky.rgba16f', pixel*2)
        with self.assertRaisesRegex(ValueError, 'No opaque draw observed'):
            self.verify()

    def test_changed_opaque_draw_before_matching_mask_source(self):
        self.plane(self.events[-3], 'preEffectsSha', 'presky.rgba16f', bytes(16))
        with self.assertRaisesRegex(ValueError, '1/10 in preEffectsSha'):
            self.verify()

    def test_corrupt_draw_evidence(self):
        self.events[0]['preEffectsSha'] = metal.sha(b'clear')
        with self.assertRaisesRegex(ValueError, 'preEffectsSha differs'):
            self.verify()

    def test_corrupt_motion(self):
        self.events[0]['velocitySha'] = metal.sha(b'copied')
        with self.assertRaisesRegex(ValueError, 'velocitySha differs'):
            self.verify()

    def test_failed_activation(self):
        self.events[0]['dispatchReady'] = False
        with self.assertRaisesRegex(ValueError, 'Unproven MetalFX path'):
            self.verify()

    def test_mask_must_come_from_the_captured_sources(self):
        self.create('temporal', masked=True)
        self.verify()
        self.plane(self.events[0], 'maskSha', 'r8', bytes([120, 0]))
        with self.assertRaisesRegex(ValueError, 'Reactive mask disagrees'):
            self.verify()

    def test_duplicated_interpolation_frame(self):
        self.create('interpolation')
        self.events[2]['eventState'] = 'candidate'
        with self.assertRaisesRegex(ValueError, 'Interpolation copy misclassified'):
            self.verify()

    def test_urp_default_before_first_context_reset(self):
        self.events[0]['preExposure'] = 0.
        self.verify()
        self.assertEqual(self.events[0]['preExposure'], 0.)
        self.events[1]['preExposure'] = 0.
        with self.assertRaisesRegex(ValueError, 'Unexpected URP exposure'):
            self.verify()
        self.events[1]['preExposure'] = 1.
        self.events[0]['exposureTexture'] = True
        with self.assertRaisesRegex(ValueError, 'Unexpected URP exposure'):
            self.verify()

    def test_unequal_reset_inputs_are_not_an_output_regression(self):
        left, right = self.events[:3], self.events[3:6]
        metal.exact(left, right)
        for field, expected in (("opaqueSha", "invalid comparison"), ("maskSha", "invalid comparison"),
                                ("realSha", "correctness failure")):
            changed = [dict(right[0], **{field:"changed"}), *right[1:]]
            with self.subTest(field=field), self.assertRaises(metal.InvalidExperiment) as failure:
                metal.exact(left, changed)
            self.assertEqual(failure.exception.classification, expected)

    def test_consumed_exposure_is_still_exact(self):
        self.events[0]['preExposure'] = 0.
        self.events[3]['postExposure'] = 0.125
        with self.assertRaisesRegex(ValueError, '1/4 in postExposure'):
            self.verify()
