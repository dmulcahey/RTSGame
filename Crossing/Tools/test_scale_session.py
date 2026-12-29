"""Fabricated failure controls. Unity supplies the independent capture evidence."""
import copy
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import scale
import scale_session as session
import watch_stops as stops


class Sessions(unittest.TestCase):
    def setUp(self):
        self.source = '1'*64
        self.base = '2'*64
        self.next = '3'*64
        self.doc = scale.decode(scale.snapshot(scale.SOURCE))
        cursor = dict(tick=89, applied=25, first=25, last=25, inputs=0, sourceSha256=self.source,
                      actors={'hq':dict(id=3, kind='Base', seat=0, x=123, y=456, heading=0)}, pov=0)
        opening = dict(name='hq', action='seek', camera='subject', actor='hq', pose=[0,2,0,38,41,0],
                       cursor=dict(Tick=89, Applied=25, cursor=cursor, fingerprint=self.base),
                       isolate='*', guard=[0,0,40,40])
        self.fixture = dict(version=1, shots=[opening], expected=['hq','hq-absent','hq-restored'])
        self.edit = dict(name='shot', key='CU-Base/gun', width='1.30')

    def plan(self, edits=None):
        choices = session.alternatives(self.doc, edits or [self.edit])
        return session.sequence(self.fixture, choices, self.base, self.next, self.source)

    def test_numeric_reuse(self):
        with patch.object(scale, 'compiler', side_effect=AssertionError('Preview compiled a tool')):
            plan = self.plan([self.edit,dict(self.edit,name='again'),dict(self.edit,name='smaller',width='1.13')])
            shots = stops.prepare(plan, self.source)['shots']
        self.assertEqual([s['name'] for s in shots], ['original','shot','again','smaller','discard'])
        self.assertEqual([s['generation'] for s in shots], [1,2,3,4,5])
        self.assertEqual([s['mm'] for s in shots], [[],[1300,0,0],[1300,0,0],[1130,0,0],[]])

    def test_tower_socket_is_not_a_fourth_axis(self):
        edit = dict(name='tower', key='CU-Tower/gun', socketY='-0.01')
        for change, mm in ((edit,[0,0,0]), (dict(edit,width='1.3'),[1300,0,0])):
            result = session.alternatives(self.doc, [change])['tower']
            self.assertEqual((result['mm'],result['socketY']), (mm,-10))
        with self.assertRaises(ValueError):
            session.alternatives(self.doc, [dict(edit,key='CU-Base/gun')])

    def test_illegal_alternatives(self):
        for change in (dict(name='discard'),dict(name='../../../broken'),dict(key='CU-Base'),
                       dict(key='unknown/gun'),dict(width=0),dict(width=False),dict(height='-0.2'),
                       dict(by=1.1),dict(offset=1)):
            with self.subTest(change=change), self.assertRaises(ValueError):
                self.plan([dict(self.edit, **change)])
        with self.assertRaises(ValueError):
            self.plan([self.edit, self.edit])
        with self.assertRaises(ValueError):
            self.plan([dict(name='native',key='CU-Base/gun',by='1.2')])

    def test_stale_generation_seat_and_cursor(self):
        for change in (lambda s: s[1]['fit'].update(generation=1),
                       lambda s: s[1]['fit'].update(mm=[0]*3),
                       lambda s: s[0].update(guard=None),
                       lambda s: s[1]['cursor']['cursor']['actors']['hq'].update(seat=1),
                       lambda s: s[1]['cursor']['cursor'].update(pov=1),
                       lambda s: s[1].update(action='seek'),
                       lambda s: s[-1].update(name='pretend-reset')):
            spec = json.loads(json.dumps(self.plan()))
            change(spec['shots'])
            with self.subTest(spec=spec), self.assertRaises(ValueError):
                stops.prepare(spec, self.source)

    def test_reset_pick_and_partial_assembly(self):
        shots = stops.prepare(self.plan(), self.source)['shots']
        rows = {}
        for i, shot in enumerate(shots):
            row = dict.fromkeys(stops.POSITION+stops.PRIVATE+stops.CAMERA+stops.SUBJECT, 'same')
            state = self.next if i == 1 else self.base
            row.update(shot, parts=[dict(mesh=state)], frame=10+i, pixelsSha256=state,
                       fit=dict(generation=i+1, picked=3, consumers=[3], settledMs=10,
                                presentation=state, previous=self.next if i == 2 else self.base,
                                physical=self.source))
            rows[shot['name']] = row
        session.responses(None, shots, rows)
        for name, change in (('shot',dict(picked=8)), ('shot',dict(physical=self.next)),
                             ('shot',dict(previous=self.next)), ('shot',dict(consumers=[])),
                             ('discard',dict(presentation=self.next))):
            copy_rows = copy.deepcopy(rows)
            copy_rows[name]['fit'].update(change)
            with self.subTest(change=change), self.assertRaises(ValueError):
                session.responses(None, shots, copy_rows)
        for change in (dict(parts=[]),dict(pixelsSha256=self.next),dict(parts=[dict(mesh='bad')])):
            copy_rows = copy.deepcopy(rows)
            copy_rows['discard'].update(change)
            with self.subTest(change=change), self.assertRaises(ValueError):
                session.responses(None, shots, copy_rows)

    def test_prepare_rejects_missing_project_before_staging(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            with patch.object(session, 'attached_watch'), patch.object(session, 'PROJECT', root/'Crossing'), patch.object(session, 'SEAL', root/'seal'), \
                    patch.object(session, 'launch') as launch:
                with self.assertRaisesRegex(ValueError, 'Expected the Crossing project'):
                    session.prepare('1'*32)
                launch.assert_not_called()

    def test_prepare_checks_process_access_before_staging(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            with patch.object(session, 'attached_watch'), patch.object(session, 'SEAL', root/'seal'), patch.object(session, 'INSPECTION', root/'overlay'), \
                    patch('toolchain.resolve'), patch.object(session, 'launch') as launch, \
                    patch.object(session.watch.isolation, 'preflight', side_effect=SystemExit('no ps')) as probe:
                with self.assertRaisesRegex(SystemExit, 'no ps'):
                    session.prepare('1'*32)
                probe.assert_called_once_with('editor')
                launch.assert_not_called()
                self.assertFalse(any(root.iterdir()))

    def test_prepare_requires_attached_owned_copy_before_build(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            with patch.object(session, 'SEAL', root/'seal'), patch('toolchain.resolve'), \
                    patch.object(session.watch.isolation, 'preflight'), patch.object(session, 'launch') as launch, \
                    patch.object(session, 'attached_watch', side_effect=ValueError('Wrong workspace owner')) as check:
                with self.assertRaisesRegex(ValueError, 'Wrong workspace owner'):
                    session.prepare('2'*32)
                check.assert_called_once_with(session.PROJECT,'2'*32)
                launch.assert_not_called()
                self.assertFalse(any(root.iterdir()))

    def test_publication_dependencies(self):
        with tempfile.TemporaryDirectory() as temp:
            project = Path(temp) / 'Crossing'
            with patch.object(session, 'PROJECT', project):
                with self.assertRaisesRegex(ValueError, 'Expected the Crossing project'):
                    session.publication_inputs()
                with patch('toolchain.resolve', return_value={'versions':{'dotnet':'valid'}}):
                    with self.assertRaises(ValueError):
                        session.publication_inputs()
                    folder = project/'Tools/Scale'
                    folder.mkdir(parents=True)
                    (folder/'Scale.csproj').write_text('project')
                    program = folder/'Program.cs'
                    program.write_text('original')
                    before = session.publication_inputs()
                    program.write_text('changed')
                    self.assertNotEqual(before, session.publication_inputs())

    def test_scale_session_requires_the_backend_specific_entry_point(self):
        with tempfile.TemporaryDirectory() as folder:
            contents = Path(folder) / "Fixture.app/Contents"
            with patch.object(session.watch, 'PLAYER', contents / 'MacOS/The Crossing'):
                for filename in ('Assembly-CSharp.dll', 'global-metadata.dat'):
                    item = contents / filename
                    item.parent.mkdir(parents=True, exist_ok=True)
                    item.write_bytes(b"ScaleSession")
                    with patch.object(stops, 'backend_inputs', return_value=[item]) as select:
                        self.assertIn("Contents/" + filename, session.binaries())
                        select.assert_called_once_with(contents)
                        item.write_bytes(b"stale")
                        with self.assertRaisesRegex(ValueError, 'Watch diagnostic'):
                            session.binaries()

    def test_source_build_and_player_guard(self):
        with tempfile.TemporaryDirectory() as folder:
            seal = Path(folder) / 'stamp.json'
            seal.write_text(json.dumps(dict(source={'a':'b'},player={'p':'q'},defines=['CROSSING_DIAGNOSTICS'])))
            with patch.object(session, 'SEAL', seal), patch.object(session, 'inputs', return_value={'a':'b'}) as source, \
                    patch.object(session, 'binaries', return_value={'p':'q'}) as binaries:
                session.check_build()
                binaries.return_value = {'p':'stale'}
                with self.assertRaises(ValueError):
                    session.check_build()
                binaries.return_value = {'p':'q'}
                source.return_value = {'a':'stale'}
                with self.assertRaises(ValueError):
                    session.check_build()


if __name__ == '__main__':
    unittest.main()
