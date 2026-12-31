import unittest
from pathlib import Path
import tempfile
import json
import hashlib

from convert_preparation import batch, convert, project_road_batch, timeline_retire_plans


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

    def test_project_road_manifest_keeps_suffix_and_does_not_merge_random_draws(self):
        method = "ConcourseCheck"
        call = "var (d, car, _, far, _) = ProjectRoad(seat, Hull.Procession);"
        source = f"        private static void {method}(int seat)\n        {{\n            {call}\n            d.Check(car, far);\n        }}\n"
        def leaf(seat):
            selector = f"RIDGE_ROLES.DuelChecks.LandmarkChecks.{method}.{seat}"
            return dict(source="Crossing/Tests/LandmarkChecks.cs", method=method, sourceAnchor=call,
                        anchorSha256=hashlib.sha256(call.encode()).hexdigest(), selector=selector,
                        arguments=dict(seat=seat,kind="Procession",fog=False,payload="Radiator",
                                       firstExit=False,river=False,solo=False,survey=None))
        rows = [leaf(0), leaf(1)]
        manifest = {"sharedAuthorLandmark":{"leaves":rows}}
        keys = [r["selector"] for r in rows]
        changed, registry, catalogue = project_road_batch(source,self.registry,self.catalogue,manifest,keys[:1])
        both, registry, catalogue = project_road_batch(changed,registry,catalogue,manifest,keys[1:])
        self.assertIn('LoadProjectRoad("project-road-concourse-check-0")', both)
        self.assertIn('LoadProjectRoad("project-road-concourse-check-1")', both)
        self.assertTrue(both.endswith("            d.Check(car, far);\n        }\n"))
        self.assertNotEqual(catalogue["cases"][keys[0]], catalogue["cases"][keys[1]])
        self.assertIn("DefineProjectRoadCapture(0,Hull.Procession)", registry)
        self.assertIn("DefineProjectRoadCapture(1,Hull.Procession)", registry)
        for altered in ({**rows[0], "anchorSha256":"wrong"},
                        {**rows[0], "arguments":{**rows[0]["arguments"],"firstExit":True}},
                        {**rows[0], "arguments":{**rows[0]["arguments"],"solo":True}}):
            with self.assertRaises(ValueError):
                project_road_batch(source,self.registry,self.catalogue,
                    {"sharedAuthorLandmark":{"leaves":[altered]}},keys[:1])

    def test_project_road_rollback_keeps_green_mate_and_restores_exact_original(self):
        method = "PartialLiftCheck"
        call = "var (d, id, near, far, lot) = ProjectRoad(seat, Hull.Mover);"
        source = f"        private static void {method}(int seat)\n        {{\n            {call}\n            d.Check(id, near, far, lot);\n        }}\n"
        def leaf(seat):
            return dict(source="Crossing/Tests/LandmarkChecks.cs", method=method, sourceAnchor=call,
                        anchorSha256=hashlib.sha256(call.encode()).hexdigest(),
                        selector=f"RIDGE_ROLES.DuelChecks.LandmarkChecks.{method}.{seat}",
                        arguments=dict(seat=seat,kind="Mover",fog=False,payload="Radiator",
                                       firstExit=False,river=False,solo=False,survey=None))
        rows = [leaf(0), leaf(1)]
        manifest = {"sharedAuthorLandmark":{"leaves":rows}}
        keys = [r["selector"] for r in rows]
        both, registry, catalogue = project_road_batch(source,self.registry,self.catalogue,manifest,keys)
        mate, first_registry, first_catalogue = project_road_batch(both,registry,catalogue,manifest,keys[1:],rollback=True)
        self.assertIn('seat == 0 ? Scenario.Situation.LoadProjectRoad("project-road-partial-lift-check-0")', mate)
        self.assertIn(call[call.index("ProjectRoad("):], mate)
        self.assertTrue(mate.endswith("            d.Check(id, near, far, lot);\n        }\n"))
        self.assertEqual(first_catalogue["cases"][keys[0]], catalogue["cases"][keys[0]])
        self.assertNotIn(keys[1], first_catalogue["cases"])
        restored, final_registry, final_catalogue = project_road_batch(mate,first_registry,first_catalogue,manifest,keys[:1],rollback=True)
        self.assertEqual(restored,source)
        self.assertEqual(final_registry,self.registry)
        self.assertEqual(final_catalogue,self.catalogue)
        qualified = registry.replace('DefineProjectRoadCapture(0,Hull.Mover)', 'DefineProjectRoadTimeline("green",0,Hull.Mover)')
        with self.assertRaises(ValueError):
            project_road_batch(both,qualified,catalogue,manifest,keys[:1],rollback=True)
        changed = both.replace('LoadProjectRoad("project-road-partial-lift-check-1")','LoadProjectRoad("changed")')
        with self.assertRaises(ValueError):
            project_road_batch(changed,registry,catalogue,manifest,keys[1:],rollback=True)

    def test_batch_retirement_derives_only_actual_approved_exports(self):
        with tempfile.TemporaryDirectory() as d:
            root = Path(d)
            a, b = "SUITE.A.0", "SUITE.B.1"
            args = dict(seat=0,kind="Mover",fog=False,payload="Radiator",firstExit=False,river=False,solo=False,survey=None)
            leaves = [dict(selector=a, arguments=args), dict(selector=b, arguments={**args,"seat":1})]
            manifest = root / "manifest.json"
            manifest.write_text(json.dumps(dict(sharedAuthorLandmark=dict(leaves=leaves))))
            capture = root / "capture.json"; capture.write_text(json.dumps(dict(selectors=[a,b])))
            exports = root / "exports"; exports.mkdir()
            plan = dict(manifest=str(manifest),capturePlan=str(capture),exports=str(exports))
            catalogue = dict(version=1,cases={a:["road-a"],b:["road-b"]})
            with self.assertRaises(ValueError):
                timeline_retire_plans(catalogue,plan)
            (exports / "road-b.json").write_text("{}")
            result = timeline_retire_plans(catalogue,plan)
            self.assertEqual([row["recipe"] for row in result], ["road-b"])
            self.assertEqual(result[0]["cases"], [b])
            self.assertEqual(result[0]["seat"], 1)
            (exports / "unapproved.json").write_text("{}")
            with self.assertRaises(ValueError):
                timeline_retire_plans(catalogue,plan)

    def test_rollback_batch_requires_approved_plan_and_preserved_fixture(self):
        with tempfile.TemporaryDirectory() as d:
            root = Path(d); tests = root / "Tests"
            fixture_root = tests / "Fixtures/Situations"
            fixture_root.mkdir(parents=True)
            method = "PartialLiftCheck"
            call = "var (d, id, near, far, lot) = ProjectRoad(seat, Hull.Mover);"
            key = f"RIDGE_ROLES.DuelChecks.LandmarkChecks.{method}.0"
            row = dict(source="Crossing/Tests/LandmarkChecks.cs", method=method, sourceAnchor=call,
                       anchorSha256=hashlib.sha256(call.encode()).hexdigest(), selector=key,
                       arguments=dict(seat=0,kind="Mover",fog=False,payload="Radiator",
                                      firstExit=False,river=False,solo=False,survey=None))
            data = dict(sharedAuthorLandmark=dict(leaves=[row]))
            source = f"        private static void {method}(int seat)\n        {{\n            {call}\n            d.Check(id);\n        }}\n"
            generated, registry, catalogue = project_road_batch(source,self.registry,self.catalogue,data,[key])
            (tests / "LandmarkChecks.cs").write_text(generated)
            (tests / "ScenarioSaved.cs").write_text(registry)
            (fixture_root / "catalogue.json").write_text(json.dumps(catalogue))
            manifest = root / "manifest.json"; manifest.write_text(json.dumps(data))
            capture = root / "capture.json"; capture.write_text(json.dumps(dict(projectRoadBatch=True, manifest=str(manifest),selectors=[key])))
            plan = dict(rollbackProjectRoadBatch=True, manifest=str(manifest),capturePlan=str(capture),selectors=[key])
            folder = fixture_root / catalogue["cases"][key][0]
            folder.mkdir()
            with self.assertRaisesRegex(ValueError, "Preserve"):
                batch(root,[plan])
            folder.rmdir()
            with self.assertRaises(ValueError):
                batch(root,[{**plan,"selectors":["OTHER"]}])
            before, after = batch(root,[plan])
            self.assertEqual(after[tests / "LandmarkChecks.cs"], source)
            self.assertEqual((tests / "LandmarkChecks.cs").read_text(), before[tests / "LandmarkChecks.cs"])

    def test_typed_retirement_rejects_changed_identity_and_keeps_catalogue(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            tests = root / "Tests"
            fixture = tests / "Fixtures/Situations/project-road-procession-0"
            fixture.mkdir(parents=True)
            recipe = fixture.name
            registry = "private static Recipe DefineProjectRoadTimeline(\n" + (
                f'                recipes.Add("{recipe}", DefineProjectRoadCapture(0,Hull.Procession));\n')
            path = tests / "ScenarioSaved.cs"
            path.write_text(registry)
            catalogue = dict(version=1, cases={"SUITE.A": [recipe]})
            catalogue_path = fixture.parent / "catalogue.json"
            catalogue_path.write_text(json.dumps(catalogue))
            original = b"recorded stage history"
            sha = lambda data: hashlib.sha256(data).hexdigest().upper()
            (fixture / "original.rcm").write_bytes(original)
            capture = dict(Applied=7)
            inputs = json.dumps(capture,indent=2).encode()
            (fixture / "inputs.json").write_bytes(inputs)
            expected = dict(boundary="paid project setup",applied=7,inputType="ProjectRoadCaptureInputs")
            expected_bytes = (json.dumps(expected,indent=2)+"\n").encode()
            (fixture / "expected.json").write_bytes(expected_bytes)
            metadata = dict(format=1,recipe=recipe,origin="simulator-generated",simulation=10,state=10,
                            Seed=68231,Staged=True,EndTick=90,FinalFingerprint="A"*64,
                            archiveSha256=sha(original),inputsSha256=sha(inputs),expectedSha256=sha(expected_bytes))
            (fixture / "source.json").write_text(json.dumps(metadata,indent=2)+"\n")
            exported = root / "timeline.json"
            spec = dict(Opening=dict(Format=1, CapturedArchiveSha256=sha(original),Simulation=10,State=10,Seed=68231),
                        CommissionSeat=0, AdvanceTicks=90, Capture=capture)
            exported.write_text(json.dumps(spec))
            plan = dict(retireTimeline=True, recipe=recipe, seat=0, kind="Procession",
                        cases=["SUITE.A"], timelineInput=str(exported))
            before, after = batch(root, [plan])
            self.assertIn(f'DefineProjectRoadTimeline("{recipe}",0,Hull.Procession)', after[path])
            self.assertEqual(json.loads(after[catalogue_path]), catalogue)
            self.assertEqual(after[fixture / "inputs.json"], exported.read_text())
            self.assertNotIn(fixture / "original.rcm", after)
            expected["inputType"] = "ProjectRoadTimelineInputs"
            self.assertEqual(after[fixture / "expected.json"], json.dumps(expected,indent=2)+"\n")
            metadata["inputsSha256"] = sha(exported.read_bytes())
            metadata["expectedSha256"] = sha(after[fixture / "expected.json"].encode())
            self.assertEqual(after[fixture / "source.json"], json.dumps(metadata,indent=2)+"\n")
            self.assertEqual(path.read_text(), before[path])
            for changed in ({**plan, "seat":1}, {**plan, "cases":["OTHER.A"]}, {**plan, "kind":"Mover"}):
                with self.assertRaises(ValueError):
                    batch(root, [changed])
            exported.write_text(json.dumps({**spec, "Opening": {"Format":1,"CapturedArchiveSha256":"wrong"}}))
            with self.assertRaises(ValueError):
                batch(root, [plan])
            exported.write_text(json.dumps({**spec,"Capture":{"Applied":8}}))
            with self.assertRaisesRegex(ValueError,"semantic timeline"):
                batch(root,[plan])
            exported.write_text(json.dumps(spec))
            (fixture / "expected.json").write_bytes(expected_bytes+b" ")
            with self.assertRaisesRegex(ValueError,"companion"):
                batch(root,[plan])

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
