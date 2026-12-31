import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from scan_preparation_candidates import manifest, scan_sources, write_manifest


PATH = "Crossing/Tests/Test.cs"
SOURCE = """class Tests {
    private static Duel DeployedMatch() => OpenBoard();
    private static void Example()
    {
        var game = DeployedMatch();
        Require(game.Ready);
    }
}
"""
ROOT = "case:public/SUITE/DuelChecks.Owner"
SELECTOR = "SUITE.Example"


def row(predicate="Example", selector=SELECTOR, classification="eligible-candidate"):
    return dict(root=ROOT, predicate=predicate, selector=selector, classification=classification)


def build(rows=None, source=SOURCE, catalogue=None, path=PATH):
    if rows is None:
        rows = [row()]
    report = dict(caseBindings=rows,
                  eligibleCandidates=sum(r["classification"] == "eligible-candidate" for r in rows))
    return manifest(report, {ROOT: PATH}, catalogue or {}, {path: source})


class ScanPreparationCandidates(unittest.TestCase):
    def test_exact_anchor_and_typed_return_declaration(self):
        data = build()
        case, = data["candidates"]
        self.assertEqual(case["category"], "bounded-duel-prefix-candidate")
        self.assertEqual(case["qualification"], "unqualified")
        site = case["methodCandidate"]["sites"][0]
        start, end = site["assignmentOffsets"]
        self.assertEqual(SOURCE[start:end], site["anchor"])
        self.assertEqual(site["captureLocals"], [{"name": "game", "declaredOrHelperReturnType": "Duel"}])
        self.assertFalse(site["semanticLiveOutsProven"])
        self.assertTrue(site["prefixAnchorUniqueInSource"])

    def test_wrong_owner_and_selectorless_are_not_automatic(self):
        self.assertEqual(build(path="Crossing/Tests/Other.cs")["candidates"][0]["category"], "source-owner-review")
        self.assertEqual(build(rows=[row(selector=None)])["candidates"][0]["category"], "partition-required")
        exact = build(rows=[row(selector="SUITE.Tests.Example")], path="Crossing/Tests/Other.cs")["candidates"][0]
        self.assertEqual(exact["category"], "bounded-duel-prefix-candidate")
        self.assertTrue(exact["directTypeMethodSelectorMatches"])

    def test_duplicate_method_names_not_false_unique(self):
        source = SOURCE + "class Other { private static void Example(int x) { OtherWork(); } }"
        self.assertEqual(build(source=source)["categories"], {"no-unique-method-anchor": 1})

    def test_multi_open_and_repeated_assignment_with_unique_method_anchor(self):
        two = SOURCE.replace("Require(game.Ready);", "var next = DeployedMatch();")
        self.assertEqual(build(source=two)["candidates"][0]["category"], "multi-open-review")
        repeated = SOURCE + "class Other { private static void Other() { var game = DeployedMatch(); } }"
        case = build(source=repeated)["candidates"][0]
        self.assertEqual(case["category"], "bounded-duel-prefix-candidate")
        site = case["methodCandidate"]["sites"][0]
        self.assertFalse(site["anchorUniqueInSource"])
        self.assertTrue(site["prefixAnchorUniqueInSource"])
        # A duplicate complete anchor, even in a comment, is unsuitable for
        # the exact-match source transformer.
        repeated_prefix = SOURCE + "/*" + site["prefixAnchor"] + "*/"
        self.assertEqual(build(source=repeated_prefix)["candidates"][0]["category"], "nonunique-or-nonprefix-review")

    def test_comments_strings_and_chained_calls_not_anchors(self):
        source = SOURCE.replace("var game = DeployedMatch();", '// var game = DeployedMatch();\n        var text = "var game = DeployedMatch();";')
        self.assertEqual(build(source=source)["categories"], {"no-unique-method-anchor": 1})
        source = SOURCE.replace("DeployedMatch();", "DeployedMatch().Copy();")
        self.assertEqual(build(source=source)["categories"], {"no-unique-method-anchor": 1})

    def test_prefix_assertion_and_tuple_are_review_only(self):
        prefix = SOURCE.replace("var game = DeployedMatch();", "Require(Ready);\n        var game = DeployedMatch();")
        case, = build(source=prefix)["candidates"]
        self.assertEqual(case["category"], "nonunique-or-nonprefix-review")
        self.assertTrue(case["methodCandidate"]["sites"][0]["prefixAssertionToken"])
        source = SOURCE.replace("private static Duel DeployedMatch()", "private static (Duel Game,int Id) ProjectRoad()")
        source = source.replace("var game = DeployedMatch();", "var (game,id) = ProjectRoad();")
        site = build(source=source)["candidates"][0]["methodCandidate"]["sites"][0]
        self.assertEqual(site["captureLocals"], [{"name": "game", "declaredOrHelperReturnType": "Duel"},
                                               {"name": "id", "declaredOrHelperReturnType": "int"}])

    def test_bound_excluded_and_duplicate_identity_rejected(self):
        self.assertEqual(build(catalogue={SELECTOR: ["existing"]})["categories"], {"already-catalogue-bound": 1})
        with self.assertRaisesRegex(ValueError, "Duplicate original"):
            build(rows=[row(), row()])
        self.assertEqual(build(rows=[row(classification="short-direct")])["eligibleDenominator"], 0)

    def test_explicit_output_never_overwrites(self):
        with TemporaryDirectory() as folder:
            output = Path(folder) / "candidates.json"
            data = build()
            write_manifest(data, output)
            self.assertEqual(json.loads(output.read_text()), data)
            original = output.read_bytes()
            with self.assertRaises(FileExistsError):
                write_manifest({}, output)
            self.assertEqual(output.read_bytes(), original)

    def test_stable_output_order(self):
        source = SOURCE + "class Other { private static void Extra() { var another = DeployedMatch(); } }"
        rows = [row("Example"), row("Extra", "SUITE.Extra")]
        self.assertEqual(build(rows=rows, source=source), build(rows=rows[::-1], source=source))
        self.assertEqual(scan_sources({PATH: source}), scan_sources({PATH: source}))


if __name__ == "__main__":
    unittest.main()
