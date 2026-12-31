import copy
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

from checkout_checks import compiler_partition_suffix
from generate_preparation_partitions import discover, dispatcher_source, emit, main, verify_partition_code
from preparation_source import digest


class Partitions(unittest.TestCase):
    root_id = "case:public/RIDGE_SCENARIOS/DuelChecks.RidgeFocus"
    owner = "DuelChecks.RidgeFocus"
    parent = "DuelChecks.Loop"

    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        tests = self.root / "Crossing/Tests"
        (tests / "Fixtures/Situations").mkdir(parents=True)
        (self.root / "Crossing/Tools").mkdir()
        self.path = "Crossing/Tests/Loops.cs"
        self.parent_source = '''internal static void Loop()
        {
            for (int seat=0;seat<2;seat++)
            {
                Alpha(seat);
                Beta(seat);
            }
            Console.WriteLine("PASS independent leaves");
        }'''
        self.leaf_source = {name: f"private static void {name}(int seat)\n        {{\n            var d=DeployedMatch();\n            d.Step();\n        }}" for name in ("Alpha", "Beta")}
        self.source = "        " + self.parent_source + "\n"
        methods = [self.method("Loop", self.parent_source, 1, False)]
        for name, source in self.leaf_source.items():
            line = len(self.source.splitlines()) + 1
            self.source += "        " + source + "\n"
            methods.append(self.method(name, source, line, True))
        (self.root / self.path).write_text(self.source)
        self.facts = {"schema": 1, "compilerErrors": 0, "methods": methods}
        self.predicates = [f"Loop/{name}/seat-{seat}" for seat in range(2) for name in ("Alpha", "Beta")]
        self.inventory = {"managedRoutes": [[self.root_id, "RIDGE_SCENARIOS", self.owner, self.path, "ordinary"]],
                          "managedProbeChildren": {self.owner: [self.parent]},
                          "reviewedGameplayDue": {"unbound": [[self.root_id, self.predicates, []]], "childSelectors": []}}
        (self.root / "Crossing/Tools/checkout_inventory.json").write_text(json.dumps(self.inventory, indent=2)+"\n")
        (tests / "Fixtures/Situations/catalogue.json").write_text('{"cases":{}}\n')
        (tests / "Checks.cs").write_text("            if (probe==DuelChecks.RetakeChecks)\n")
        (tests / "CheckFamilies.cs").write_text(
            "var regular=probes.Where(p=>p!=DuelChecks.RetakeChecks).ToArray();\n"
            ".Concat(probes.Contains((Action)DuelChecks.StandingChecks) ? StandingCases : Array.Empty<Family>()).ToArray();\n")

    def method(self, name, source, line, child):
        anchor = f"{name}(seat)"
        return {"name": name, "declaringType": "Crossing.DuelChecks", "path": self.path,
                "line": line, "anchorSha256": digest(source),
                "parameters": [{"name":"seat","type":"int"}] if child else [],
                "openingCalls": ["DeployedMatch"] if child else [],
                "callers": [{"owner":"Loop", "path": self.path, "ownerSha256": digest(self.parent_source),
                             "anchor": anchor, "anchorSha256": digest(anchor),
                             "arguments":[{"expression":"seat","type":"int","symbol":"seat","constant":False}],
                             "loops":[], "forLoops":["for(int seat=0;seat<2;seat++)"]}] if child else []}

    def plan(self):
        return discover(self.root, self.facts, self.inventory, self.root_id, self.parent)

    def test_complete_compiler_domain_and_deterministic_patch(self):
        plan = self.plan()
        self.assertEqual([row["predicate"] for row in plan["leaves"]], self.predicates)
        self.assertEqual([row["args"] for row in plan["leaves"]], [["0"],["0"],["1"],["1"]])
        self.assertEqual([row["selector"] for row in plan["leaves"]],
                         [compiler_partition_suffix(self.root_id, predicate) for predicate in self.predicates])
        patch = emit(self.root, self.facts, self.inventory, [plan])
        self.assertEqual(patch, emit(self.root, self.facts, self.inventory, [plan]))
        self.assertIn("CompilerPartition(probe)", patch)
        self.assertNotIn("Loops.cs", patch)
        self.assertEqual((self.root / self.path).read_text(), self.source)

    def test_swapped_variants_and_aliases_cannot_self_authorize(self):
        plan = self.plan()
        bad = copy.deepcopy(plan)
        # Swap real args, then swap frozen rows and their canonical selectors;
        # both remain in the set, but no longer match the actual source order.
        bad["leaves"][0]["args"], bad["leaves"][2]["args"] = bad["leaves"][2]["args"], bad["leaves"][0]["args"]
        for key in ("predicate", "selector"):
            bad["leaves"][0][key],bad["leaves"][2][key] = bad["leaves"][2][key],bad["leaves"][0][key]
        with self.assertRaises(ValueError):
            emit(self.root, self.facts, self.inventory, [bad])
        self.inventory["reviewedGameplayDue"]["unbound"][0][1][0] = "Loop/Invented/seat-0"
        with self.assertRaises(ValueError):
            self.plan()

    def test_incomplete_or_repeated_frozen_group(self):
        self.inventory["reviewedGameplayDue"]["unbound"][0][1].pop()
        with self.assertRaises(ValueError):
            self.plan()
        self.inventory["reviewedGameplayDue"]["unbound"][0][1].append(self.predicates[0])
        with self.assertRaises(ValueError):
            self.plan()

    def test_changed_leaf_and_shared_parent_refused(self):
        leaf = self.leaf_source["Alpha"]
        (self.root / self.path).write_text(self.source.replace(leaf, leaf.replace("d.Step()", "d.Advance()")))
        with self.assertRaises(ValueError):
            self.plan()
        changed = self.parent_source.replace("{\n            for", "{\n            var shared=DeployedMatch();\n            for")
        (self.root / self.path).write_text(self.source.replace(self.parent_source, changed))
        self.facts["methods"][0]["anchorSha256"] = digest(changed)
        for method in self.facts["methods"][1:]:
            method["callers"][0]["ownerSha256"] = digest(changed)
        with self.assertRaises(ValueError):
            self.plan()

    def test_edited_generated_lambda_rejected_independently(self):
        plan = self.plan()
        self.inventory["reviewedGameplayDue"]["compilerPartitions"] = [
            [self.root_id, leaf["predicate"], leaf["selector"], self.parent] for leaf in plan["leaves"]]
        source = dispatcher_source([plan])
        verify_partition_code(self.inventory, source)
        with self.assertRaises(ValueError):
            verify_partition_code(self.inventory, source.replace("Alpha(0)", "Alpha(1)", 1))
        with self.assertRaises(ValueError):
            verify_partition_code(self.inventory, source.replace("Alpha(0)", "Beta(0)", 1))

    def test_fixture_transfer_never_inferred(self):
        p = self.root / "Crossing/Tests/Fixtures/Situations/catalogue.json"
        existing = json.dumps({"cases":{"RIDGE_SCENARIOS."+self.parent:["old-fixture"]}})
        p.write_text(existing)
        with self.assertRaises(ValueError):
            emit(self.root, self.facts, self.inventory, [self.plan()])

        source = self.root / "facts.json"
        catalogue = self.root / "Crossing/Tools/checkout_inventory.json"
        original_catalogue = catalogue.read_text()

        def run(label):
            output = self.root / label
            with patch("sys.argv", ["partitions", str(self.root), str(source), str(output),
                                    "--owner", self.root_id, self.parent]):
                main()
            return {path.name: path.read_bytes() for path in output.iterdir()}

        valid = json.dumps(self.facts)
        p.write_text('{"cases":{}}\n')
        source.write_text(valid)
        baseline = run("valid")
        source.write_text(json.dumps(self.facts, sort_keys=True, indent=2))
        self.assertEqual(run("reordered"), baseline)
        for key, wrong in (("schema", True), ("schema", 1.0), ("compilerErrors", False),
                           ("compilerErrors", 0.0), ("compilerErrors", 1)):
            with self.subTest(key=key, value=wrong):
                source.write_text(json.dumps({**json.loads(valid), key: wrong}), encoding="utf-8")
                with self.assertRaisesRegex(ValueError, "Unsupported or failed compiler facts"):
                    run("invalid-version-or-errors")
                self.assertFalse((self.root / "invalid-version-or-errors").exists())
        source.write_text(valid.replace('"compilerErrors": 0', '"compilerErrors": 1, "compilerErrors": 0', 1))
        with self.assertRaisesRegex(ValueError, "Duplicate preparation JSON field"):
            run("ambiguous-facts")
        source.write_text(valid)
        catalogue.write_text(original_catalogue.replace('"managedRoutes":', '"managedRoutes": [], "managedRoutes":', 1))
        with self.assertRaisesRegex(ValueError, "Duplicate preparation JSON field"):
            run("ambiguous-catalogue")
        catalogue.write_text(original_catalogue)
        p.write_text(existing[:-1] + ',"cases":{}}')
        with self.assertRaisesRegex(ValueError, "Duplicate preparation JSON field"):
            run("ambiguous-fixture-membership")
        self.assertFalse(any((self.root / name).exists() for name in (
            "ambiguous-facts", "ambiguous-catalogue", "ambiguous-fixture-membership")))
        self.assertEqual((self.root / self.path).read_text(), self.source)


if __name__ == "__main__":
    unittest.main()
