import copy
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

from generate_preparation_markers import active_routes, generate, main, marker_rows, select_roots
from preparation_source import digest


class Markers(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        (self.root / "Crossing/Tests").mkdir(parents=True)
        self.path = "Crossing/Tests/A.cs"
        self.anchor = "            var d=DeployedMatch();\n"
        self.source = ("    public static partial class DuelChecks\n    {\n"
                       "        static void Test()\n        {\n" + self.anchor
                       + "            d.Step();\n        }\n    }\n")
        (self.root / self.path).write_text(self.source)
        (self.root / "Crossing/Tests/ScenarioSaved.cs").write_text("                return recipes;\n")
        self.leaf = "Crossing.DuelChecks.Test()@Crossing/Tests/A.cs:0"
        self.parent = "Crossing.DuelChecks.Parent()@Crossing/Tests/B.cs:0"
        self.row = {"site": "early-test-0123456789ab", "path": self.path, "line": 5,
                    "anchor": self.anchor, "anchorSha256": digest(self.anchor),
                    "sourceSha256": digest(self.source), "ownerSymbol": self.leaf,
                    "declaringType": "Crossing.DuelChecks", "game": "d", "outputs": [],
                    "omitted": [], "liveAfterCompleteWithinBlock": True,
                    "qualification": "earliest fresh-world frontier", "cases": ["S.DuelChecks.Test"]}

    def node(self, identity, name, path):
        return {"id": identity, "name": name, "declaringType": "Crossing.DuelChecks", "path": path}

    def edge(self, source, target, kind="invocation", dynamic=False):
        return {"from": source, "to": target, "kind": kind, "dynamicDispatch": dynamic}

    def facts(self):
        return {"schema": 1, "compilerErrors": 0, "earlyFrontiers": [self.row], "phaseMarkers": [],
                "graphNodes": [self.node(self.leaf, "Test", self.path),
                               self.node(self.parent, "Parent", "Crossing/Tests/B.cs")],
                "graphEdges": [self.edge(self.parent, self.leaf)]}

    def test_deterministic_patch_and_owned_manifest(self):
        first = generate(self.root, [self.row])
        self.assertEqual(first, generate(self.root, [self.row]))
        self.assertIn("MarkPreparation", first["source.patch"])
        self.assertIn("markerCapture:true", first["source.patch"])
        self.assertEqual(json.loads(first["cases.json"]), {
            "S.DuelChecks.Test": {"fixed": [], "occurrences": [self.row["site"]]}})
        self.assertEqual((self.root / self.path).read_text(), self.source)
        self.assertNotIn("catalogue.json", first["source.patch"])

    def test_stale_and_unsafe_source(self):
        for key, value in (("sourceSha256", "0" * 64), ("anchorSha256", "f" * 64),
                           ("line", 4), ("path", "Crossing/Tests/../A.cs")):
            with self.subTest(key=key), self.assertRaises(ValueError):
                generate(self.root, [{**self.row, key: value}])

    def test_duplicate_and_untyped_projection(self):
        with self.assertRaises(ValueError):
            generate(self.root, [self.row, self.row])
        with self.assertRaises(ValueError):
            generate(self.root, [{**self.row, "outputs": [
                {"name": "State", "type": "object", "expression": "d.SaveState()"}]}])

    def test_alias_dedupe_and_aggregate_not_conversion_coverage(self):
        routes = {"S.DuelChecks.Test": ("DuelChecks.Test", self.path),
                  "ALIAS.DuelChecks.Test": ("DuelChecks.Test", self.path),
                  "S.DuelChecks.Parent": ("DuelChecks.Parent", "Crossing/Tests/B.cs"),
                  "S.DuelChecks.Test.0": ("DuelChecks.Test", self.path)}
        facts = self.facts()
        roots = select_roots(facts, routes, {"S.DuelChecks.Test"})
        self.assertEqual(roots.unresolved, ("S.DuelChecks.Test.0",))
        rows, _ = marker_rows(facts, roots, "early", set())
        self.assertEqual(rows[0]["cases"], ["S.DuelChecks.Test"])
        self.assertEqual(marker_rows(facts, roots, "observation", set())[0], [])

    def test_exact_method_group_under_registered_owner(self):
        facts = self.facts()
        enum = "Crossing.DuelChecks.Families()@Crossing/Tests/B.cs:1"
        facts["graphNodes"].append(self.node(enum, "Families", "Crossing/Tests/B.cs"))
        facts["graphEdges"] = [self.edge(self.parent, enum), self.edge(enum, self.leaf, "method-group-reference")]
        routes = {"S.DuelChecks.Parent.Test": ("DuelChecks.Parent", "Crossing/Tests/B.cs"),
                  "S.DuelChecks.Parent.Invented": ("DuelChecks.Parent", "Crossing/Tests/B.cs")}
        roots = select_roots(facts, routes, set())
        self.assertEqual(roots.roots, {"S.DuelChecks.Parent.Test": self.leaf})
        self.assertEqual(roots.unresolved, ("S.DuelChecks.Parent.Invented",))

    def test_admission_and_invalid_facts(self):
        inv = {"managedRoutes": [["root", "S", "DuelChecks.Parent", self.path, "ordinary"],
                                 ["host", "H", "DuelChecks.Test", self.path, "host"]],
               "managedProbeChildren": {"DuelChecks.Parent": ["DuelChecks.Test"]}}
        self.assertEqual(active_routes(inv, {"S", "H"}, {("S", "DuelChecks.Parent")}),
                         {"S.DuelChecks.Test": ("DuelChecks.Parent", self.path)})
        facts = self.facts()
        roots = select_roots(facts, {"S.DuelChecks.Test": ("DuelChecks.Test", self.path)}, set())
        self.assertEqual(marker_rows(facts, roots, "early", {"S.DuelChecks.Test"})[0], [])
        missing = copy.deepcopy(facts)
        missing["compilerErrors"] = 1
        with self.assertRaises(ValueError):
            select_roots(missing, {}, set())
        duplicate = copy.deepcopy(facts)
        duplicate["graphNodes"].append(duplicate["graphNodes"][0])
        with self.assertRaises(ValueError):
            select_roots(duplicate, {}, set())

        catalogue = self.root / "Crossing/Tools/checkout_inventory.json"
        catalogue.parent.mkdir()
        tracked = Path(__file__).with_name(catalogue.name).read_text(encoding="utf-8")
        catalogue.write_text(tracked, encoding="utf-8")
        source = self.root / "facts.json"
        empty = {"schema": 1, "compilerErrors": 0, "graphNodes": [], "graphEdges": [], "earlyFrontiers": []}

        def run(label):
            output = self.root / label
            with patch("sys.argv", ["markers", str(self.root), str(source), str(output)]):
                main()
            return {path.name: path.read_bytes() for path in output.iterdir()}

        valid = json.dumps(empty)
        source.write_text(valid, encoding="utf-8")
        normal = run("valid")
        source.write_text(json.dumps(empty, sort_keys=True, indent=2), encoding="utf-8")
        self.assertEqual(run("reordered"), normal)
        for key, wrong in (("schema", True), ("schema", 1.0), ("compilerErrors", False),
                           ("compilerErrors", 0.0), ("compilerErrors", 1)):
            with self.subTest(key=key, value=wrong):
                source.write_text(json.dumps({**json.loads(valid), key: wrong}), encoding="utf-8")
                with self.assertRaisesRegex(ValueError, "Unsupported or failed compiler facts"):
                    run("invalid-version-or-errors")
                self.assertFalse((self.root / "invalid-version-or-errors").exists())
        source.write_text(valid.replace('"compilerErrors": 0', '"compilerErrors": 1, "compilerErrors": 0', 1),
                          encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "Duplicate preparation JSON field"):
            run("ambiguous-facts")
        source.write_text(valid, encoding="utf-8")
        catalogue.write_text(tracked.replace('"managedRoutes":', '"managedRoutes": [], "managedRoutes":', 1),
                             encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "Duplicate preparation JSON field"):
            run("ambiguous-catalogue")
        self.assertFalse((self.root / "ambiguous-facts").exists())
        self.assertFalse((self.root / "ambiguous-catalogue").exists())
        self.assertEqual((self.root / self.path).read_text(), self.source)


if __name__ == "__main__":
    unittest.main()
