"""Controlled local position inputs. No player, simulation or real recordings."""
import copy
import json
from pathlib import Path
import tempfile
import unittest

import positions as p


class PositionTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.index = self.root / 'index.json'
        self.match = self.root / 'demo.rcm'
        self.match.write_bytes(b'private test history')
        self.record = self.root / 'stop.json'
        self.item = dict(key='hidden', requires=['scenario'], purpose='Contact loss', workload='Two commands',
                         assertions=['Check the contact is hidden'], replay='demo.rcm', staged=False,
                         receipt='stop.json')
        self.stop = dict(Tick=12, Applied=6, RestoredTick=10, fingerprint='F'*64,
                         cursor=dict(tick=12, first=5, last=7, inputs=1, applied=6, pov=0, rules='12345678',
                                     sourceSha256=p.sha(self.match), actors={'unit': dict(id=7, seat=0)}),
                         observations=dict(Paused=True, Tick=12, BoardCode='88888888', SurveyStamp='0123456789ABCDEF'),
                         original=dict(Staged=False, CanWatch=False, StartTick=10, EndTick=12, InputCount=7,
                                       BoardCode='88888888', SurveyStamp='0123456789ABCDEF',
                                       paired=True, SeatCount=p.stops.participant_limits()[0], participants=None))
        self.pin(self.stop)

    def pin(self, spec):
        self.record.write_text(json.dumps(spec))
        self.item['receiptSha256'] = p.sha(self.record)

    def rows(self, *items, keys=(), find=''):
        self.index.write_text(json.dumps(dict(version=1, positions=items or [self.item])))
        return list(p.resolve(self.index, p.select(self.index, keys, find)))

    def test_discover_and_restore_paused_boundary(self):
        rows = self.rows(find='CONTACT')
        self.assertEqual(rows, self.rows(keys=['hidden']))
        self.assertEqual(rows[0]['authority'], self.stop['fingerprint'])
        self.assertEqual(rows[0]['cursor']['inputs'], 1)
        self.assertTrue(rows[0]['paused'])
        with self.assertRaisesRegex(ValueError, 'no Watch sequence'):
            p.watch_plan(rows)
        commands, owners = p.plan(rows, self.root)
        self.assertEqual(commands[0]['args'], ['verify', str(self.match.resolve())])
        self.assertEqual(commands[1]['args'][:-1],
                         ['replay', str(self.match.resolve()), '--at', '12', '--applied', '6', '--case'])
        case = json.loads(Path(commands[1]['args'][-1]).read_text())
        self.assertEqual((case['tick'], case['applied'], case['perspective'], case['actors']),
                         (12, 6, 0, {'unit': {'id': 7}}))

    def test_no_empty_actor_selectors(self):
        self.stop['cursor']['actors'] = {}
        self.pin(self.stop)
        case = p.plan(self.rows(), self.root)[0][1]['args'][-1]
        self.assertNotIn('actors', json.loads(Path(case).read_text()))

    def test_staged_sequence_switch_and_shared_archive(self):
        self.stop['original'].update(Staged=True, CanWatch=True)
        other = copy.deepcopy(self.stop)
        other['cursor'].update(pov=-1, actors={})
        shots = [dict(name='seat', cursor=self.stop, camera='home', action='seek'),
                 dict(name='all', cursor=other, camera='overview', action='switch')]
        self.pin(dict(version=1, shots=shots, expected=['seat', 'all']))
        seat = dict(self.item, shot='seat', staged=True)
        full = dict(seat, key='observer', shot='all')
        rows = self.rows(seat, full)
        self.assertEqual([r['cursor']['pov'] for r in rows], [0, -1])
        commands, owners = p.plan(rows, self.root)
        self.assertEqual([c['args'][0] for c in commands], ['verify', 'replay', 'replay'])
        self.assertNotIn('--case', commands[-1]['args'])
        for invalid in (dict(seat, staged=False), dict(seat, shot='unknown')):
            with self.assertRaises(ValueError):
                self.rows(invalid)
        other['original']['CanWatch'] = False
        self.pin(dict(version=1, shots=shots, expected=['seat', 'all']))
        with self.assertRaisesRegex(ValueError, 'audience|perspective'):
            self.rows(dict(seat, receiptSha256=self.item['receiptSha256']))

    def test_several_cameras_can_share_one_cursor_without_duplicate_commands(self):
        self.stop['cursor'].update(pov=-1, actors={})
        self.stop['original'].update(CanWatch=True)
        self.pin(dict(version=1, expected=['one', 'two'], shots=[
            dict(name='one', cursor=self.stop, camera='home', action='seek'),
            dict(name='two', cursor=self.stop, camera='overview', action='hold')]))
        rows = self.rows(dict(self.item, shot='one'), dict(self.item, shot='two', key='wide'))
        commands, owners = p.plan(rows, self.root)
        self.assertEqual(len(commands), 2)
        self.assertEqual(owners, {'hidden': 'hidden', 'wide': 'hidden'})
        import watch
        path = self.root / 'watch.json'
        path.write_text(json.dumps(p.watch_plan(rows)))
        batch = watch.inventory(path)
        self.assertEqual(batch['expected'], ['hidden'])
        self.assertEqual(batch['cases'][0]['sequence'], str(self.record.resolve()))

    def test_changed_survey_rejected_even_with_the_same_board_code(self):
        for field in ('original', 'observations'):
            for stamp in (None, 1, '01234567', 'X123456789ABCDEF', '0123456689ABCDEE'):
                altered = copy.deepcopy(self.stop)
                altered[field]['SurveyStamp'] = stamp
                self.pin(altered)
                with self.subTest(field=field, stamp=stamp), self.assertRaisesRegex(ValueError, 'survey'):
                    self.rows()
        # Two internally consistent receipts for the same recording must agree.
        altered = copy.deepcopy(self.stop)
        altered['original']['SurveyStamp'] = altered['observations']['SurveyStamp'] = '0123456689ABCDEE'
        self.pin(self.stop)
        first = self.item.copy()
        self.record = self.root / 'other.json'
        self.pin(altered)
        other = dict(self.item, key='second', receipt=self.record.name)
        with self.assertRaisesRegex(ValueError, 'Conflicting surveys'):
            self.rows(first, other)

    def test_new_replay_must_match_even_a_well_formed_replacement(self):
        row, = self.rows()
        p.compare(row, self.stop)
        for invalid in (dict(fingerprint='a'*64), dict(cursor=dict(self.stop['cursor'], pov=1)),
                        dict(cursor=dict(self.stop['cursor'], applied=7, inputs=2)),
                        dict(original=dict(self.stop['original'], Staged=True)),
                        dict(cursor=dict(self.stop['cursor'], rules='87654321')),
                        dict(observations=dict(self.stop['observations'], Paused=False))):
            with self.assertRaisesRegex(ValueError, 'changed replay position'):
                p.compare(row, dict(self.stop, **invalid))

    def test_changed_receipt_recording_and_rebound_cursor(self):
        self.record.write_bytes(b'{')
        with self.assertRaisesRegex(ValueError, 'changed receipt'):
            self.rows()
        self.pin(self.stop)
        self.match.write_bytes(b'other replay')
        with self.assertRaisesRegex(ValueError, 'invalid SUITE cursor'):
            self.rows()
        self.stop['cursor'].update(sourceSha256=p.sha(self.match), inputs=2)
        self.pin(self.stop)
        with self.assertRaisesRegex(ValueError, 'invalid SUITE cursor'):
            self.rows()
        self.stop['cursor'].update(inputs=1)
        for invalid in (dict(fingerprint='bad'), dict(Tick=1), dict(Applied=7),
                        dict(original=dict(self.stop['original'], Staged=1))):
            self.pin(dict(self.stop, **invalid))
            with self.assertRaises(ValueError):
                self.rows()

    def test_exact_interval_and_refused_perspectives(self):
        row, = self.rows()
        start, command = p.window(row, 0)
        self.assertEqual(start, 12)
        self.assertEqual(command['args'][2:], ['--at', '12', '--inputs', '0', '--ticks', '0',
                                               '--ai', 'recorded', '--end-applied', '6'])
        self.assertEqual(p.workload(row, start)['args'][2:], ['--work-from', '12', '--seat', '0',
                                                              '--at', '12', '--applied', '6'])
        for lead in (-1, 3):
            with self.assertRaisesRegex(ValueError, 'Interval'):
                p.window(row, lead)
        with self.assertRaisesRegex(ValueError, 'seat'):
            p.window(dict(row, cursor=dict(row['cursor'], pov=-1)), 0)

    def test_trajectory_and_cursor_both_required(self):
        row, = self.rows()
        row['original'].update(Seed=None, BoardCode='88888888')
        clip = copy.deepcopy(row)
        clip['original'].update(StartTick=12, InputCount=1)
        clip['cursor'].update(first=0, last=1, applied=1, sourceSha256='c'*64)
        outputs = dict(seat=0, tick=12, inputs=1, observations=2, states='1'*64, views='2'*64,
                       final=row['authority'], **{'from': 12})
        before = dict(start=5, applied=6, outputs=outputs)
        after = dict(start=0, applied=1, outputs=outputs)
        p.equivalent(row, clip, before, after, 12)
        for delta in (dict(states='3'*64), dict(views='4'*64), dict(seat=1),
                      dict(inputs=0), dict(observations=1), dict(final='5'*64)):
            with self.assertRaisesRegex(ValueError, 'trajectory'):
                p.equivalent(row, clip, before, dict(after, outputs=dict(outputs, **delta)), 12)
        for delta in (dict(authority='6'*64), dict(paused=False),
                      dict(cursor=dict(clip['cursor'], inputs=2)), dict(cursor=dict(clip['cursor'], pov=1)),
                      dict(original=dict(clip['original'], SurveyStamp='0123456689ABCDEE')),
                      dict(original=dict(clip['original'], Staged=True)), dict(original=dict(clip['original'], Seed=1))):
            with self.assertRaisesRegex(ValueError, 'boundary'):
                p.equivalent(row, dict(clip, **delta), before, after, 12)
        with self.assertRaisesRegex(ValueError, 'boundary'):
            p.equivalent(row, clip, before, dict(after, start=1), 12)

    def test_roster_receipt_keeps_last_seat_and_rejects_first_stale_id(self):
        _, maximum = p.stops.participant_limits()
        people = [dict(Id=i, Bank=0) for i in range(maximum)]
        self.stop['original'].update(SeatCount=maximum, paired=False, participants=people)
        self.stop['cursor'].update(pov=maximum-1, actors={'unit': dict(id=7, seat=maximum-1)})
        self.pin(self.stop)
        row, = self.rows()
        start, _ = p.window(row, 0)
        self.assertEqual(p.workload(row, start)['args'][5], str(maximum-1))
        for change in (dict(pov=maximum), dict(pov=True), dict(actors={'unit': dict(id=7, seat=maximum)})):
            self.pin(dict(self.stop, cursor=dict(self.stop['cursor'], **change)))
            with self.subTest(change=change), self.assertRaises(ValueError):
                self.rows()
        for change in (dict(SeatCount=maximum-1, participants=people[:-1]), dict(paired=True),
                       dict(participants=[*people[:-1], people[0]]), dict(SeatCount=maximum+1)):
            self.pin(dict(self.stop, original=dict(self.stop['original'], **change)))
            with self.subTest(change=change), self.assertRaises(ValueError):
                self.rows()

    def test_issue_import_binds_only_the_captured_report(self):
        attrs = {'view.Tick':12, 'view.ConfigRevision':1, 'view.Stock':220, 'view.Rare':0,
                 'subject.Health':15, 'subject.X':90, 'subject.Y':60}
        note = dict(version=1, viewer=0, tick=12, applied=6, inputs=1, checkpoint=10, replay=True,
                    hasSeed=False, seed=0, stock=220, rare=0, revision=1, eventSerial=4, paused=True,
                    inspected=7, selected=[7], expectation='Actor', flight=[dict(viewer=0)],
                    contacts=[dict(id=7, seat=0, kind='Worker', x=90, y=60, health=15),
                              dict(id=8, seat=1, kind='Heavy', x=92, y=61, health=200)])
        steps = dict(version=3, perspective=0, tick=12, applied=6, actors={'subject': dict(id=7, seat=0)},
                     steps=[dict(expect=attrs), dict(order={'action':'Pause'})])
        cursor, report = p.issue_opening(note, steps)
        self.assertEqual(cursor, dict(pov=0, tick=12, applied=6, actors={'subject': dict(id=7)}))
        self.assertEqual(report['version'], 3)
        self.assertEqual(len(report['steps']), 1)
        self.assertEqual(report['steps'][0]['expect']['count.*.*'], 2)
        self.assertEqual(report['steps'][0]['expect']['u8.Health'], 200)
        commands, _ = p.plan([dict(key='issue', replay=str(self.match), cursor=cursor, snapshot=report)], self.root)
        self.assertEqual([r['args'][0] for r in commands], ['verify', 'replay', 'run'])
        self.assertIn('--case', commands[1]['args'])
        self.assertEqual(json.loads(Path(commands[2]['args'][1]).read_bytes()), report)
        self.assertEqual(p.issue_opening(dict(note, expectation='None'), None)[0], cursor)
        # Only the event cursor is wide. Keep both signed seed boundaries.
        for value in (0, 2**31, 2**32+1, 2**63-1):
            for seed in (-2**31, 2**31-1):
                _, wide = p.issue_opening(dict(note, eventSerial=value, seed=seed), steps)
                self.assertEqual(wide['steps'][0]['expect']['view.EventSerial'], value)
        for value in (False, True, -1, 2**63, 1.0, '1', None, [], {}):
            with self.subTest(eventSerial=value), self.assertRaisesRegex(ValueError, 'Invalid issue cursor'):
                p.issue_opening(dict(note, eventSerial=value), steps)
        for seed in (-2**31-1, 2**31, True):
            with self.subTest(seed=seed), self.assertRaisesRegex(ValueError, 'Invalid issue cursor'):
                p.issue_opening(dict(note, seed=seed), steps)
        for delta in (dict(viewer=-1), dict(viewer=True), dict(viewer=1), dict(selected=[8]),
                      dict(inspected=9), dict(contacts=note['contacts']*2), dict(flight=[dict(viewer=1)]),
                      dict(expectation='None'), dict(inputs=7), dict(stock={'ge':0})):
            with self.assertRaises(ValueError):
                p.issue_opening(dict(note, **delta), steps)
        for bad in (None, dict(steps, version=2), dict(steps, version=4),
                    dict(steps, applied=5), dict(steps, perspective=1), dict(steps, tick=13),
                    dict(steps, actors={'subject': dict(id=8, seat=1)}), dict(steps, steps=[]),
                    dict(steps, steps=[dict(expect={**attrs, 'subject.Health':16})])):
            with self.assertRaises(ValueError):
                p.issue_opening(note, bad)

    def test_issue_flight_keeps_per_command_maxima_and_distinct_pressure_reads(self):
        first = dict(frame=9, tick=1, applied=-1, viewer=0, wall=3.5, gapMs=130, pressureFrame=7,
                     liveWatch=False, requestedX=0, achievedX=0,
                     pressureSampled=True, thermalState=0, lowPower=True, memoryWarning=False,
                     metalAllocated=4350, metalRecommended=8000, march=3, submitted=3, decided=2,
                     pointerQueueMs=125, previewMs=13, decisionMs=-1, acceptanceMs=-1, movementMs=-1)
        second = dict(first, frame=10, wall=3.6, decided=3, gapMs=100, decisionMs=45, acceptanceMs=45)
        last = dict(second, frame=14, tick=2, wall=4, gapMs=10, pressureFrame=14, march=4, submitted=4,
                    pointerQueueMs=-1, previewMs=12, decisionMs=-1, acceptanceMs=-1)
        note = dict(flight=[first, second, last], replay=False, tick=2, viewer=0, applied=5, hitchFrame=9)
        summary = p.issue_flight(note)
        self.assertEqual((summary['frames'], summary['pressurePolls'], summary['longestGapMs']), (3, 2, 130))
        # Change an independent poll, so duplicate-poll consistency cannot
        # mask an invalid native reading. MatchIssue.FlightFrame uses uint64.
        for allocated in (0, 2**64-1):
            valid = dict(last, thermalState=3, metalAllocated=allocated, metalRecommended=2**64-1)
            self.assertEqual(p.issue_flight(dict(note, flight=[first, valid]))['pressurePolls'], 2)
        unavailable = dict(last, pressureSampled=False, metalRecommended=0)
        self.assertEqual(p.issue_flight(dict(note, flight=[first, unavailable]))['pressurePolls'], 1)
        for edit in (dict(pressureFrame=6), dict(thermalState=4), dict(thermalState=True),
                     dict(metalRecommended=0), dict(metalRecommended=2**64), dict(metalAllocated=2**64)):
            with self.subTest(edit=edit), self.assertRaisesRegex(ValueError, 'Invalid flight pressure sample'):
                p.issue_flight(dict(note, flight=[first, dict(last, **edit)]))
        self.assertEqual(summary['localMaxima']['previewMs'], dict(ms=13, sequence=3, frame=9))
        self.assertEqual(summary['localMaxima']['pointerQueueMs'], dict(ms=125, sequence=3, frame=9))
        self.assertEqual(summary['localMaxima']['acceptanceMs']['sequence'], 3)
        self.assertIsNone(summary['localMaxima']['movementMs'])
        for edit in (dict(frame=9), dict(viewer=1), dict(tick=3), dict(applied=0), dict(wall=3.4),
                     dict(pressureFrame=11), dict(metalAllocated=4351), dict(movementMs=-0.1),
                     dict(gapMs=float('nan')), dict(decisionMs=float('inf')), dict(pointerQueueMs=-2)):
            with self.subTest(edit=edit), self.assertRaises(ValueError):
                p.issue_flight(dict(note, flight=[first, dict(second, **edit), last]))
        replay = dict(first, applied=2, submitted=0, decided=0, march=0, requestedX=1)
        self.assertEqual(p.issue_flight(dict(note, replay=True, flight=[replay]))['frames'], 1)
        live = dict(replay, liveWatch=True, requestedX=8, achievedX=4.5)
        changed = dict(live, frame=10, requestedX=2, achievedX=0)
        speeds = p.issue_flight(dict(note, replay=True, flight=[live, changed]))
        self.assertEqual((speeds['liveWatch'], speeds['requestedX'], speeds['lowestAchievedX']), (True, [2, 8], 4.5))
        for invalid in (dict(liveWatch=False), dict(achievedX=float('inf')), dict(requestedX=0)):
            with self.subTest(invalid=invalid), self.assertRaises(ValueError):
                p.issue_flight(dict(note, replay=True, flight=[live, dict(changed, **invalid)]))
        for bad in (dict(note, hitchFrame=10, flight=[first]), dict(note, replay=True, flight=[dict(replay, march=1)])):
            with self.assertRaises(ValueError):
                p.issue_flight(bad)

    def test_issue_lookup_keeps_the_original_sidecars_pinned(self):
        self.match.rename(self.root / 'match.rcm')
        note, steps = self.root / 'issue.json', self.root / 'steps.json'
        self.stop['cursor'].update(last=6, actors={'subject':dict(id=7, seat=0)})
        self.stop['original'].update(arena='Ridge', Seed=None, BoardCode='88888888', InputCount=6,
                                     FinalFingerprint=self.stop['fingerprint'], CanWatch=True)
        self.pin(self.stop)
        note.write_text(json.dumps(dict(replay=True, inspected=7, selected=[7], tick=12, applied=6, inputs=1,
                                        viewer=0, contacts=[dict(id=7, seat=0)],
                                        checkpoint=10, board='88888888', surveyStamp=self.stop['original']['SurveyStamp'],
                                        rules='12345678', paused=True,
                                        hasSeed=False, seed=0, finalFingerprint=self.stop['fingerprint'],
                                        sourceSha256=self.stop['cursor']['sourceSha256'])))
        row = dict(self.item, replay='match.rcm', capture=p.issue_files(self.root))
        self.rows(row)
        original = note.read_bytes()
        # A changed survey can share the eight-digit display code.
        note.write_text(json.dumps(dict(json.loads(original), surveyStamp='0123456689ABCDEE')))
        with self.assertRaisesRegex(ValueError, 'authoritative replay'):
            self.rows(dict(row, capture=p.issue_files(self.root)))
        note.write_bytes(original)
        steps.write_bytes(b'{}')
        with self.assertRaisesRegex(ValueError, 'Changed issue'):
            self.rows(row)
        row['capture'] = p.issue_files(self.root)
        self.rows(row)
        for path in (note,steps):
            prior = path.read_bytes()
            path.write_bytes(b'changed')
            with self.assertRaisesRegex(ValueError, 'Changed issue'):
                self.rows(row)
            path.write_bytes(prior)
        for edit in (dict(pov=1), dict(pov=-1), dict(actors={'subject':dict(id=8, seat=0)})):
            self.pin(dict(self.stop, cursor=dict(self.stop['cursor'], **edit)))
            with self.assertRaisesRegex(ValueError, 'authoritative replay'):
                self.rows(dict(row, receiptSha256=self.item['receiptSha256']))

    def test_no_silent_omission_or_unlabelled_inputs(self):
        for kwargs in (dict(keys=['missing']), dict(keys=['hidden', 'hidden']), dict(find='unrelated')):
            with self.assertRaises(ValueError):
                self.rows(**kwargs)
        with self.assertRaisesRegex(ValueError, 'duplicate'):
            self.rows(self.item, self.item)
        for update in (dict(key='../escape'), dict(requires=[]), dict(assertions=['']), dict(workload=' '),
                       dict(staged=0), dict(staged=True), dict(receiptSha256=''), dict(extra=True)):
            with self.assertRaises(ValueError):
                self.rows(dict(self.item, **update))
        self.index.write_text('{"version":1,"version":1}')
        with self.assertRaisesRegex(ValueError, 'Duplicate'):
            p.select(self.index, [], '')


if __name__ == '__main__':
    unittest.main()
