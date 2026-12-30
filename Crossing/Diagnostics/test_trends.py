from pathlib import Path
import gzip
import hashlib
import json
import tempfile
import unittest

import discovery
import discovery_proof
import runner
import trends


class TrendTests(unittest.TestCase):
    def test_synthetic_screens(self):
        for name, checks in discovery_proof.synthetic().items():
            self.assertTrue(checks, name)
            self.assertEqual([k for k, passed in checks.items() if not passed], [], name)

    def test_incomplete_allocation_schedule(self):
        extra = {t: 4*trends.MIB if 600 <= t <= 3300 else 0 for t in range(300, 3601, 300)}
        self.assertTrue(discovery_proof.allocation_schedule(extra))
        for tick in range(600, 3301, 300):
            self.assertFalse(discovery_proof.allocation_schedule({**extra, tick:0}))
        self.assertFalse(discovery_proof.allocation_schedule({**extra, 3600:4*trends.MIB}))

    def test_memory_requires_both_floors(self):
        rows = [dict(managed=x*trends.MIB, workingSet=x*trends.MIB) for x in [1]*3+[5]*3+[17]*3]
        self.assertIsNotNone(trends.memory(rows))
        self.assertIsNone(trends.memory(rows[:-1]))
        self.assertIsNone(trends.memory([dict(s, workingSet=100) for s in rows]))
        rows[3]["managed"] -= 1
        self.assertIsNone(trends.memory(rows))

    def test_wrong_seat_and_early_drought(self):
        receipt = dict(fault="drought", target=dict(seat=0), tick=165)
        data = dict(case=dict(rate=30), key="case", result=dict(tickMs=dict(overBudget=0)))
        for tick, loads, detected in [(2700,[0,15], True), (2699,[0,15], False),
                                       (2700,[0,14], False), (2700,[15,0], False)]:
            data["samples"] = [dict(tick=tick, deliveries=loads, damageEvents=0)]
            alerts = trends.local(data)
            self.assertEqual(discovery_proof.accepts("drought", alerts, receipt), detected)
        self.assertEqual(alerts[0]["seat"], 1)

    def test_outlier_excludes_repeated_or_mixed_boards(self):
        data = [dict(key=str(i), case=dict(board=str(i), compact=False, west="FarShore"),
                     opening=dict(tick=9000, orders=50, units=20, damageEvents=0)) for i in range(5)]
        data[-1]["opening"]["units"] = 10
        self.assertEqual(trends.outliers(data)[0][0]["direction"], "low")
        data[-1]["case"]["compact"] = True
        self.assertEqual(trends.outliers(data * 3), ([], 0))

    def test_trace_integrity_and_gzip(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "001"
            path.mkdir()
            data = b'{"tick":300}\n{"tick":555}\n'
            runner.save(path.parent / "complete.json", dict(trace=hashlib.sha256(data).hexdigest()))
            target = path / "checkpoints.jsonl.gz"
            target.write_bytes(gzip.compress(data))
            self.assertEqual(len(list(trends.read_trace(path, 300, 555))), 2)
            target.write_bytes(gzip.compress(data.replace(b":", b": ")))
            with self.assertRaisesRegex(ValueError, "Changed checkpoint"):
                list(trends.read_trace(path, 300, 555))
            target.write_bytes(gzip.compress(data))
            runner.save(path.parent / "complete.json", {})
            with self.assertRaisesRegex(ValueError, "Changed checkpoint"):
                list(trends.read_trace(path, 300, 555))
            target.write_bytes(gzip.compress(data.splitlines()[0]))
            with self.assertRaisesRegex(ValueError, "Incomplete"):
                list(trends.read_trace(path, 300, 555))

    def test_state_repeat_does_not_confirm_timing(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            case, repeat = root / "case", root / "repeat"
            for folder in (case, repeat):
                folder.mkdir()
                runner.save(folder/"case.json", dict(rate=30, rules="x", board="fixture,0123456789ABCDEF", code="88888888", west="FarShore",
                            starts=0, ticks=601, measurementVersion=1, interval=601,
                            **discovery.pairs.fixture_roster()))
                runner.save(folder/"manifest.json", dict(platform="test"))
                audit = folder / "audit.json"
                runner.save(audit, dict(tick=601, banks=[dict(deliveries=5)]*2, omitted=0,
                            map=dict(banks=[dict(pad=i) for i in (0,1)])))
                runner.save(folder/"report.json", dict(status="passed", kind="window", winner=-1,
                            auditHash=hashlib.sha256(audit.read_bytes()).hexdigest(), tick=601,
                            stateHash="same", reproduced=True))
                runner.save(folder/"result.json", dict(status="passed", tick=601, winner=-1, stateHash="same",
                            tickMs=dict(overBudget=3 if folder==case else 0, firstOverBudgetTick=400,
                                        postWarmupPeak=40, postWarmupPeakTick=500)))
                (folder/"checkpoints.jsonl").write_text(json.dumps(dict(tick=601, managed=1, workingSet=1,
                    collections=0, orders=1, deliveries=[5,5], damageEvents=0, units=1, history="same")))
            groups = discovery.analyze(root, [case])
            discovery.finish(root, groups, {"case":"repeat"})
            self.assertEqual(groups[0]["result"], "not observed again")
