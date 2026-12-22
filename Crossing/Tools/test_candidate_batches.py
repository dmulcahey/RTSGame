"""Synthetic admission and rejection controls for live candidate batch receipts."""
from unittest import TestCase, main

import watch_defaults as wd


WORDS = ("Candidate processor Burst ready=True\n"
         "candidate serial=False failed=False scalarWords=4 vectorWords=0 burstWords=9 "
         "combatWords=7 sightWords=6 burstCombatWords=5 burstSightWords=4\n")
BATCH = ("Candidate batches combatPairs=2 sightPairs=2 readCombat=1 readSight=2 "
         "burstPairs=4 vectorPairs=0 burstCalls=5 burstLanes=100\n")


def native(text, serial=False):
    return {"candidates": wd.native_candidates(text, serial)}


class CandidateBatches(TestCase):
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
