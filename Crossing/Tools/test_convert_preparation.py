import unittest
import hashlib
from convert_preparation import compiler_timeline


class CompilerTimelinePreparation(unittest.TestCase):
    def setUp(self):
        self.header = "        private static void Check(int seat, bool mode)\n        {\n"
        self.prefix = self.header + "            var d=OpenBoard();\n            int actor=Own(d,seat);\n"
        self.suffix = "            Require(actor>0 && mode);\n        }\n"
        self.caller = "        private static void Cases() { Check(0,false); Check(1,true); }\n"
        self.source = self.caller + self.prefix + self.suffix
        self.registry = "                return recipes;\n"
        self.catalogue = {"version":1,"cases":{"OTHER.A":["other"]}}
        self.plan = {
            "method":"Check","gameLocal":"d","declaringType":"Crossing.DuelChecks",
            "exactOriginal":self.prefix,"exactHeader":self.header,
            "prefixSha256":hashlib.sha256(self.prefix.encode()).hexdigest(),
            "parameters":[{"type":"int","name":"seat"},{"type":"bool","name":"mode"}],
            "variants":[{"args":["0","false"],"recipe":"test-check-0","cases":["SUITE.A"],
                         "originalRoot":"root","originalPredicate":"check-0"},
                        {"args":["1","true"],"recipe":"test-check-1","cases":["SUITE.A","SUITE.B"],
                         "originalRoot":"root","originalPredicate":"check-1"}],
            "outputs":[{"type":"int","name":"Actor","expression":"actor"}],
            "bindings":[{"local":"actor","expression":"values.Actor"}],
            "boundary":"Before original assertion", "completeVariants":True,
            "callerAnchors":[self.caller]}

    def test_compiler_variants_keep_suffix_and_exact_owner(self):
        source, registry, catalogue = compiler_timeline(self.source,self.registry,self.catalogue,self.plan)
        self.assertTrue(source.endswith(self.suffix))
        self.assertIn("(seat,mode) switch",source)
        self.assertIn('(1,true) => "test-check-1"',source)
        self.assertEqual(catalogue["cases"]["SUITE.A"],["test-check-0","test-check-1"])
        self.assertEqual(catalogue["cases"]["SUITE.B"],["test-check-1"])
        self.assertIn("original:() => global::Crossing.DuelChecks.AuthorCheck(0,false)",registry)
        retired, changed, same = compiler_timeline(source,registry,catalogue,self.plan,retire=True)
        self.assertTrue(retired.endswith(self.suffix))
        self.assertNotIn("AuthorCheck",retired)
        self.assertNotIn("AuthorCheck",changed)
        self.assertEqual(same,catalogue)

    def test_partial_compiler_retirement_keeps_unexecuted_original(self):
        source, registry, catalogue = compiler_timeline(self.source,self.registry,self.catalogue,self.plan)
        retired, changed, actual = compiler_timeline(source,registry,catalogue,
            {**self.plan,"qualified":["test-check-0"]},retire=True)
        self.assertTrue(retired.endswith(self.suffix))
        self.assertIn(": AuthorCheck(seat,mode);",retired)
        self.assertNotIn("test-check-1",changed)
        self.assertNotIn("SUITE.B",actual["cases"])
        self.assertEqual(actual["cases"]["SUITE.A"],["test-check-0"])

    def test_reject_compiler_projection_and_changed_prefix(self):
        for plan in (
            {**self.plan,"bindings":[{"local":"actor","expression":"values.Unknown"}]},
            {**self.plan,"bindings":[{"local":"actor","expression":"Call(values.Actor)"}]},
            {**self.plan,"prefixSha256":"0"*64},
        ):
            with self.subTest(plan=plan):
                with self.assertRaises(ValueError):
                    compiler_timeline(self.source,self.registry,self.catalogue,plan)
        with self.assertRaises(ValueError):
            compiler_timeline(self.source.replace("OpenBoard()","Another()"), self.registry,self.catalogue,self.plan)

    def test_full_retirement_requires_exact_complete_domain_anchor(self):
        source, registry, catalogue = compiler_timeline(self.source,self.registry,self.catalogue,self.plan)
        with self.assertRaises(ValueError):
            compiler_timeline(source.replace("Check(0,false)","Check(0,true)"),registry,catalogue,self.plan,retire=True)


if __name__ == "__main__":
    unittest.main()
