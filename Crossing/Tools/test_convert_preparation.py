import unittest
from contextlib import redirect_stdout
import hashlib
from io import StringIO
import json
from pathlib import Path
from tempfile import TemporaryDirectory
from types import SimpleNamespace
from unittest.mock import Mock, patch
import convert_preparation
from convert_preparation import batch, compiler_timeline


def grouped_probes(provider):
    return ("DuelChecks.RidgeFocus",) if provider == "RIDGE_MANAGED" else ()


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

        with TemporaryDirectory() as temp:
            project = Path(temp)
            paths = {
                project / "Tests/Cases.cs": self.source,
                project / "Tests/ScenarioSaved.cs": self.registry,
                project / "Tests/Fixtures/Situations/catalogue.json": json.dumps(self.catalogue),
            }
            for path, contents in paths.items():
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_text(contents)
            plan = {**self.plan, "source": "Cases.cs",
                    "sourceSha256": hashlib.sha256(self.source.encode()).hexdigest()}
            plan_file = project / "plan.json"
            launcher = project / "Tools/convert_preparation.py"
            output = []
            with patch.object(convert_preparation, "__file__", str(launcher)):
                for contents in (json.dumps(plan), json.dumps(plan, indent=2, sort_keys=True)):
                    plan_file.write_text(contents)
                    with patch("sys.argv", [str(launcher), str(plan_file)]), redirect_stdout(StringIO()) as diff:
                        convert_preparation.main()
                    output.append(diff.getvalue())
                self.assertEqual(output[0], output[1])
                self.assertIn('test-check-0', output[0])
                valid = json.dumps(plan)
                for ambiguous in (valid.replace('"source":', '"source": "Other.cs", "source":', 1),
                                  valid.replace('"recipe":', '"recipe": "another-case", "recipe":', 1)):
                    self.assertNotEqual(valid, ambiguous)
                    plan_file.write_text(ambiguous)
                    with patch("sys.argv", [str(launcher), str(plan_file), "--apply"]):
                        with self.assertRaisesRegex(ValueError, "Duplicate preparation JSON field"):
                            convert_preparation.main()
                    self.assertEqual({path: path.read_text() for path in paths}, paths)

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

    def test_batch_refuses_existing_catalogue_or_archive_recipe(self):
        for existing in ("catalogue", "archive", "symlink"):
            with self.subTest(existing=existing), TemporaryDirectory() as temp:
                project = Path(temp)
                tests = project / "Tests"
                fixtures = tests / "Fixtures" / "Situations"
                fixtures.mkdir(parents=True)
                source = tests / "Cases.cs"
                source.write_text(self.source)
                (tests / "ScenarioSaved.cs").write_text(self.registry)
                catalogue = {"version":1,"cases":dict(self.catalogue["cases"])}
                if existing == "catalogue":
                    catalogue["cases"]["OLD.A"] = ["test-check-0"]
                elif existing == "archive":
                    (fixtures / "test-check-0").mkdir()
                else:
                    (fixtures / "test-check-0").symlink_to(fixtures / "missing")
                (fixtures / "catalogue.json").write_text(json.dumps(catalogue))
                plan = {**self.plan,"source":"Cases.cs",
                        "sourceSha256":hashlib.sha256(self.source.encode()).hexdigest()}
                with self.assertRaisesRegex(ValueError,"Existing preparation recipe: test-check-0"):
                    batch(project,[plan])
                self.assertEqual(source.read_text(),self.source)

    def test_requests_derive_plans_from_full_facts_and_reviewed_owners(self):
        header = "        private static void Build()\n        {\n"
        prefix = header + "            var d=OpenBoard();\n            int actor=Own(d,0);\n"
        original = prefix + "            Require(actor>0);\n        }\n"
        sha = lambda text: hashlib.sha256(text.encode()).hexdigest()
        candidate = {"path":"Crossing/Tests/Cases.cs","method":"Build","declaringType":"Crossing.DuelChecks",
                     "game":"d","inherited":False,"parameters":[],"invalid":[],"header":header,"prefix":prefix,
                     "outputs":self.plan["outputs"],"bindings":self.plan["bindings"],"prefixSha256":sha(prefix),
                     "sourceSha256":sha(original),"qualification":"typed-liveout-candidate"}
        facts = {"schema":1,"compilerErrors":0,"candidates":[candidate]}
        root, leaf = "case:public/RIDGE_MANAGED/DuelChecks.RidgeFocus", "DuelChecks.Build"
        inventory = self.inventory(root,[[root,leaf,"RIDGE_MANAGED."+leaf]],[leaf])
        variant = {"selector":"RIDGE_MANAGED."+leaf,"recipe":"build","args":[]}
        request = {"method":leaf,"boundary":"Before the check","variants":[variant]}

        plan, = convert_preparation.compiler_plans(facts,inventory,[request],grouped_probes)
        source, registry, catalogue = compiler_timeline(original,self.registry,self.catalogue,plan)
        self.assertTrue(source.endswith("            Require(actor>0);\n        }\n"))
        self.assertEqual({key for key, ids in catalogue["cases"].items() if "build" in ids},
                         {"RIDGE_MANAGED."+leaf,"WHOLE.DuelChecks.RidgeFocus","HELD.Build"})
        with self.assertRaisesRegex(ValueError,"captured recipe"):
            convert_preparation.compiler_plans(facts,inventory,[{**request,"retire":True}],grouped_probes)
        retiring, = convert_preparation.compiler_plans(facts,inventory,[{**request,"retire":True}],grouped_probes,
                                                       lambda keys: {key:("build",) for key in keys})
        self.assertTrue(retiring["retireGenericTimeline"])
        self.assertIs(retiring["completeVariants"],True)
        retired, changed, _ = compiler_timeline(source,registry,catalogue,retiring,retire=True)
        self.assertNotIn("AuthorBuild",retired+changed)

        with TemporaryDirectory() as temp:
            project = Path(temp)
            files = {"Tests/Cases.cs":original,"Tests/ScenarioSaved.cs":self.registry,
                     "Tests/Fixtures/Situations/catalogue.json":json.dumps(self.catalogue),
                     "Tools/checkout_inventory.json":json.dumps(inventory),
                     "facts.json":json.dumps(facts),"request.json":json.dumps([request])}
            for name, contents in files.items():
                (project/name).parent.mkdir(parents=True,exist_ok=True)
                (project/name).write_text(contents)
            launcher = str(project/"Tools/convert_preparation.py")
            argv = [launcher,str(project/"request.json"),"--facts",str(project/"facts.json")]
            partition = SimpleNamespace(grouped_probes=grouped_probes)
            with patch.object(convert_preparation,"__file__",launcher), patch.dict("sys.modules",scenario=partition):
                with patch("sys.argv",argv), redirect_stdout(StringIO()) as diff:
                    convert_preparation.main()
                self.assertIn('LoadTimeline<BuildOutputs>("build")',diff.getvalue())
                self.assertEqual({name:(project/name).read_text() for name in files},files)
                with patch("sys.argv",[*argv,"--apply"]), redirect_stdout(StringIO()):
                    convert_preparation.main()
            self.assertEqual((project/"Tests/Cases.cs").read_text(),source)

        excerpt = {"candidates":[candidate]}
        for changed_facts, changed_request in (
            (excerpt, request),
            ({**facts,"compilerErrors":1}, request),
            ({**facts,"candidates":[]}, request),
            ({**facts,"candidates":[candidate,candidate]}, request),
            ({**facts,"candidates":[{**candidate,"invalid":["rules:Config"]}]}, request),
            ({**facts,"candidates":[{**candidate,"parameters":self.plan["parameters"]}]}, request),
            ({**facts,"candidates":[{**candidate,"inherited":True}]}, request),
            (facts, {**request,"variants":[{**variant,"selector":"RIDGE_MANAGED.DuelChecks.Unknown"}]}),
            (facts, {**request,"variants":[{**variant,"cases":["WHOLE.DuelChecks.RidgeFocus"]}]}),
            (facts, {**request,"variants":[variant,variant]}),
            (facts, {**request,"prefixSha256":sha(prefix)}),
            (facts, "request"),
            (facts, {**request,"method":[leaf]}),
            (facts, {**request,"boundary":""}),
            (facts, {**request,"boundary":{"text":"Before"}}),
            (facts, {**request,"retire":"true"}),
            (facts, {**request,"assertionTrace":1}),
            (facts, {**request,"variants":[{**variant,"selector":None}]}),
            (facts, {**request,"variants":[{**variant,"recipe":["build"]}]}),
            (facts, {**request,"variants":[{**variant,"args":""}]}),
            (facts, {**request,"variants":[{**variant,"args":[0]}]}),
        ):
            with self.subTest(facts=changed_facts,request=changed_request), self.assertRaises(ValueError):
                convert_preparation.compiler_plans(changed_facts,inventory,[changed_request],grouped_probes)

    @staticmethod
    def inventory(root, reviewed, children):
        return {
            "reviewedGameplayDue":{"childSelectors":reviewed},
            "managedProbeChildren":{"DuelChecks.RidgeFocus":children},
            "managedRoutes":[[root,"RIDGE_MANAGED","DuelChecks.RidgeFocus","x.cs","ordinary",root],
                             ["case:public/WHOLE/DuelChecks.RidgeFocus","WHOLE","DuelChecks.RidgeFocus","x.cs","ordinary",root],
                             ["case:public/HELD/Build","HELD","DuelChecks.Build","x.cs","official-aggregate-held",None],
                             ["case:public/OTHER/DuelChecks.Else","OTHER","DuelChecks.Else","x.cs","ordinary",None]]}

    def test_owning_cases_match_an_existing_reviewed_binding(self):
        from scenario import grouped_probes as partition
        project = Path(convert_preparation.__file__).resolve().parent.parent
        inventory = json.loads((project/"Tools/checkout_inventory.json").read_text())
        catalogue = json.loads((project/"Tests/Fixtures/Situations/catalogue.json").read_text())["cases"]
        _, _, cases = convert_preparation.owning_cases(
            inventory,"RIDGE_SCENARIOS.DuelChecks.StandingChecks.SurveyedThreatAssigned",partition)
        self.assertEqual(set(cases),{key for key, ids in catalogue.items() if "standing-threat-assigned" in ids})

    def test_argument_requests_require_the_complete_caller_domain(self):
        root = "case:public/RIDGE_MANAGED/DuelChecks.RidgeFocus"
        rows = [(f"DuelChecks.Cases.{name}.{seat}",str(seat),mode)
                for seat in (0,1) for name, mode in (("Repair","false"),("Ammunition","true"))]
        inventory = self.inventory(root,[[root,f"probe-{n}","RIDGE_MANAGED."+leaf] for n,(leaf,_,_) in enumerate(rows)],
                                   [leaf for leaf,_,_ in rows])
        bank, mode = {"expression":"bank","constant":False}, {"expression":"mode","constant":False}
        call = {"path":"Crossing/Tests/Cases.cs","anchor":"Check(bank,mode)","arguments":[bank,mode],
                "forLoops":["for(int seat=0;seat<2;seat++)"],
                "loops":[{"variable":"mode","domain":"new[]{false,true}"}]}
        candidate = {"path":"Crossing/Tests/Cases.cs","method":"Check","declaringType":"Crossing.DuelChecks","game":"d",
                     "inherited":False,"invalid":[],"qualification":"typed-liveout-candidate","callers":[call],
                     "parameters":self.plan["parameters"],"header":self.header,"prefix":self.prefix,
                     "outputs":self.plan["outputs"],"bindings":self.plan["bindings"],
                     "prefixSha256":self.plan["prefixSha256"],"sourceSha256":"0"*64}
        variants = [{"selector":"RIDGE_MANAGED."+leaf,"recipe":f"check-{n}","args":[seat,value]}
                    for n,(leaf,seat,value) in enumerate(rows)]

        def derive(callers, chosen):
            facts = {"schema":1,"compilerErrors":0,"candidates":[{**candidate,"callers":callers}]}
            request = {"method":"DuelChecks.Check","boundary":"Before the check","assertionTrace":False,"variants":chosen}
            return convert_preparation.compiler_plans(facts,inventory,[request],grouped_probes)

        plan, = derive([call],variants)
        source, registry, catalogue = compiler_timeline(self.prefix+self.suffix,self.registry,self.catalogue,plan)
        self.assertIn('(1,false) => "check-2"',source)
        self.assertNotIn("PreparationAssertions",source)
        self.assertNotIn("assertionTrace",registry)
        self.assertEqual(catalogue["cases"]["WHOLE.DuelChecks.RidgeFocus"],[f"check-{n}" for n in range(4)])
        self.assertEqual(plan["callerAnchors"],["Check(bank,mode)"])

        swapped = [{**v,"args":[str(1-int(v["args"][0])),v["args"][1]]} for v in variants]
        for name, callers, chosen in (
            ("missing variant",[call],variants[:-1]),
            ("missing seat",[call],variants[:2]),
            ("missing mode",[call],variants[::2]),
            ("swapped seats",[call],swapped),
            ("expression argument",[call],[{**variants[0],"args":["Seat()","false"]},*variants[1:]]),
            ("second caller",[call,call],variants),
            ("no caller",[],variants),
            ("constant argument",[{**call,"arguments":[{"expression":"0","constant":True},mode]}],variants),
            ("unknown loop",[{**call,"loops":[{"variable":"mode","domain":"Modes()"}]}],variants),
        ):
            with self.subTest(name), self.assertRaises(ValueError):
                derive(callers,chosen)

        # Each selector's real call, independent of anything a request claims.
        calls = {"RIDGE_MANAGED."+leaf:("Check",(seat,value)) for leaf,seat,value in rows}
        other = {**candidate,"method":"Other","header":self.header.replace("Check","Other"),
                 "prefix":self.prefix.replace("Check","Other")}
        other["prefixSha256"] = hashlib.sha256(other["prefix"].encode()).hexdigest()
        facts = {"schema":1,"compilerErrors":0,"candidates":[candidate,other]}

        def retire(method, chosen, captured=True):
            request = {"method":"DuelChecks."+method,"boundary":"Before the check","assertionTrace":False,"variants":chosen}
            applied, = convert_preparation.compiler_plans(facts,inventory,[request],grouped_probes)
            self.assertIs(applied["completeVariants"],False)
            arms = {(applied["method"],tuple(v["args"])):v["recipe"] for v in applied["variants"]}
            # The production capture loads only the arm its real call reaches.
            loaded = lambda keys: {key:(arms[calls[key]],) for key in keys if calls[key] in arms}
            result, = convert_preparation.compiler_plans(facts,inventory,[{**request,"retire":True}],grouped_probes,
                                                         loaded if captured else None)
            return result

        retiring = retire("Check",variants)
        self.assertIs(retiring["completeVariants"],False)
        retired, changed, same = compiler_timeline(source,registry,catalogue,retiring,retire=True)
        self.assertIn(": AuthorCheck(seat,mode);",retired)
        self.assertTrue(retired.endswith(self.suffix))
        self.assertNotIn("original:",changed)
        self.assertEqual(same,catalogue)

        flipped = [{**v,"args":[v["args"][0],"false" if v["args"][1]=="true" else "true"]} for v in variants]
        for name, method, chosen, evidence in (
            ("wrong method","Other",variants,True),
            ("swapped modes","Check",flipped,True),
            ("no evidence","Check",variants,False),
        ):
            with self.subTest(name), self.assertRaisesRegex(ValueError,"captured recipe"):
                retire(method,chosen,evidence)
        with self.subTest("removed variant"), self.assertRaisesRegex(ValueError,"Incomplete argument domain"):
            retire("Check",variants[:-1])
        # A later removal cannot retire the source that was actually applied.
        with self.subTest("removed after apply"), self.assertRaises(ValueError):
            compiler_timeline(source,registry,catalogue,{**retiring,"variants":retiring["variants"][:-1]},retire=True)

    def test_retirement_candidate_uses_original_capture_binding(self):
        with TemporaryDirectory() as temp:
            original = Path(temp) / "original"
            original.mkdir()
            key = "SUITE.A"
            catalogue = {key: ["cut"]}
            read_original = Mock(return_value=[
                (key, {}, ("cut",), original / key, original / key / "evidence", False)])
            scenario = SimpleNamespace(
                require_case_directory=Mock(),
                situation_catalogue=lambda: catalogue,
                qualification_rows=read_original)

            with patch.dict("sys.modules", scenario=scenario):
                self.assertEqual(convert_preparation.captured_recipes(original, [key]), {key: ("cut",)})
                read_original.assert_called_once_with(original, [key], catalogue)
                scenario.require_case_directory.assert_called_once_with(original)

                # An untrusted restored receipt cannot supply missing original proof.
                state = original / "qualification-state.json"
                state.write_text(json.dumps({"format": 9, "identity": "0" * 64,
                                            "cases": {key: {"ordinary": 0, "proof": 0}}}))
                read_original.side_effect = ValueError("Original and retired preparation bytes differ")
                with self.assertRaisesRegex(ValueError, "preparation bytes differ"):
                    convert_preparation.captured_recipes(original, [key])
                read_original.side_effect = None
                read_original.return_value = [
                    (key, {}, ("cut",), original / key, original / key / "evidence", True)]
                with self.assertRaisesRegex(ValueError, "complete original capture"):
                    convert_preparation.captured_recipes(original, [key])
                with self.assertRaisesRegex(ValueError, "absolute original capture root"):
                    convert_preparation.captured_recipes(Path("original"), [key])

    def test_full_retirement_requires_exact_complete_domain_anchor(self):
        source, registry, catalogue = compiler_timeline(self.source,self.registry,self.catalogue,self.plan)
        with self.assertRaises(ValueError):
            compiler_timeline(source.replace("Check(0,false)","Check(0,true)"),registry,catalogue,self.plan,retire=True)


if __name__ == "__main__":
    unittest.main()
