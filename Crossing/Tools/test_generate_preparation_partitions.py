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
                             "line": self.parent_source[:self.parent_source.index(anchor)].count("\n") + 1,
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


class MixedPartitions(unittest.TestCase):
    """Straight-line siblings before one finite loop, owned by a whole original route."""
    root_id = "case:public/RIDGE_ROLES/DuelChecks.Mixed"
    owner = "DuelChecks.Mixed"
    path = "Crossing/Tests/Mixed.cs"
    parent_source = '''public static void Mixed()
        {
            Profiles();
            Single();
            Custom();
            for (int seat = 0; seat < 2; seat++)
            {
                Alpha(seat);
                Beta(seat);
                Console.WriteLine($"PASS road {seat}, first; " +
                    "second");
            }
        }'''
    openings = {"Profiles": ["Road"], "Single": ["Road"], "Custom": [], "Alpha": ["Road"], "Beta": ["Road"]}
    frozen = ["Profiles/Workshop/advance", "Profiles/Workshop/return", "Single", "Custom",
              "Alpha/seat-0", "Alpha/seat-1", "Beta/seat-0", "Beta/seat-1"]

    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        tests = self.root / "Crossing/Tests"
        (tests / "Fixtures/Situations").mkdir(parents=True)
        (self.root / "Crossing/Tools").mkdir()
        self.inventory = {"managedRoutes": [[self.root_id, "RIDGE_ROLES", self.owner, self.path, "ordinary"]],
                          "managedProbeChildren": {"DuelChecks.Other": ["DuelChecks.Other.0"]},
                          "reviewedGameplayDue": {"unbound": [[self.root_id, list(self.frozen), []]],
                                                  "childSelectors": []}}
        (self.root / "Crossing/Tools/checkout_inventory.json").write_text(json.dumps(self.inventory, indent=2)+"\n")
        (tests / "Fixtures/Situations/catalogue.json").write_text('{"cases":{}}\n')
        (tests / "Checks.cs").write_text("            if (probe==DuelChecks.RetakeChecks)\n")
        (tests / "CheckFamilies.cs").write_text(
            "var regular=probes.Where(p=>p!=DuelChecks.RetakeChecks).ToArray();\n"
            ".Concat(probes.Contains((Action)DuelChecks.StandingChecks) ? StandingCases : Array.Empty<Family>()).ToArray();\n")
        self.build(self.parent_source)

    def build(self, parent):
        """Write source and matching facts, so a negative never fails on a stale hash."""
        source = "        " + parent + "\n"
        row = {"declaringType": "Crossing.DuelChecks", "path": self.path}
        methods = [{**row, "name": "Mixed", "line": 1, "anchorSha256": digest(parent),
                    "parameters": [], "openingCalls": [], "callers": []}]
        for name, openings in self.openings.items():
            seated = name in ("Alpha", "Beta")
            leaf = (f"private static void {name}({'int seat' if seated else ''})\n"
                    "        {\n            var d=Road();\n            d.Step();\n        }")
            anchor = name + ("(seat)" if seated else "()")
            callers = [{"owner": "Mixed", "path": self.path, "ownerSha256": digest(parent),
                        "anchor": anchor, "anchorSha256": digest(anchor),
                        "line": parent[:parent.index(anchor)].count("\n") + 1,
                        "arguments": [{"expression": "seat", "type": "int", "symbol": "seat", "constant": False}]
                        if seated else [],
                        "loops": [], "forLoops": ["for (int seat = 0; seat < 2; seat++)"] if seated else []}]
            methods.append({**row, "name": name, "line": len(source.splitlines()) + 1, "anchorSha256": digest(leaf),
                            "parameters": [{"name": "seat", "type": "int"}] if seated else [],
                            "openingCalls": list(openings), "callers": callers})
            source += "        " + leaf + "\n"
        (self.root / self.path).write_text(source)
        self.facts = {"schema": 1, "compilerErrors": 0, "methods": methods}

    def method(self, name):
        return next(row for row in self.facts["methods"] if row["name"] == name)

    def members(self):
        return self.inventory["reviewedGameplayDue"]["unbound"][0][1]

    def plan(self, retain_live=True):
        return discover(self.root, self.facts, self.inventory, self.root_id, self.owner, retain_live)

    def bind(self, plan):
        review = self.inventory["reviewedGameplayDue"]
        review["compilerPartitions"] = [[self.root_id, leaf["predicate"], leaf["selector"], self.owner]
                                        for leaf in plan["leaves"]]
        review["compilerPartitionLive"] = [[self.root_id, row["method"], row["selector"], self.owner]
                                           for row in plan["live"]]
        return review

    def test_exact_identities_and_separate_orders(self):
        plan = self.plan()
        self.assertEqual([(leaf["predicate"], leaf["method"], leaf["args"]) for leaf in plan["leaves"]],
                         [("Single", "Single", []), ("Alpha/seat-0", "Alpha", ["0"]), ("Alpha/seat-1", "Alpha", ["1"]),
                          ("Beta/seat-0", "Beta", ["0"]), ("Beta/seat-1", "Beta", ["1"])])
        self.assertEqual([(row["method"], row["predicates"]) for row in plan["live"]],
                         [("Profiles", self.frozen[:2]), ("Custom", ["Custom"])])
        by_predicate = {leaf["predicate"]: leaf["selector"] for leaf in plan["leaves"]}
        self.assertEqual(plan["sourceOrder"], [
            self.owner + ".Live.Profiles", by_predicate["Single"], self.owner + ".Live.Custom",
            by_predicate["Alpha/seat-0"], by_predicate["Beta/seat-0"],
            by_predicate["Alpha/seat-1"], by_predicate["Beta/seat-1"]])
        covered = [*by_predicate, *(value for row in plan["live"] for value in row["predicates"])]
        self.assertEqual(sorted(covered), sorted(self.frozen))

    def test_unsupported_siblings_need_the_explicit_option(self):
        with self.assertRaisesRegex(ValueError, "Unsupported sibling Profiles"):
            self.plan(retain_live=False)
        # A complete group needs no option and reports nothing live.
        self.openings = {**self.openings, "Custom": ["Road"]}
        self.build(self.parent_source)
        self.members()[:2] = ["Profiles"]
        (self.root / "Crossing/Tools/checkout_inventory.json").write_text(json.dumps(self.inventory, indent=2)+"\n")
        plan = self.plan(retain_live=False)
        self.assertEqual(plan["live"], [])
        self.assertEqual([leaf["predicate"] for leaf in plan["leaves"]], ["Profiles", *self.frozen[2:]])
        patch_text = emit(self.root, self.facts, self.inventory, [plan])
        self.assertNotIn("compilerPartitionLive", patch_text)

    def test_patch_registers_live_calls_without_credit(self):
        plan = self.plan()
        patch_text = emit(self.root, self.facts, self.inventory, [plan])
        self.assertEqual(patch_text, emit(self.root, self.facts, self.inventory, [plan]))
        self.assertNotIn("Mixed.cs", patch_text)
        self.assertEqual(patch_text.count("Probe(() => Profiles()"), 1)
        self.assertEqual(patch_text.count("Probe(() => Custom()"), 1)
        self.assertIn('+    "DuelChecks.Mixed": [', patch_text)
        self.assertIn('+    "compilerPartitionLive": [', patch_text)
        self.assertNotIn('"RIDGE_ROLES.DuelChecks.Mixed.Live.', patch_text)
        self.assertNotIn('+      ["' + self.root_id + '", "Profiles/', patch_text)
        self.inventory["managedProbeChildren"][self.owner] = ["DuelChecks.Mixed.0"]
        with self.assertRaisesRegex(ValueError, "not registered"):
            self.plan()

    def test_dependent_or_conditional_source_refused(self):
        before = self.parent_source
        changes = {
            "shared world": before.replace("            Profiles();", "            var d=Road();\n            Profiles();"),
            "conditional call": before.replace("Single();", "if (ready) Single();"),
            "mutating output": before.replace("{seat}, first", "{Next(seat)}, first"),
            "computed output": before.replace('"second"', "Report()"),
            "conditional arm": before.replace("Beta(seat);", "if (seat==0) Beta(seat);"),
            "carried state": before.replace("Beta(seat);", "Beta(seat); total+=seat;"),
            "second loop": before.replace("            Single();", "            for (int i = 0; i < 2; i++) Other(i);\n            Single();"),
            "later call": before.removesuffix("}") + "    Later();\n        }",
            "unknown call": before.replace("Single();", "Single(); Later();"),
            "repeated call": before.replace("Single();", "Single(); Single();"),
            "wider domain": before.replace("seat < 2", "seat < 3"),
            "unknown domain": before.replace("seat < 2", "seat < seats"),
        }
        for label, changed in changes.items():
            with self.subTest(change=label):
                self.assertNotEqual(changed, before)
                self.build(changed)
                with self.assertRaises(ValueError):
                    self.plan()
        self.build(before)
        self.plan()

    def test_changed_compiler_evidence_refused(self):
        def swap_lines():
            first, second = (self.method(name)["callers"][0] for name in ("Alpha", "Beta"))
            first["line"], second["line"] = second["line"], first["line"]

        changes = {
            "source order": swap_lines,
            "direct call in a loop": lambda: self.method("Single")["callers"][0].update(forLoops=["for(;;)"]),
            "loop call without its loop": lambda: self.method("Alpha")["callers"][0].update(forLoops=[]),
            "looped leaf without a fresh world": lambda: self.method("Beta").update(openingCalls=[]),
            "changed live source": lambda: self.method("Custom").update(anchorSha256=digest("other")),
            "missing call": lambda: self.method("Single").update(callers=[]),
            "extra call": lambda: self.method("Mixed").update(callers=copy.deepcopy(self.method("Single")["callers"])),
        }
        for label, change in changes.items():
            with self.subTest(change=label):
                self.build(self.parent_source)
                change()
                with self.assertRaises(ValueError):
                    self.plan()

    def test_frozen_membership_is_checked_separately(self):
        # A different frozen order changes only the catalogue order.
        expected = {leaf["predicate"]: leaf["selector"] for leaf in self.plan()["leaves"]}
        source_order = self.plan()["sourceOrder"]
        self.members().reverse()
        plan = self.plan()
        self.assertEqual([leaf["predicate"] for leaf in plan["leaves"]],
                         [value for value in reversed(self.frozen) if value in expected])
        self.assertEqual({leaf["predicate"]: leaf["selector"] for leaf in plan["leaves"]}, expected)
        self.assertEqual(plan["sourceOrder"], source_order)
        for label, members in (("missing", self.frozen[:-1]), ("extra", [*self.frozen, "Gamma/seat-0"]),
                               ("repeated", [*self.frozen, "Single"]),
                               ("missing live", [value for value in self.frozen if value != "Custom"]),
                               ("renamed", [value.replace("Alpha/seat-1", "Alpha/seat-2") for value in self.frozen])):
            with self.subTest(members=label):
                self.members()[:] = members
                with self.assertRaises(ValueError):
                    self.plan()

    def test_dispatcher_cannot_credit_or_lose_live_calls(self):
        plan = self.plan()
        source = dispatcher_source([plan])
        original = copy.deepcopy(self.inventory)
        self.bind(plan)
        verify_partition_code(self.inventory, source)
        for before, after in (("Alpha(0)", "Alpha(1)"), ("Custom()", "Single()"), ("Single()", "Custom()")):
            with self.subTest(before=before), self.assertRaises(ValueError):
                verify_partition_code(self.inventory, source.replace(before, after, 1))

        def credit_predicate(review):
            review["childSelectors"].append([self.root_id, "Custom", "RIDGE_ROLES.Other"])

        def credit_selector(review):
            review["childSelectors"].append([self.root_id, "Single", "RIDGE_ROLES." + plan["live"][1]["selector"]])

        def promote(review):
            review["compilerPartitionLive"].pop()
            review["compilerPartitions"].insert(1, [self.root_id, "Custom", plan["live"][1]["selector"], self.owner])

        changes = {
            "credited predicate": credit_predicate,
            "credited selector": credit_selector,
            "promoted call": promote,
            "lost live call": lambda review: review["compilerPartitionLive"].pop(),
            "repeated live call": lambda review: review["compilerPartitionLive"].append(review["compilerPartitionLive"][0]),
            "unknown live call": lambda review: review["compilerPartitionLive"].append(
                [self.root_id, "Gamma", self.owner + ".Live.Gamma", self.owner]),
            "qualified and live": lambda review: review["compilerPartitionLive"].append(
                [self.root_id, "Single", self.owner + ".Live.Single", self.owner]),
            "reordered rows": lambda review: review["compilerPartitions"].reverse(),
            "only live rows": lambda review: review["compilerPartitions"].clear(),
        }
        for label, change in changes.items():
            with self.subTest(change=label):
                self.inventory = copy.deepcopy(original)
                change(self.bind(plan))
                with self.assertRaises(ValueError):
                    verify_partition_code(self.inventory, source)


if __name__ == "__main__":
    unittest.main()
