"""Synthetic admission and rejection controls for live candidate batch receipts."""
from unittest import TestCase, main

import watch_defaults as wd


WORDS = ("Candidate processor Burst ready=True\n"
         "candidate serial=False failed=False scalarWords=4 vectorWords=0 burstWords=9 "
         "combatWords=7 sightWords=6 burstCombatWords=5 burstSightWords=4\n")
BATCH = ("Candidate batches combatPairs=2 sightPairs=2 readCombat=1 readSight=2 "
         "burstPairs=4 vectorPairs=0 burstCalls=5 burstLanes=100\n")


def windows(*, calls=2, rows=67, burstCalls=2, burstRows=64, vectorRows=0, scalarRows=3, checkedRows=64,
            serial=False, ready=True, failed=False):
    return (f"Candidate windows serial={serial} ready={ready} failed={failed} calls={calls} rows={rows} "
            f"burstCalls={burstCalls} burstRows={burstRows} vectorRows={vectorRows} scalarRows={scalarRows} "
            f"checkedRows={checkedRows}\n")


def native(text, serial=False):
    return {"candidates": wd.native_candidates(text, serial)}


class CandidateWindows(TestCase):
    def test_activation_requires_verified_player_rows_from_the_requested_ranges(self):
        proof = native(WORDS + BATCH + windows())
        wd.require_candidate_windows(proof, expected_rows=67)
        wd.require_candidate_batches(proof, crossfire=True)
        for expected in (66, 68, 67.0):
            with self.assertRaisesRegex(ValueError, "requested ranges"):
                wd.require_candidate_windows(proof, expected_rows=expected)
        for trace in (WORDS, WORDS + BATCH):
            with self.assertRaises(ValueError):
                wd.require_candidate_windows(native(trace))
        with self.assertRaisesRegex(ValueError, "Unrequested"):
            wd.native_traces(windows(), {}, 0)
        with self.assertRaisesRegex(ValueError, "Missing candidate batches"):
            native(WORDS + windows())

    def test_nonempty_tail_limits_and_idle(self):
        for calls, rows in ((0, 0), (1, wd.CANDIDATE_WIDTH-1), (2, wd.CANDIDATE_WIDTH)):
            trace = windows(calls=calls, rows=rows, burstCalls=0, burstRows=0, scalarRows=rows, checkedRows=0)
            proof = native(WORDS + BATCH + trace)
            with self.assertRaisesRegex(ValueError, "No compiled"):
                wd.require_candidate_windows(proof)
        exact = windows(calls=1, rows=64, scalarRows=0, burstCalls=1)
        wd.require_candidate_windows(native(WORDS + BATCH + exact))
        for calls, rows in ((0, 1), (1, 0), (1, wd.CANDIDATE_WIDTH)):
            with self.assertRaises(ValueError):
                native(WORDS + BATCH + windows(calls=calls, rows=rows, burstCalls=0,
                                                burstRows=0, scalarRows=rows, checkedRows=0))

    def test_adjacent_windows_require_one_verified_dispatch(self):
        # Equal totals can describe two sparse words or one contiguous pair.
        sparse = native(WORDS + BATCH + windows())
        wd.require_candidate_windows(sparse)
        with self.assertRaisesRegex(ValueError, "No paired"):
            wd.require_candidate_windows(sparse, paired=True)
        pair = native(WORDS + BATCH + windows(calls=1, burstCalls=1))
        wd.require_candidate_windows(pair, paired=True, expected_rows=67)
        w = wd.CANDIDATE_WIDTH
        uneven = windows(calls=1, rows=3*w+3, burstCalls=2, burstRows=3*w, checkedRows=3*w)
        wd.require_candidate_windows(native(WORDS + BATCH + uneven), paired=True)
        for bad in (windows(calls=1), windows(calls=1, burstCalls=0),
                    uneven.replace("burstCalls=2", "burstCalls=1"), windows(calls=5, burstCalls=1)):
            with self.subTest(trace=bad), self.assertRaises(ValueError):
                native(WORDS + BATCH + bad)

    def test_wrong_mode_omitted_duplicate_and_corrupt_rows(self):
        for line in (windows() * 2, windows().replace("rows=67 ", ""), windows(failed=True), windows(ready=False),
                     windows(serial=True), windows(checkedRows=63), windows(burstCalls=3), windows(burstRows=63),
                     windows(burstCalls=0, burstRows=0, vectorRows=64), windows(scalarRows=-1), windows(rows=68),
                     windows(calls=6), windows(calls=0), windows(ready=1)):
            with self.subTest(line=line), self.assertRaises(ValueError):
                native(WORDS + BATCH + line)
        for key, value in (("serial", True), ("ready", 1), ("checkedRows", 64.0), ("scalarRows", True),
                           ("failed", True), ("burstCalls", 0)):
            proof = native(WORDS + BATCH + windows())
            proof["candidates"]["windows"][key] = value
            with self.subTest(field=key), self.assertRaises(ValueError):
                wd.require_candidate_windows(proof)

    def test_nativeaot_and_serial_cannot_substitute_for_burst(self):
        vector = windows(ready=False, burstCalls=0, burstRows=0, vectorRows=64)
        scalar = windows(ready=False, serial=True, burstCalls=0, burstRows=0, scalarRows=67, checkedRows=0)
        self.assertEqual(wd.native_candidate_windows(vector, False, host=True)["vectorRows"], 64)
        self.assertEqual(wd.native_candidate_windows(scalar, True)["scalarRows"], 67)
        for line, serial, host in ((vector, False, False), (vector, True, True), (windows(), False, True),
                                   (scalar, False, False), (scalar, False, True),
                                   (vector.replace("vectorRows=64", "vectorRows=63"), False, True)):
            with self.subTest(line=line, serial=serial, host=host), self.assertRaises(ValueError):
                wd.native_candidate_windows(line, serial, host=host)


class CandidateBatches(TestCase):
    def test_dispatch_scopes_cannot_borrow_overlap(self):
        fields = ("batches=2 blocks=7 completed=7 requested=6 lanes=5 threads=4 peak=3 "
                  "smallest=2 largest=4 nested=0 retries=0 failures=0 contended=1 "
                  "busyTicks=19 elapsedTicks=15 frequency=1000")
        empty = " ".join(k+"=0" for k in wd.PREPARATION.split()[:-1]) + " frequency=1000"
        data = "".join(f"dispatch {name} {fields if name == 'Targets' else empty}\n"
                       for name in wd.DISPATCH_SITES)
        totals = wd.native_preparation(("preparation " + fields + "\n") * 2, 1)
        native = dict(preparation=totals, dispatch=wd.native_dispatches(data * 2, totals))
        wd.require_parallel_dispatch(native, "Targets")
        with self.assertRaises(ValueError):
            wd.require_parallel_dispatch(native, "Survey")
        for invalid in (data, data * 3, data.replace("peak=3", "peak=2") * 2,
                        data.replace("frequency=1000", "frequency=10") * 2,
                        data.replace("Survey", "Targets") * 2):
            with self.assertRaises(ValueError):
                wd.native_dispatches(invalid, totals)

    def test_preparation_requires_first_attempt_overlap_and_active_consumers(self):
        trace = ("preparation batches=2 blocks=7 completed=7 requested=6 lanes=5 threads=4 peak=3 "
                 "smallest=2 largest=4 nested=0 retries=0 failures=0 contended=1 "
                 "busyTicks=19 elapsedTicks=15 frequency=1000\n")
        actors = [{"appendedUses": ["Planning", "Movement"]}] * 2
        def sample():
            return dict(actors=actors, preparation=wd.native_preparation(trace * 2, 1))
        wd.require_preparation(sample())
        with self.assertRaises(ValueError):
            wd.require_preparation(dict(actors=actors))
        with self.assertRaises(ValueError):
            wd.native_preparation(trace, 1)
        for key, bad in dict(completed=6, peak=2, threads=2, failures=1, nested=1, retries=1, contended=0,
                             requested=4, smallest=0, largest=8, frequency=0, lanes=True).items():
            row = sample()
            row["preparation"][1][key] = bad
            with self.subTest(key=key), self.assertRaises(ValueError):
                wd.require_preparation(row)
        actors[1] = {"appendedUses": ["Planning"]}
        with self.assertRaisesRegex(ValueError, "movement"):
            wd.require_preparation(sample())

    def test_legacy_words_and_empty_work_do_not_prove_activation(self):
        old = native(WORDS)
        self.assertNotIn("batches", old["candidates"])
        singles = ("Candidate batches combatPairs=0 sightPairs=0 readCombat=0 readSight=0 "
                   "burstPairs=0 vectorPairs=0 burstCalls=9 burstLanes=18\n")
        for case in ({}, old, native(WORDS + singles)):
            with self.assertRaises(ValueError):
                wd.require_candidate_batches(case)
        with self.assertRaisesRegex(ValueError, "Unrequested"):
            wd.native_traces(BATCH, {}, 0)

    def test_compiled_pairs_must_reach_the_live_reader(self):
        matched = native(WORDS + BATCH)
        wd.require_candidate_batches(matched, crossfire=True)
        self.assertEqual(matched["candidates"]["batches"]["burstCalls"], 5)
        early = native(WORDS + BATCH.replace("readCombat=1", "readCombat=0"))
        wd.require_candidate_batches(early)
        with self.assertRaisesRegex(ValueError, "combat"):
            wd.require_candidate_batches(early, crossfire=True)
        with self.assertRaisesRegex(ValueError, "sight"):
            wd.require_candidate_batches(native(WORDS + BATCH.replace("readSight=2", "readSight=0")))

    def test_serial_reader_is_consistent_but_has_no_burst_credit(self):
        serial = ("Candidate processor Burst ready=False\n"
                  "candidate serial=True failed=False scalarWords=13 vectorWords=0 burstWords=0 "
                  "combatWords=7 sightWords=6 burstCombatWords=0 burstSightWords=0\n")
        control = ("Candidate batches combatPairs=2 sightPairs=2 readCombat=1 readSight=2 "
                   "burstPairs=0 vectorPairs=0 burstCalls=0 burstLanes=0\n")
        scalar = native(serial + control, True)
        with self.assertRaises(ValueError):
            wd.require_candidate_batches(scalar)
        with self.assertRaises(ValueError):
            native(serial + BATCH, True)

    def test_malformed_and_impossible_observations(self):
        for bad in (BATCH * 2, BATCH.replace("readSight=2 ", ""), BATCH.replace("readCombat=1", "readCombat=-1"),
                    BATCH.replace("combatPairs=2", "combatPairs=3"), BATCH.replace("sightPairs=2", "sightPairs=3"),
                    BATCH.replace("readCombat=1", "readCombat=3"), BATCH.replace("readSight=2", "readSight=3"),
                    BATCH.replace("burstPairs=4", "burstPairs=3"), BATCH.replace("vectorPairs=0", "vectorPairs=1"),
                    BATCH.replace("burstCalls=5", "burstCalls=6"), BATCH.replace("burstLanes=100", "burstLanes=17"),
                    BATCH.replace("burstLanes=100", "burstLanes=289")):
            with self.subTest(trace=bad), self.assertRaises(ValueError):
                native(WORDS + bad)
        for limit in (18, 288):
            wd.require_candidate_batches(native(WORDS + BATCH.replace("100", str(limit))), crossfire=True)

    def test_strict_recheck_detects_modified_receipt(self):
        for key, value in (("ready", False), ("serial", True), ("failed", True), ("burstWords", 10),
                           ("burstPairs", 0), ("readCombat", True), ("readSight", 1.0), ("burstLanes", None)):
            proof = native(WORDS + BATCH)
            row = proof["candidates"]
            (row if key in row else row["batches"])[key] = value
            with self.subTest(field=key), self.assertRaises(ValueError):
                wd.require_candidate_batches(proof, crossfire=True)


if __name__ == "__main__":
    main()
