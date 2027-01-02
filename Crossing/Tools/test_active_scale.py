"""Check storage and staged opening plans, independently of runtime activity."""
import argparse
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

    def profile(self, maximum=scale.TRIAL_TOTALS[-1], shares=None):
        return active_scale.integrated_profile(self.source, maximum, self.limits, shares)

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
                self.assertEqual([(row["requested"], row["participants"], row["kind"]) for row in trials],
                                 [(n, p, kind) for n in scale.TRIAL_TOTALS if n <= maximum
                                  for p in (bounds["players"], bounds["participants"])
                                  for kind in ("combined-roster", "active-roster")])
                for row in trials:
                    rosters = row["rosters"]
                    seats, capacity = row["participants"], row["capacity"]
                    self.assertEqual(len(rosters), seats)
                    self.assertEqual(sum(rosters), row["active"])
                    self.assertEqual(row["shares"], [n + 1 for n in rosters])
                    self.assertEqual(sum(row["shares"]), row["combined"])
                    self.assertEqual(row["combined"], row["requested"] +
                                     (seats if row["kind"] == "active-roster" else 0))
                    self.assertEqual(max(rosters), capacity)
                    self.assertLessEqual(capacity - min(rosters), 1)
                    self.assertEqual(rosters, sorted(rosters, reverse=True))
                    contacts = seats * (capacity + bounds["initialSites"])
                    self.assertLessEqual(seats * capacity, bounds["players"] * cap["mobile"])
                    self.assertLessEqual(contacts, bounds["contacts"])
                    self.assertLessEqual(contacts, bounds["backlog"])
                    self.assertLessEqual(capacity * bounds["ordersPerActor"], bounds["orders"])
                    for channel in ("wire", "save", "render"):
                        reserve = cap[channel]
                        self.assertLessEqual(contacts, bounds["players"] * (reserve["mobile"] + reserve["sites"]))
                    self.assertLessEqual(seats * capacity, bounds["apertures"])
                self.assertEqual(cap["mobile"], self.base["capacity"]["mobile"])
                self.assertEqual(cap["sites"], self.base["capacity"]["sites"])

    def test_combined_openings_and_mobile_controls(self):
        # These are the specified workloads. Changing storage or tuning the live
        # host policy must never silently change either denominator.
        for total, seats, per_seat in ((4000, 2, 2000), (16000, 8, 2000),
                                       (31500, 2, 15750), (37000, 8, 4625),
                                       (50000, 2, 25000), (50000, 8, 6250)):
            with self.subTest(total=total, seats=seats):
                trials = scale.trial_rosters(total, self.limits)
                combined, mobile = [t for t in trials if t["participants"] == seats and t["requested"] == total]
                self.assertEqual(combined["shares"], [per_seat] * seats)
                self.assertEqual(combined["rosters"], [per_seat - 1] * seats)
                self.assertEqual(mobile["rosters"], [per_seat] * seats)
                self.assertEqual(mobile["combined"], total + seats)

    def test_unequal_combined_shares_reserve_largest_seat_and_reject_stale_storage(self):
        shares = active_scale.seat_counts("30000,20000")
        total = sum(shares)
        cap = self.profile(total, shares)["capacity"]
        _, bounds, _ = scale.inspect_capacity(scale.ROOT, cap)
        row = scale.trial_rosters(total, bounds, bounds["combinedShares"])[-1]
        self.assertEqual((row["kind"], row["shares"], row["capacity"]), ("combined-roster", shares, 29999))
        self.assertEqual(row["rosters"], [29999, 19999])
        self.assertGreaterEqual(cap["mobile"], row["capacity"])
        self.assertGreaterEqual(bounds["apertures"], len(shares) * row["capacity"])
        # A split preserving the total can still exceed the per-seat policy.
        excess = cap["mobile"] + 2  # one founding site and one unsupported mobile
        cap["combinedShares"] = [excess, total-excess]
        with self.assertRaisesRegex(ValueError, "mobile slots"):
            scale.inspect_capacity(scale.ROOT, cap)
        eight = [8000,7000,7000,6000,6000,6000,5000,5000]
        cap = self.profile(total, eight)["capacity"]
        _, bounds, _ = scale.inspect_capacity(scale.ROOT, cap)
        self.assertLessEqual(len(eight) * (max(eight)-1+bounds["initialSites"]), bounds["contacts"])
        unequal_total = 37000
        unequal = [6500, 5500, 5000, 4500, 4500, 4000, 3500, 3500]
        cap = self.profile(unequal_total, unequal)["capacity"]
        _, bounds, _ = scale.inspect_capacity(scale.ROOT, cap)
        row = scale.trial_rosters(unequal_total, bounds, unequal)[-1]
        self.assertEqual(row["shares"], unequal)
        self.assertEqual(row["active"], unequal_total - len(unequal))
        self.assertEqual(row["capacity"], 6499)
        # This total is legal, but one seat takes a mobile slot reserved by the shared ceiling.
        excess = 8193
        with self.assertRaisesRegex(ValueError, "8191 mobile slots"):
            self.profile(unequal_total, [excess, 5500, 5000, 4500, 4500, 4000, 3500,
                                         unequal_total - sum([excess, 5500, 5000, 4500, 4500, 4000, 3500])])
        # An excessive skew would overflow shared selection and order encodings.
        for split in ([10000, 40000], [14999, 35000], [25000, 25000, 0], [True, 49999],
                      [10000, 30000, 10000], [1, 49999], "25000,25000"):
            with self.subTest(split=split), self.assertRaises(ValueError):
                self.profile(total, split)
        with self.assertRaisesRegex(ValueError, "front patrol"):
            minimum = self.limits["openingMobiles"] + 1
            self.profile(total, [minimum, total - minimum])
        for text in ("2.0,3", "1,,2", "1_000,2", "1, 2", "2,-1"):
            with self.subTest(text=text), self.assertRaises(argparse.ArgumentTypeError):
                active_scale.seat_counts(text)
        with self.assertRaises(ValueError):
            scale.decode(scale.encode(dict(self.base, capacity=dict(self.base["capacity"], combinedShares=shares))))

    def test_site_readers_cover_live_rows(self):
        # Two full seats cross the old aggregate byte boundary at 128 sites.
        # Include both byte crossings and the source profile's per-seat maximum.
        # ROSTER_WIRE separately covers identity and packed reader bounds.
        last = self.base["capacity"]["sites"]
        for sites in (127, 128, 255, 256, last):
            doc = scale.decode(self.source)
            cap = doc["capacity"]
            cap["sites"] = sites
            readers = ("save", "wire", "render")
            for channel in readers:
                cap[channel]["sites"] = sites
            _, bounds, _ = scale.inspect_capacity(scale.ROOT, scale.decode(scale.encode(doc))["capacity"])
            self.assertEqual(bounds["contacts"], bounds["players"] * (cap["mobile"] + sites))
            for channel in readers:
                with self.subTest(sites=sites, channel=channel):
                    smaller = scale.decode(scale.encode(doc))
                    smaller["capacity"][channel]["sites"] -= 1
                    with self.assertRaisesRegex(ValueError, channel):
                        scale.inspect_capacity(scale.ROOT, scale.decode(scale.encode(smaller))["capacity"])

    def test_last_slot_and_rejections(self):
        # The checked-in capacity installs 32,767 mobile slots for each of
        # two seats. A combined row includes one more HQ per seat.
        last_combined = 65536
        doc = self.profile(last_combined)
        _, bounds, _ = scale.inspect_capacity(scale.ROOT, doc["capacity"])
        rows = scale.trial_rosters(last_combined, bounds)
        self.assertEqual([row["shares"] for row in rows if row["requested"] == last_combined],
                         [[32768, 32768], [8192] * 8])
        for group, field in ((None, "mobile"), ("save", "mobile"), ("wire", "mobile"),
                             ("render", "mobile"), ("render", "apertures"), ("command", "orders"),
                             ("save", "orders"), ("wire", "orders")):
            with self.subTest(group=group, field=field):
                other = scale.decode(scale.encode(doc))["capacity"]
                reader = other[group] if group else other
                reader[field] -= 1
                if group is None:
                    # Shrinking the shared mobile pool by two rules out the
                    # pair. Eight HQs still leave room for 65,528 mobiles.
                    _, smaller, _ = scale.inspect_capacity(scale.ROOT, other)
                    viable = scale.trial_rosters(last_combined, smaller)
                    self.assertEqual([r["shares"] for r in viable if r["requested"] == last_combined],
                                     [[8192] * 8])
                    other["combinedShares"] = [32768, 32768]
                with self.assertRaises(ValueError):
                    changed = scale.decode(scale.encode(dict(doc, capacity=other)))
                    scale.inspect_capacity(scale.ROOT, changed["capacity"])
        # The first even pool below the eight-seat requirement rules out both.
        smaller = scale.decode(scale.encode(doc))["capacity"]
        smaller["mobile"] = 32763
        with self.assertRaisesRegex(ValueError, "outside the selected profile's capacity"):
            scale.inspect_capacity(scale.ROOT, smaller)
        for bad in (last_combined + 1, 0, True, "100"):
            with self.subTest(total=bad), self.assertRaises(ValueError):
                self.profile(bad)
        # The staged fixture needs the lead, five workers, three guards, one
        # front patrol and one HQ. The first short total must actually refuse.
        with self.assertRaisesRegex(ValueError, "outside the selected profile's capacity"):
            self.profile(21)
        first = self.profile(22)
        rows = scale.trial_rosters(22, self.limits)
        self.assertEqual(first["capacity"]["integratedTrial"], 22)
        self.assertEqual([(row["kind"], row["shares"]) for row in rows],
                         [("combined-roster", [11, 11]), ("active-roster", [12, 12])])

    def test_render_capacity_cannot_raise_authoritative_admission(self):
        doc = self.profile(31500)
        cap = doc["capacity"]
        cap["render"]["mobile"] += 1
        cap["render"]["apertures"] += 1
        cap["integratedTrial"] = 65537
        with self.assertRaisesRegex(ValueError, "outside the selected profile's capacity"):
            scale.inspect_capacity(scale.ROOT, scale.decode(scale.encode(doc))["capacity"])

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
            expected = {catalogue, scale.STORAGE}
            if graph != (scale.ROOT / scale.limits.GRAPH).read_bytes():
                expected.add(scale.limits.GRAPH)
            if doc["capacity"]["render"]["apertures"] != self.base["capacity"]["render"]["apertures"]:
                expected.add(scale.APERTURES)
            self.assertEqual(set(rows), expected)
            for key, row in rows.items():
                self.assertEqual(row, dict(file=key, before=scale.digest((scale.ROOT / key).read_bytes()),
                                           after=scale.digest((out / key).read_bytes())))
            self.assertEqual(scale.SOURCE.read_bytes(), self.source)
            with self.assertRaises(ValueError):
                active_scale.overlay(out, integrated=scale.TRIAL_TOTALS[-1])
            with self.assertRaises(ValueError):
                active_scale.overlay(Path(tmp) / "mixed", 2, 4, integrated=scale.TRIAL_TOTALS[-1])
