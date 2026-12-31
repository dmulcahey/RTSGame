import unittest
from pathlib import Path
import tempfile
import json
import hashlib

from convert_preparation import batch, convert


class ConvertPreparation(unittest.TestCase):
    def setUp(self):
        self.original = "        private static Duel Board() =>\n            OpenBoard();\n"
        self.suffix = "        private static void Test() { Board().Check(); }\n"
        self.registry = "                return recipes;\n"
        self.plan = dict(method="Board", recipe="test-board", original=self.original,
                         cases=["SUITE.A", "SUITE.B"], boundary="Ready board",
                         predicate="d => d.AllActiveSeatsReady",
                         historyInputs=2, verifyHistory="VerifyPairedReadyHistory")
        self.catalogue = dict(version=1, cases={"OTHER.A": ["other"]})

    def test_preserves_original_expression_and_all_callers(self):
        source, registry, catalogue = convert(self.original + self.suffix, self.registry, self.catalogue, self.plan)
        self.assertIn("        internal static Duel AuthorBoard() =>\n            OpenBoard();\n", source)
        self.assertIn('Scenario.Situation.LoadPreparation("test-board")', source)
        self.assertTrue(source.endswith(self.suffix))
        self.assertIn("historyInputs:2, verifyHistory:DuelChecks.VerifyPairedReadyHistory", registry)
        self.assertEqual(catalogue["cases"], {"OTHER.A": ["other"], "SUITE.A": ["test-board"], "SUITE.B": ["test-board"]})

    def test_single_initialization_prefix(self):
        prefix = ("        private static void Test()\n        {\n"
                  "            // Keep exact original setup.\n"
                  "            var game = OpenBoard(\n                Rules);\n")
        suffix = "            game.Check();\n        }\n"
        plan = {**self.plan, "method": "Test", "mode": "prefix", "game": "game", "original": prefix}
        source, _, _ = convert(prefix + suffix, self.registry, self.catalogue, plan)
        self.assertIn("            // Keep exact original setup.\n"
                      "            var game = OpenBoard(\n                Rules);\n"
                      "            return game;\n", source)
        self.assertTrue(source.endswith('            var game = Scenario.Situation.LoadPreparation("test-board");\n' + suffix))

    def test_retirement_removes_only_generated_author_and_keeps_suffix(self):
        prefix = ("        private static void Test()\n        {\n"
                  "            // Preserve the purpose of this test.\n"
                  "            var game = DeployedMatch(Rules);\n")
        suffix = "            game.Check();\n        }\n"
        plan = {**self.plan, "method": "Test", "mode": "prefix", "game": "game", "original": prefix}
        source, registry, catalogue = convert(prefix + suffix, self.registry, self.catalogue, plan)
        retired, changed_registry, unchanged_catalogue = convert(
            source, registry, catalogue, {**plan, "retireOpening": True})
        self.assertNotIn("DeployedMatch", retired)
        self.assertNotIn("AuthorTest", retired)
        self.assertIn("// Preserve the purpose of this test.", retired)
        self.assertTrue(retired.endswith('            var game = Scenario.Situation.LoadOpening("test-board");\n' + suffix))
        self.assertIn('DefineOpening("test-board"', changed_registry)
        self.assertEqual(catalogue, unchanged_catalogue)
        with self.assertRaises(ValueError):
            convert(source.replace("DeployedMatch", "ChangedBoard"), registry, catalogue,
                    {**plan, "retireOpening": True})

    def test_retirement_batch_rejects_unrelated_capture(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            tests = root / "Tests"
            fixture = tests / "Fixtures/Situations/test-board"
            fixture.mkdir(parents=True)
            source_path = tests / "A.cs"
            source, registry, catalogue = convert(self.original, self.registry, self.catalogue, self.plan)
            source_path.write_text(source)
            (tests / "ScenarioSaved.cs").write_text("private static Recipe DefineOpening(\n" + registry)
            (fixture.parent / "catalogue.json").write_text(json.dumps(catalogue))
            original = b"recorded bytes"
            (fixture / "original.rcm").write_bytes(original)
            (fixture / "inputs.json").write_text("{}")
            exported = root / "exported.json"
            plan = {**self.plan, "source": "A.cs", "retireOpening": True, "openingInput": str(exported)}
            exported.write_text(json.dumps(dict(Format=1, CapturedArchiveSha256="wrong")))
            with self.assertRaises(ValueError):
                batch(root, [plan])
            self.assertEqual(source_path.read_text(), source)
            exported.write_text(json.dumps(dict(Format=1, CapturedArchiveSha256=hashlib.sha256(original).hexdigest().upper())))
            before, after = batch(root, [plan])
            self.assertIn('LoadOpening("test-board")', after[source_path])
            self.assertEqual(after[fixture / "inputs.json"], exported.read_text())
            self.assertEqual(before[fixture / "inputs.json"], "{}")

    def test_rejects_prefix_with_assertion_or_extra_local(self):
        prefix = ("        private static void Test()\n        {\n"
                  "            var game = OpenBoard();\n")
        for extra in ("            Require(game.Ready);\n", "            int seat = 0;\n"):
            old = prefix + extra
            with self.assertRaises(ValueError):
                convert(old, self.registry, self.catalogue,
                        {**self.plan, "method": "Test", "mode": "prefix", "game": "game", "original": old})

    def test_batch_validates_all_plans_before_writing(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            tests = root / "Tests"
            fixture = tests / "Fixtures/Situations"
            fixture.mkdir(parents=True)
            a, b = tests / "A.cs", tests / "B.cs"
            a.write_text(self.original)
            second = self.original.replace("Board", "Other")
            b.write_text(second)
            (tests / "ScenarioSaved.cs").write_text(self.registry)
            (fixture / "catalogue.json").write_text(json.dumps(self.catalogue))
            plans = [{**self.plan, "source": "A.cs"},
                     {**self.plan, "source": "B.cs", "method": "Other", "recipe": "other-board",
                      "original": second, "cases": ["SECOND.A"]}]
            before, after = batch(root, plans)
            self.assertEqual(a.read_text(), before[a])
            self.assertEqual(b.read_text(), before[b])
            self.assertIn('LoadPreparation("test-board")', after[a])
            self.assertIn('LoadPreparation("other-board")', after[b])
            self.assertEqual(len(json.loads(after[fixture / "catalogue.json"])["cases"]), 4)
            with self.assertRaises(ValueError):
                batch(root, [plans[0], {**plans[1], "original": "changed"}])
            self.assertEqual(a.read_text(), self.original)

    def test_rejects_changed_source(self):
        with self.assertRaises(ValueError):
            convert(self.original.replace("OpenBoard()", "OtherBoard()"), self.registry, self.catalogue, self.plan)

    def test_rejects_duplicate_binding(self):
        with self.assertRaises(ValueError):
            convert(self.original, self.registry, dict(version=1, cases={"SUITE.A": ["old"]}), self.plan)

    def test_requires_history_proof(self):
        with self.assertRaises(ValueError):
            convert(self.original, self.registry, self.catalogue, {**self.plan, "verifyHistory": None})


if __name__ == "__main__":
    unittest.main()
