"""Exercise active totals and rejection controls without launching a match."""
import json
from pathlib import Path
import tempfile
import unittest

import active_scale
import scale


class IntegratedRoster(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.source = scale.SOURCE.read_bytes()
        cls.base = scale.decode(cls.source)
        cls.limits = scale.check(scale.ROOT, cls.base)["limits"]

    def profile(self, maximum=scale.TRIAL_TOTALS[-1]):
        return active_scale.integrated_profile(self.source, maximum, self.limits)

    def test_exact_rosters_and_storage(self):
        for maximum in scale.TRIAL_TOTALS:
            with self.subTest(maximum=maximum):
                cap = self.profile(maximum)["capacity"]
                _, bounds, graph = scale.inspect_capacity(scale.ROOT, cap)
                self.assertFalse(bounds["headless"])
                self.assertEqual(bounds["integratedTrial"], maximum)
                self.assertEqual(cap["initialMobile"], self.base["capacity"]["initialMobile"])
                self.assertEqual(cap["render"]["drawBatch"], self.base["capacity"]["render"]["drawBatch"])
                self.assertEqual(graph, scale.limits.trace_graph(
                    (scale.ROOT / scale.limits.GRAPH).read_bytes(), bounds["backlog"]))
                trials = scale.trial_rosters(maximum, bounds)
                self.assertEqual([(row["active"], row["participants"]) for row in trials],
                                 [(n, p) for n in scale.TRIAL_TOTALS if n <= maximum
                                  for p in (bounds["players"], bounds["participants"])])
                for row in trials:
                    rosters = row["rosters"]
                    seats, capacity = row["participants"], row["capacity"]
                    self.assertEqual(len(rosters), seats)
                    self.assertEqual(sum(rosters), row["active"])
                    self.assertEqual(max(rosters), capacity)
                    self.assertLessEqual(capacity - min(rosters), 1)
                    self.assertEqual(rosters, sorted(rosters, reverse=True))
                    contacts = seats * (capacity + cap["sites"])
                    self.assertLessEqual(contacts, bounds["contacts"])
                    self.assertLessEqual(contacts, bounds["backlog"])
                    self.assertLessEqual(capacity * bounds["ordersPerActor"], bounds["orders"])
                    for channel in ("wire", "save", "render"):
                        reserve = cap[channel]
                        self.assertLessEqual(contacts, bounds["players"] * (reserve["mobile"] + reserve["sites"]))
                    self.assertLessEqual(seats * capacity, bounds["apertures"])
                # At the upper edge of the enlarged profile a single extra
                # mobile per participant exceeds the shared contact budget.
                if cap["mobile"] > self.base["capacity"]["mobile"]:
                    last = trials[-1]
                    self.assertGreater(last["participants"] * (last["capacity"] + 1 + cap["sites"]),
                                       bounds["contacts"])

    def test_last_slot_and_rejections(self):
        doc = self.profile()
        cap = doc["capacity"]
        self.assertEqual(cap["mobile"], scale.trial_mobile(cap, self.limits))
        for group, field in ((None, "mobile"), ("save", "mobile"), ("wire", "mobile"),
                             ("render", "mobile"), ("render", "apertures"), ("command", "orders"),
                             ("save", "orders"), ("wire", "orders")):
            with self.subTest(group=group, field=field):
                other = self.profile()["capacity"]
                reader = other[group] if group else other
                reader[field] -= 1
                with self.assertRaises(ValueError):
                    changed = scale.decode(scale.encode(dict(doc, capacity=other)))
                    scale.inspect_capacity(scale.ROOT, changed["capacity"])
        for bad in (scale.TRIAL_TOTALS[-1] + 1, 0, True, "100"):
            with self.subTest(total=bad), self.assertRaises(ValueError):
                self.profile(bad)

    def test_diagnostic_only_and_no_relayer(self):
        doc = self.profile()
        compiled = scale.projections(doc)
        self.assertIn(b"!UNITY_EDITOR && !CROSSING_DIAGNOSTICS\n#error ", compiled[scale.STORAGE])
        self.assertNotIn(b"#error", scale.projections(self.base)[scale.STORAGE])
        with self.assertRaises(ValueError):
            active_scale.integrated_profile(scale.encode(doc), scale.TRIAL_TOTALS[0], self.limits)
        with self.assertRaises(ValueError):
            active_scale.qualification(scale.encode(doc), doc["capacity"]["mobile"] + 1, 1)
        doc["capacity"]["headlessTrial"] = True
        with self.assertRaises(ValueError):
            scale.decode(scale.encode(doc))

    def test_overlay_hashes_and_integrated_graph(self):
        doc = self.profile()
        _, bounds, graph = scale.inspect_capacity(scale.ROOT, doc["capacity"])
        with tempfile.TemporaryDirectory() as tmp:
            out = Path(tmp) / "private"
            active_scale.write(out, doc, graph, dict(limits=bounds))
            overlay = (out / "overlay.json").read_bytes()
            self.assertEqual(json.loads((out / "qualification.json").read_bytes())["overlay"], scale.digest(overlay))
            rows = json.loads(overlay)
            catalogue = scale.SOURCE.relative_to(scale.ROOT).as_posix()
            self.assertEqual(set(rows), {catalogue, scale.STORAGE, scale.APERTURES, scale.limits.GRAPH})
            for key, row in rows.items():
                self.assertEqual(row, dict(file=key, before=scale.digest((scale.ROOT / key).read_bytes()),
                                           after=scale.digest((out / key).read_bytes())))
            self.assertEqual(scale.SOURCE.read_bytes(), self.source)
            with self.assertRaises(ValueError):
                active_scale.overlay(out, integrated=scale.TRIAL_TOTALS[-1])
            with self.assertRaises(ValueError):
                active_scale.overlay(Path(tmp) / "mixed", 2, 4, integrated=scale.TRIAL_TOTALS[-1])
