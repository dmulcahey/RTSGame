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
            "boundary":"Before original assertion", "completeVariants":True, "startGameplay":True,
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

    def test_timing_choice_survives_authoring_and_retirement(self):
        plan = dict(self.plan, startGameplay=False)
        source, registry, catalogue = compiler_timeline(self.source, self.registry, self.catalogue, plan)
        self.assertIn('LoadTimeline<CheckOutputs>(prepared, startGameplay:false)', source)
        self.assertTrue(source.endswith(self.suffix))
        retired, _, _ = compiler_timeline(source, registry, catalogue, plan, retire=True)
        self.assertIn('LoadTimeline<CheckOutputs>(__preparedRecipe, startGameplay:false)', retired)
        self.assertTrue(retired.endswith(self.suffix))

        legacy = dict(plan)
        del legacy["startGameplay"]
        for malformed in (legacy, dict(plan, startGameplay=None), dict(plan, startGameplay=0),
                          dict(plan, startGameplay="false")):
            with self.subTest(start=malformed.get("startGameplay")), \
                    self.assertRaisesRegex(ValueError, "compiler gameplay timing choice"):
                compiler_timeline(self.source, self.registry, self.catalogue, malformed)

        from convert_inherited_preparation import transform
        header = "        private static void Check(Duel d, int seat)\n        {\n"
        prefix = header + "            int actor=Own(d,seat);\n"
        caller = "        private static void Cases() { foreach (int seat in new[]{0,1}) Check(OpenBoard(),seat); }\n"
        anchor = "Check(OpenBoard(),seat)"
        variants = [dict(row, args=[str(seat)], openingArgument="OpenBoard()",
                         callSite=dict(anchor=anchor, anchorSha256=hashlib.sha256(anchor.encode()).hexdigest(),
                                       arguments=[dict(expression="OpenBoard()"), dict(expression="seat", symbol="int seat")],
                                       loops=[dict(variable="seat")]))
                    for seat, row in enumerate(plan["variants"])]
        inherited = dict(plan, exactOriginal=prefix, exactHeader=header,
                         prefixSha256=hashlib.sha256(prefix.encode()).hexdigest(),
                         parameters=[dict(name="d", type="Duel"), dict(name="seat", type="int")],
                         variants=variants)
        suffix = "            Require(actor>0);\n        }\n"
        source, registry, catalogue = transform(caller+prefix+suffix, self.registry, self.catalogue, inherited)
        self.assertIn('original:() => AuthorCheck(originalGame(),seat), startGameplay:false)', source)
        retired, _, _ = transform(source, registry, catalogue, inherited, retire=True)
        self.assertIn('LoadTimeline<CheckOutputs>(__preparedRecipe, startGameplay:false)', retired)
        self.assertTrue(retired.endswith(suffix))

        bound = {**inherited,
                 "outputs":[*inherited["outputs"], {"name":"Seat","type":"int","expression":"seat"}],
                 "bindings":[*inherited["bindings"], {"local":"seat","expression":"values.Seat"}]}
        with_identity, registered, cases = transform(caller+prefix+suffix, self.registry, self.catalogue, bound)
        guard = 'if (seat!=values.Seat) throw new System.IO.InvalidDataException("Changed saved preparation arguments.");'
        self.assertIn(guard, with_identity)
        self.assertNotIn("seat=values.Seat", with_identity)
        retired, _, _ = transform(with_identity, registered, cases, bound, retire=True)
        self.assertIn(guard, retired)
        self.assertTrue(retired.endswith(suffix))
        malformed = {**bound, "bindings":[*inherited["bindings"],
                     {"local":"seat","expression":"new { Seat=values.Seat }"}]}
        with self.assertRaisesRegex(ValueError, "identity requires a direct captured field"):
            transform(caller+prefix+suffix, self.registry, self.catalogue, malformed)

    def test_inherited_inline_civic_validation_stays_eager(self):
        from convert_inherited_preparation import transform

        calls, variants = [], []
        for branch in (1, 2):
            eager = f'Field("power-{branch}")'
            opening = f"Start({eager})"
            anchor = f"CivicPower({opening}, seat, {branch})"
            calls.append(anchor + ";")
            site = dict(anchor=anchor, anchorSha256=hashlib.sha256(anchor.encode()).hexdigest(),
                        eagerOpening=eager, loops=[dict(variable="seat")],
                        arguments=[dict(expression=opening), dict(expression="seat", symbol="int seat"),
                                   dict(expression=str(branch), symbol="")])
            variants.extend(dict(args=[str(seat), str(branch)], recipe=f"power-{seat}-{branch}",
                                 cases=["RIDGE_ROLES.DuelChecks.CustodianServices"],
                                 callSite=site, openingArgument=opening) for seat in (0, 1))
        header = "        private static void CivicPower(Duel d, int seat, int branch)\n        {\n"
        prefix = header + "            int actor=Own(d,seat);\n"
        suffix = "            Require(actor>0 && branch>0);\n        }\n"
        original = "\n".join(calls) + "\n" + prefix + suffix
        plan = dict(self.plan, method="CivicPower", exactOriginal=prefix, exactHeader=header,
                    prefixSha256=hashlib.sha256(prefix.encode()).hexdigest(),
                    parameters=[dict(name="d", type="Duel"), dict(name="seat", type="int"),
                                dict(name="branch", type="int")], variants=variants)

        prepared, registry, catalogue = transform(original, self.registry, self.catalogue, plan)
        retired, _, _ = transform(prepared, registry, catalogue, plan, retire=True)
        recovered, _, _ = transform(prepared, registry, catalogue, {**plan, "qualified":[]}, retire=True)
        self.assertEqual(original, recovered)
        for branch in (1, 2):
            eager = f'Field("power-{branch}")'
            self.assertEqual(prepared.count(eager), 1)
            self.assertEqual(retired.count(eager), 1)
            self.assertIn(f'var __preparedOpening = {eager}; CivicPower(() => Start(__preparedOpening), seat, {branch});', prepared)
            self.assertIn(f'_ = {eager}; CivicPower(seat, {branch});', retired)
        self.assertTrue(prepared.endswith(suffix))
        self.assertTrue(retired.endswith(suffix))

        wrong = [*variants]
        wrong[0] = {**wrong[0], "callSite":{**wrong[0]["callSite"], "eagerOpening":'Field("other")'}}
        with self.assertRaisesRegex(ValueError, "Changed eager inherited opening argument"):
            transform(original, self.registry, self.catalogue, {**plan, "variants":wrong})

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

    def test_inherited_cut_requires_the_complete_current_compilation(self):
        from convert_inherited_preparation import verify_source_authority

        with TemporaryDirectory() as directory:
            root = Path(directory).resolve()
            files = ["Crossing/Tests/Caller.cs", "Crossing/Core/World.cs", "Crossing/Tests/CheckSources.props",
                     "Crossing/Tools/preparation_operations.json"]
            hashes = {}
            for name in files:
                path = root / name
                path.parent.mkdir(exist_ok=True, parents=True)
                path.write_text(name)
                hashes[name] = hashlib.sha256(path.read_bytes()).hexdigest()
            facts = {"sourceAuthority": {"patterns": ["Crossing/Tests/*.cs", files[1]],
                                        "sources": {name: hashes[name] for name in files[:2]},
                                        "configuration": {name: hashes[name] for name in files[2:]}}}
            verify_source_authority(facts, root)
            for name in files:
                (root / name).write_text("changed")
                with self.assertRaisesRegex(ValueError, "Changed inherited compiler input"):
                    verify_source_authority(facts, root)
                (root / name).write_text(name)
            (root / "Crossing/Tests/Additional.cs").touch()
            with self.assertRaisesRegex(ValueError, "input set"):
                verify_source_authority(facts, root)

    def test_requests_derive_plans_from_full_facts_and_reviewed_owners(self):
        header = "        private static void Build()\n        {\n"
        prefix = header + "            var d=OpenBoard();\n            int actor=Own(d,0);\n"
        original = prefix + "            Require(actor>0);\n        }\n"
        sha = lambda text: hashlib.sha256(text.encode()).hexdigest()
        candidate = {"path":"Crossing/Tests/Cases.cs","method":"Build","declaringType":"Crossing.DuelChecks",
                     "game":"d","inherited":False,"startGameplay":True,"parameters":[],"invalid":[],"header":header,"prefix":prefix,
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
                     "inherited":False,"startGameplay":True,"invalid":[],"qualification":"typed-liveout-candidate","callers":[call],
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

    def test_retirement_recovers_all_generated_wrappers_before_checking_source(self):
        path = "Crossing/Tests/Cases.cs"
        registry_path = "Crossing/Tests/ScenarioSaved.cs"
        catalogue_path = "Crossing/Tests/Fixtures/Situations/catalogue.json"
        second = {**self.plan, "method": "Visit",
                  "exactHeader": self.plan["exactHeader"].replace("Check(", "Visit("),
                  "exactOriginal": self.plan["exactOriginal"].replace("Check(", "Visit("),
                  "variants": [{**row, "recipe": "other-" + row["recipe"]} for row in self.plan["variants"]]}
        second["prefixSha256"] = hashlib.sha256(second["exactOriginal"].encode()).hexdigest()
        independent = self.source + second["exactOriginal"] + self.suffix
        expected = hashlib.sha256(independent.encode()).hexdigest()
        plans = [{**plan, "source": "Cases.cs", "sourceSha256": expected, "retireGenericTimeline": True}
                 for plan in (self.plan, second)]
        generated, registry, catalogue = independent, self.registry, self.catalogue
        for plan in plans:
            generated, registry, catalogue = compiler_timeline(generated, registry, catalogue, plan)
        original_reads = {path: generated, registry_path: registry, catalogue_path: json.dumps(catalogue)}
        proof = ({path: expected}, path, "Check(0,false)", "SUITE.Cases")

        def verify(files=original_reads, requested=plans):
            with patch.object(convert_preparation, "compiler_source", side_effect=files.__getitem__):
                convert_preparation.verify_retirement_sources(requested, [proof])

        verify()
        with self.assertRaisesRegex(ValueError, "Changed compiler aggregate source"):
            verify({**original_reads, path: generated.replace("Require(actor>0", "Require(actor>1", 1)})
        with self.assertRaisesRegex(ValueError, "Changed compiler aggregate source"):
            verify({**original_reads, path: generated.replace("Check(0,false)", "Check(1,false)", 1)})
        with self.assertRaisesRegex(ValueError, "Changed compiler aggregate source"):
            verify(requested=plans[:1])
        with self.assertRaises(ValueError):
            verify({**original_reads, path: generated.replace("LoadTimeline<CheckOutputs>", "LoadTimeline<VisitOutputs>", 1)})

    def test_full_retirement_requires_exact_complete_domain_anchor(self):
        source, registry, catalogue = compiler_timeline(self.source,self.registry,self.catalogue,self.plan)
        with self.assertRaises(ValueError):
            compiler_timeline(source.replace("Check(0,false)","Check(0,true)"),registry,catalogue,self.plan,retire=True)


class CompilerPartitionCases(unittest.TestCase):
    """Stable .Original.<hash> selectors registered by compiler partitions.

    Identities come from checkout_checks; routes follow the production shape:
    the nested Focus root has a managed alias and a genuine Focus aggregate,
    while a whole owner such as LandmarkChecks runs only its child jobs."""
    NESTED = "case:public/RIDGE_SCENARIOS/DuelChecks.RidgeFocus"
    WHOLE = "case:public/RIDGE_ROLES/DuelChecks.LandmarkChecks"
    # Roslyn reports the for statement with its trailing trivia.
    LOOP = "for (int seat=0;seat<2;seat++)\n            "

    @staticmethod
    def grouped(provider):
        return ("DuelChecks.RidgeFocus",) if provider in ("RIDGE_SCENARIOS", "RIDGE_MANAGED") else ()

    def candidate(self, method="Check", parameters=(("int", "seat"),), loop=LOOP):
        header = (f"        private static void {method}(" + ", ".join(f"{t} {n}" for t, n in parameters) +
                  ")\n        {\n")
        prefix = header + "            var d=OpenBoard();\n            int actor=Own(d,0);\n"
        call = {"path":"Crossing/Tests/Cases.cs","anchor":f"{method}(seat)",
                "arguments":[{"expression":n,"constant":False} for _, n in parameters],"forLoops":[loop],"loops":[]}
        return {"path":"Crossing/Tests/Cases.cs","method":method,"declaringType":"Crossing.DuelChecks","game":"d",
                "inherited":False,"startGameplay":True,"invalid":[],"qualification":"typed-liveout-candidate","callers":[call],
                "parameters":[{"type":t,"name":n} for t, n in parameters],"header":header,"prefix":prefix,
                "outputs":[{"type":"int","name":"Actor","expression":"actor"}],
                "bindings":[{"local":"actor","expression":"values.Actor"}],
                "prefixSha256":hashlib.sha256(prefix.encode()).hexdigest(),"sourceSha256":"0"*64}

    def layout(self, root, method="Check", tails=("seat-0", "seat-1")):
        from checkout_checks import compiler_partition_parent, compiler_partition_suffix
        provider, owner = root.split("/")[1], root.rpartition("/")[2]
        family = ["FieldDecisions"] if root == self.NESTED else []
        partitions, reviewed = [], []
        for tail in tails:
            name = "/".join([*family, method, *([tail] if tail else [])])
            suffix = compiler_partition_suffix(root, name)
            partitions.append([root, name, suffix, compiler_partition_parent(root, name)])
            reviewed.append([root, name, provider + "." + suffix])
        routes = [[root, provider, owner, "x.cs", "ordinary", None],
                  ["case:public/OTHER/DuelChecks.Else", "OTHER", "DuelChecks.Else", "x.cs", "ordinary", None]]
        if family:
            routes += [["case:public/RIDGE_MANAGED/DuelChecks.RidgeFocus", "RIDGE_MANAGED", owner, "x.cs", "ordinary", root],
                       ["case:public/RIDGE_FOCUS/DuelChecks.RidgeFocus", "RIDGE_FOCUS", owner, "x.cs", "ordinary", root]]
        inventory = {"reviewedGameplayDue":{"childSelectors":reviewed,"compilerPartitions":partitions},
                     "managedProbeChildren":{owner:[p[2] for p in partitions]},"managedRoutes":routes}
        return inventory, [key for _, _, key in reviewed]

    def derive(self, inventory, selectors, args=(["0"], ["1"]), method="DuelChecks.Check", candidate=None):
        variants = [{"selector":s,"recipe":f"part-{n}","args":a} for n, (s, a) in enumerate(zip(selectors, args))]
        facts = {"schema":1,"compilerErrors":0,"candidates":[candidate or self.candidate()]}
        request = {"method":method,"boundary":"Before the check","assertionTrace":False,"variants":variants}
        plan, = convert_preparation.compiler_plans(facts, inventory, [request], self.grouped)
        return plan

    def test_nested_and_whole_owner_seat_partitions(self):
        nested, keys = self.layout(self.NESTED)
        self.assertTrue(all(".DuelChecks.FieldDecisions.Original." in key for key in keys))
        plan = self.derive(nested, keys)
        # The root's own provider, the managed alias and the genuine Focus aggregate.
        self.assertEqual([v["cases"] for v in plan["variants"]],
                         [[k, "RIDGE_MANAGED." + k.partition(".")[2], "RIDGE_FOCUS.DuelChecks.RidgeFocus"] for k in keys])
        self.assertEqual(plan["callerAnchors"], ["Check(seat)"])
        # Every in-range value of the one proved loop is a registered, requested partition.
        self.assertIs(plan["completeVariants"], True)

        whole, keys = self.layout(self.WHOLE)
        self.assertTrue(all(key.startswith("RIDGE_ROLES.DuelChecks.LandmarkChecks.Original.") for key in keys))
        plan = self.derive(whole, keys)
        # The whole owner compiles only child jobs, never an aggregate case.
        self.assertEqual([v["cases"] for v in plan["variants"]], [[k] for k in keys])
        candidate = self.candidate()
        source, _, catalogue = compiler_timeline(candidate["prefix"] + "            Require(actor>0);\n        }\n",
                                                 "                return recipes;\n", {"version":1,"cases":{}}, plan)
        self.assertIn('0 => "part-0"', source)
        self.assertEqual(catalogue["cases"], {keys[0]: ["part-0"], keys[1]: ["part-1"]})
        # Without its registered partition the whole owner is still refused.
        unregistered = {**whole, "reviewedGameplayDue":{**whole["reviewedGameplayDue"], "compilerPartitions":[]}}
        with self.assertRaises(ValueError):
            self.derive(unregistered, keys)

    def test_complete_partition_retirement(self):
        whole, keys = self.layout(self.WHOLE)
        request = {"method":"DuelChecks.Check","boundary":"Before the check","assertionTrace":False,
                   "variants":[{"selector":k,"recipe":f"part-{n}","args":[str(n)]} for n, k in enumerate(keys)]}
        facts = {"schema":1,"compilerErrors":0,"candidates":[self.candidate()]}
        captured = lambda selectors: {k: (f"part-{keys.index(k)}",) for k in selectors}
        plan, = convert_preparation.compiler_plans(facts, whole, [{**request, "retire":True}], self.grouped, captured)
        self.assertIs(plan["completeVariants"], True)
        self.assertTrue(plan["retireGenericTimeline"])
        caller = "        private static void Cases()\n        {\n            " + self.LOOP + "Check(seat);\n        }\n"
        original = caller + self.candidate()["prefix"] + "            Require(actor>0);\n        }\n"
        registry = "                return recipes;\n"
        source, registry, catalogue = compiler_timeline(original, registry, {"version":1,"cases":{}}, plan)
        self.assertIn(": AuthorCheck(seat);", source)
        retired, changed, same = compiler_timeline(source, registry, catalogue, plan, retire=True)
        self.assertNotIn("AuthorCheck", retired + changed)
        self.assertIn('_ => throw new ArgumentOutOfRangeException("prepared variant")', retired)
        self.assertTrue(retired.endswith("            Require(actor>0);\n        }\n"))
        self.assertEqual(same, catalogue)
        # A qualified subset keeps the author for the live unqualified seat.
        partial, _, _ = compiler_timeline(source, registry, catalogue, {**plan, "qualified":["part-0"]}, retire=True)
        self.assertIn(": AuthorCheck(seat);", partial)
        # A changed or duplicated real caller refuses complete retirement.
        for label, edited in (("changed caller", source.replace("            Check(seat);", "            Check(1-seat);")),
                              ("second caller", source.replace("            Check(seat);",
                                                               "            Check(seat);\n            Check(seat);"))):
            with self.subTest(label), self.assertRaisesRegex(ValueError, "caller-domain"):
                compiler_timeline(edited, registry, catalogue, plan, retire=True)
        # Retirement still needs each selector's own captured recipe.
        swapped = lambda selectors: {k: (f"part-{1 - keys.index(k)}",) for k in selectors}
        for label, evidence in (("swapped capture", swapped), ("no capture", None)):
            with self.subTest(label), self.assertRaisesRegex(ValueError, "captured recipe"):
                convert_preparation.compiler_plans(facts, whole, [{**request, "retire":True}], self.grouped, evidence)
        # Omitted, extra or reloop-changed variants never reach a complete plan.
        extra = {**request, "variants":[*request["variants"], {"selector":keys[0] + "x","recipe":"part-2","args":["2"]}]}
        for label, changed_request, changed_facts in (
                ("omitted seat", {**request, "variants":request["variants"][1:]}, facts),
                ("extra seat", extra, facts),
                ("changed loop", request, {**facts, "candidates":[self.candidate(loop="for (int seat=1;seat<2;seat++)")]}),
                ("second call site", request, {**facts, "candidates":[{**self.candidate(),
                    "callers":[*self.candidate()["callers"]] * 2}]})):
            with self.subTest(label), self.assertRaises(ValueError):
                convert_preparation.compiler_plans(changed_facts, whole, [{**changed_request, "retire":True}],
                                                   self.grouped, captured)

    def test_parameterless_partition_leaf(self):
        inventory, keys = self.layout(self.NESTED, "Build", (None,))
        build = self.candidate("Build", ())
        plan = self.derive(inventory, keys, ([],), "DuelChecks.Build", build)
        self.assertIs(plan["completeVariants"], True)
        self.assertEqual(plan["variants"][0]["cases"][0], keys[0])
        seated, seated_keys = self.layout(self.NESTED, "Build", ("seat-0",))
        with self.assertRaises(ValueError):
            self.derive(seated, seated_keys, ([],), "DuelChecks.Build", build)

    def test_opening_factory_selects_one_declaration_frontier(self):
        inventory, keys = self.layout(self.NESTED)
        base = {**self.candidate(), "line":10, "cutLine":12}
        prefix = base["header"] + "            var d=OpenBoard();\n"
        factory = {**base, "factoryCut":True, "prefix":prefix, "outputs":[], "bindings":[],
                   "prefixSha256":hashlib.sha256(prefix.encode()).hexdigest()}
        fixture = {**base, "factoryCut":False, "cutLine":13}
        unsupported = {**fixture, "cutLine":15, "invalid":["v:DuelView"], "qualification":"unsupported-liveouts"}

        def derive(*candidates):
            facts = {"schema":1,"compilerErrors":0,"candidates":list(candidates)}
            request = {"method":"DuelChecks.Check","boundary":"After the opening factory",
                       "variants":[{"selector":k,"recipe":f"part-{n}","args":[str(n)]} for n, k in enumerate(keys)]}
            plan, = convert_preparation.compiler_plans(facts, inventory, [request], self.grouped)
            return plan

        for rows in ((factory, fixture, unsupported), (unsupported, fixture, factory)):
            self.assertEqual(derive(*rows)["exactOriginal"], prefix)
        # A sole later frontier keeps its existing meaning.
        self.assertEqual(derive(fixture)["exactOriginal"], base["prefix"])
        overload = {**fixture, "line":90, "header":base["header"].replace("int seat", "bool mode")}
        for label, rows in (
                ("no factory frontier", (fixture, unsupported)),
                ("repeated factory frontier", (factory, factory)),
                ("unsupported factory frontier", ({**factory, "invalid":["v:DuelView"]}, fixture)),
                ("unproved factory mark", ({**factory, "factoryCut":"true"}, fixture)),
                ("overload", (factory, overload)),
                ("other declaration", (factory, {**fixture, "path":"Crossing/Tests/Other.cs"}))):
            with self.subTest(label), self.assertRaises(ValueError):
                derive(*rows)

    def test_aggregate_case_binds_its_complete_looped_call(self):
        from scenario import grouped_probes as partition
        project = Path(convert_preparation.__file__).resolve().parent.parent
        inventory = json.loads((project/"Tools/checkout_inventory.json").read_text())
        # A synthetic leaf called by a real undivided aggregate that two roots run.
        key = "RIDGE_SCENARIOS.DuelChecks.DetectorService"
        leaf = self.candidate("Arm", (("int", "seat"), ("bool", "fog")))
        call = {**leaf["callers"][0], "owner":"DetectorService", "ownerSha256":"a"*64, "anchor":"Arm(seat,fog)",
                # The compiler's for text stops at the nested foreach's array brace.
                "forLoops":["for (int seat=0;seat<2;seat++)\n            foreach (bool fog in new[]"],
                "loops":[{"variable":"fog","domain":"new[]{false,true}"}]}
        owner = {"name":"DetectorService", "declaringType":"Crossing.DuelChecks", "path":leaf["path"],
                 "parameters":[], "anchorSha256":"a"*64}
        variants = [{"selector":key,"recipe":f"arm-{seat}-{fog}","args":[seat,fog]}
                    for seat in ("0","1") for fog in ("false","true")]
        names = tuple(v["recipe"] for v in variants)

        def derive(chosen=variants, call=call, callers=None, methods=(owner,), rows=inventory, captured=names, **request):
            facts = {"schema":1,"compilerErrors":0,"methods":list(methods),
                     "candidates":[{**leaf,"callers":[call] if callers is None else callers}]}
            plan, = convert_preparation.compiler_plans(
                facts, rows, [{"method":"DuelChecks.Arm","boundary":"After the opening","variants":chosen,**request}],
                partition, lambda keys: {k: captured for k in keys})
            return plan

        plan = derive()
        self.assertIs(plan["completeVariants"], True)
        self.assertEqual(plan["callerAnchors"], ["Arm(seat,fog)"])
        for variant in plan["variants"]:
            self.assertEqual(set(variant["cases"]), {
                key, "RIDGE_MANAGED.DuelChecks.DetectorService", "RIDGE_FOCUS.DuelChecks.RidgeFocus",
                "TACTICS.DuelChecks.DetectorService", "DUEL_MANAGED.DetectorService"})
        caller = "        private static void DetectorService()\n        {\n            " + call["forLoops"][0] + \
            "{false,true})\n                Arm(seat,fog);\n        }\n\n"
        suffix = "            Require(actor>0 && fog);\n        }\n"
        source, registry, catalogue = compiler_timeline(
            caller + leaf["prefix"] + suffix, "                return recipes;\n", {"version":1,"cases":{}}, plan)
        self.assertEqual(catalogue["cases"][key], list(names))
        # Retirement needs the exact set of recipes that the one case captured.
        retiring = derive(retire=True, captured=names[::-1])
        retired, changed, _ = compiler_timeline(source, registry, catalogue, retiring, retire=True)
        self.assertTrue(retired.startswith(caller) and retired.endswith(suffix))
        self.assertNotIn("AuthorArm", retired + changed)
        for captured in (names[:-1], (*names, "other"), (*names[:-1], "other"), ()):
            with self.subTest(captured=captured), self.assertRaisesRegex(ValueError, "captured recipe"):
                derive(retire=True, captured=captured)

        # Arguments, never request order, choose each independent arm's recipe.
        arms = lambda plan: {tuple(v["args"]): v["recipe"] for v in plan["variants"]}
        self.assertEqual(arms(derive(variants[::-1])), arms(plan))
        # A dimension beyond three digits is complete when every value is requested.
        many = [{"selector":key,"recipe":f"arm-{n}-{fog}","args":[str(n),fog]} for n in range(1001) for fog in ("false","true")]
        bound = lambda text: {**call,"forLoops":[call["forLoops"][0].replace("seat<2", "seat<" + text)]}
        self.assertEqual(len(derive(many, bound("1001"))["variants"]), 2002)

        seat, fog = call["arguments"]
        nested = lambda text: {**call,"forLoops":["for (int seat=0;seat<2;seat++)\n            " + text]}
        for label, change in {
                "huge bound": dict(call=bound("1000000000")),
                "unconvertible bound": dict(call=bound("9" * 5000)),
                "product beyond variants": dict(call=bound("4")),
                "equal cardinality, other members": dict(call={**bound("4"),"loops":[{"variable":"fog","domain":"new[]{false}"}]}),
                "short arguments": dict(chosen=[*variants[:-1], {**variants[-1],"args":["1"]}]),
                "control after foreach": dict(call=nested("foreach (bool fog in Modes()) if(fog) ")),
                "second nested foreach": dict(call=nested("foreach (bool fog in Modes()) foreach (int n in new[]")),
                "unreported foreach": dict(call=nested("foreach (bool other in new[]")),
                "named arguments": dict(call={**call,"anchor":"Arm(fog:seat,seat:fog)"})}.items():
            with self.subTest(label), patch.object(convert_preparation, "product", side_effect=AssertionError), \
                    self.assertRaisesRegex(ValueError, "aggregate loops|argument domain"):
                derive(**change)

        due =inventory["reviewedGameplayDue"]
        divided = {**inventory, "reviewedGameplayDue":{**due, "childSelectors":[
            *due["childSelectors"], ["case:public/RIDGE_SCENARIOS/DuelChecks.RidgeFocus", "DetectorService/seat-0", key + ".0"]]}}
        second = {**inventory, "managedProbeChildren":{**inventory["managedProbeChildren"],
                                                      "DuelChecks.Elsewhere":["DuelChecks.DetectorService"]}}
        rekey = lambda value: [{**v,"selector":value} for v in variants]
        for label, change in {
                "missing variant": dict(chosen=variants[:-1]),
                "missing seat": dict(chosen=variants[:2]),
                "repeated variant": dict(chosen=[*variants[:-1], variants[0]]),
                "extra seat": dict(chosen=[*variants, {"selector":key,"recipe":"arm-2","args":["2","false"]}]),
                "mixed selectors": dict(chosen=[*variants[:-1], {**variants[-1],"selector":key.replace("SCENARIOS","MANAGED")}]),
                "other aggregate": dict(chosen=rekey("RIDGE_SCENARIOS.DuelChecks.MixedPassage")),
                # Selecting the owner's own suite would omit the focus parent's cases.
                "ungrouped owner": dict(chosen=rekey("TACTICS.DuelChecks.DetectorService")),
                "unknown provider": dict(chosen=rekey("UNKNOWN.DuelChecks.DetectorService")),
                "no caller": dict(callers=[]),
                "second caller": dict(callers=[call, call]),
                "missing method facts": dict(methods=()),
                "changed owner body": dict(methods=({**owner,"anchorSha256":"b"*64},)),
                "parameterized owner": dict(methods=({**owner,"parameters":[{"name":"n","type":"int"}]},)),
                "overloaded owner": dict(methods=(owner, owner)),
                "other owner": dict(call={**call,"owner":"Elsewhere"}),
                "constant argument": dict(call={**call,"arguments":[seat,{"expression":"true","constant":True}]}),
                "swapped arguments": dict(call={**call,"arguments":[fog,seat]}),
                "repeated argument": dict(call={**call,"arguments":[seat,seat]}),
                "computed domain": dict(call={**call,"loops":[{"variable":"fog","domain":"Modes()"}]}),
                "repeated domain value": dict(call={**call,"loops":[{"variable":"fog","domain":"new[]{false,true,true}"}]}),
                "unused outer loop": dict(call={**call,"loops":[*call["loops"],{"variable":"n","domain":"new[]{0,1}"}]}),
                "changed bound": dict(call={**call,"forLoops":["for (int seat=0;seat<=1;seat++)\n            "]}),
                "wider bound": dict(call={**call,"forLoops":["for (int seat=0;seat<3;seat++)\n            "]}),
                "unproved nested text": dict(call={**call,"forLoops":["for (int seat=0;seat<2;seat++)\n if(seat==0) "]}),
                "divided case": dict(rows=divided),
                "second parent": dict(rows=second)}.items():
            with self.subTest(label), self.assertRaises(ValueError):
                derive(**change)

    def test_aggregate_case_shares_one_selector_across_its_methods(self):
        from scenario import grouped_probes as partition
        project = Path(convert_preparation.__file__).resolve().parent.parent
        inventory = json.loads((project/"Tools/checkout_inventory.json").read_text())
        key = "RIDGE_SCENARIOS.DuelChecks.TrainingChecks"
        parent = ("        private static void TrainingChecks()\n        {\n            foreach (int seat in new[]{0,1})\n"
                  "                Arm(seat);\n            Alone();\n            foreach (int seat in new[]{0,1})\n"
                  "                Last(seat);\n        }\n\n")
        suffix = "            Require(actor>0);\n        }\n\n"
        owner = {"name":"TrainingChecks", "declaringType":"Crossing.DuelChecks", "path":"Crossing/Tests/Cases.cs",
                 "parameters":[], "anchorSha256":"a"*64}

        def leaf(method, parameters):
            row = self.candidate(method, parameters)
            looped = [{"variable":"seat","domain":"new[]{0,1}"}] if parameters else []
            return {**row, "callers":[{**row["callers"][0], "owner":"TrainingChecks", "ownerSha256":"a"*64,
                                       "anchor":f"{method}({'seat' if parameters else ''})", "forLoops":[], "loops":looped}]}

        def request(method, *args):
            return {"method":"DuelChecks."+method, "boundary":"After the opening", "variants":[
                {"selector":key, "recipe":"-".join([method.lower(), *a]), "args":list(a)} for a in args]}

        arm, alone, last = leaf("Arm", (("int","seat"),)), leaf("Alone", ()), leaf("Last", (("int","seat"),))
        requests = [request("Arm", ("0",), ("1",)), request("Alone", ()), request("Last", ("0",), ("1",))]
        names = ("arm-0", "arm-1", "alone", "last-0", "last-1")

        def derive(rows=(arm, alone, last), chosen=requests, captured=names, retire=False):
            facts = {"schema":1, "compilerErrors":0, "methods":[owner], "candidates":list(rows)}
            return convert_preparation.compiler_plans(
                facts, inventory, [{**r, "retire":True} for r in chosen] if retire else chosen, partition,
                lambda keys: {k: captured for k in keys})

        original = parent + "".join(row["prefix"] + suffix for row in (arm, alone, last))
        source, registry, catalogue = original, "                return recipes;\n", {"version":1,"cases":{}}
        for plan in derive():
            self.assertIs(plan["completeVariants"], True)
            self.assertIs(plan["startGameplay"], True)
            source, registry, catalogue = compiler_timeline(source, registry, catalogue, plan)
        # One explicitly timed member owns the case's clock. Other converted
        # branches in that same case cannot open an implicit timing scope.
        grouped = derive(rows=(dict(arm, startGameplay=False), alone, last))
        self.assertEqual([plan["startGameplay"] for plan in grouped], [False, False, False])
        # Every owner of the one parent binds every preparation, in request order.
        self.assertEqual(catalogue["cases"], {case: list(names) for case in (
            key, "RIDGE_MANAGED.DuelChecks.TrainingChecks", "RIDGE_FOCUS.DuelChecks.RidgeFocus",
            "DUEL_MANAGED.TrainingChecks")})
        for plan in derive(retire=True, captured=names[::-1]):
            source, registry, catalogue = compiler_timeline(source, registry, catalogue, plan, retire=True)
        self.assertTrue(source.startswith(parent))
        self.assertEqual(source.count(suffix), 3)
        for method in ("Arm", "Alone", "Last"):
            self.assertNotIn("Author" + method, source + registry)
        # Any one method's own recipes never stand for the whole case.
        for captured in (names[:2], names[:-1], (*names, "other"), ("alone",), ()):
            with self.subTest(captured=captured), self.assertRaisesRegex(ValueError, "captured recipe"):
                derive(retire=True, captured=captured)
        with self.subTest("omitted sibling"), self.assertRaisesRegex(ValueError, "captured recipe"):
            derive(chosen=requests[::2], retire=True)

        call, = alone["callers"]
        direct = lambda **change: dict(rows=(arm, {**alone, "callers":[{**call, **change}]}, last))
        twice = {**requests[1], "variants":requests[1]["variants"] * 2}
        mixed = {**requests[0], "variants":[requests[0]["variants"][0], {
            **requests[0]["variants"][1], "selector":key.replace("SCENARIOS", "MANAGED")}]}
        for label, change in {
                "direct call alone": dict(chosen=requests[1:2]),
                "direct call in a loop": direct(loops=[{"variable":"seat","domain":"new[]{0,1}"}]),
                "direct call in a for loop": direct(forLoops=["for (int n=0;n<1;n++)\n            "]),
                "other owner": direct(owner="Elsewhere"),
                "changed owner": direct(ownerSha256="b"*64),
                "second call": dict(rows=(arm, {**alone, "callers":[call, call]}, last)),
                "no call": dict(rows=(arm, {**alone, "callers":[]}, last)),
                "repeated direct variant": dict(chosen=[requests[0], twice, requests[2]]),
                "arguments for a direct call": dict(chosen=[requests[0], request("Alone", ("0",)), requests[2]]),
                "split loop": dict(chosen=[request("Arm", ("0",)), request("Arm", ("1",)), *requests[1:]]),
                "mixed selectors": dict(chosen=[mixed, *requests[1:]])}.items():
            with self.subTest(label), self.assertRaises(ValueError):
                derive(**change)

    def test_registered_case_binds_its_own_parameterless_method(self):
        from scenario import grouped_probes as partition
        project = Path(convert_preparation.__file__).resolve().parent.parent
        inventory = json.loads((project/"Tools/checkout_inventory.json").read_text())
        parent = "DuelChecks.RidgeFocus"
        due, children, routes = (inventory[k] for k in ("reviewedGameplayDue", "managedProbeChildren", "managedRoutes"))

        def node(name, line=1):
            return {"id":name, "name":name, "declaringType":"Crossing.DuelChecks", "line":line,
                    "path":"Crossing/Tests/" + ("RidgeChecks.cs" if name in ("RidgeFocus", "Probes") else "Cases.cs")}

        def edge(source, target, kind="invocation"):
            return {"from":source, "to":target, "kind":kind, "line":5}

        # Discovery's typed mentions of the method, wherever they are written.
        def mention(use="yield", line=5, path="Crossing/Tests/RidgeChecks.cs"):
            return {"path":path, "line":line, "use":use}

        def derive(method="MagazineChecks", key=None, rows=inventory, nodes=None, edges=None, count=1,
                   args=(), captured=("opening",), retire=False, **change):
            row = {**self.candidate(method, ()), "callers":[], "line":7, "references":[mention()], **change}
            # The parent calls an iterator that yields the method group.
            facts = {"schema":1, "compilerErrors":0, "candidates":[row],
                     "graphNodes":[node("RidgeFocus"), node("Probes"), node("Elsewhere"), node(method, 7)]
                     if nodes is None else nodes,
                     "graphEdges":[edge("RidgeFocus", "Probes"), edge("Probes", method, "method-group-reference")]
                     if edges is None else edges}
            variant = {"selector":key or "RIDGE_SCENARIOS.DuelChecks." + method, "recipe":"opening", "args":list(args)}
            plan, = convert_preparation.compiler_plans(facts, rows, [{
                "method":"DuelChecks." + method, "boundary":"After the opening", "variants":[variant] * count,
                "retire":retire}], partition, lambda keys: {k: captured for k in keys})
            return plan

        suffix = "            Require(actor>0);\n        }\n"
        for method in ("MagazineChecks", "ShelterChecks"):
            with self.subTest(method):
                plan = derive(method)
                variant, = plan["variants"]
                self.assertEqual((variant["originalRoot"], variant["originalPredicate"]),
                                 (self.NESTED, "DuelChecks." + method))
                cases = {"RIDGE_SCENARIOS.DuelChecks." + method, "RIDGE_MANAGED.DuelChecks." + method,
                         "RIDGE_FOCUS.DuelChecks.RidgeFocus", "DUEL_MANAGED." + method}
                self.assertEqual(set(variant["cases"]), cases)
                self.assertIs(plan["completeVariants"], True)
                source, registry, catalogue = compiler_timeline(
                    plan["exactOriginal"] + suffix, "                return recipes;\n", {"version":1,"cases":{}}, plan)
                self.assertEqual(catalogue["cases"], {case: ["opening"] for case in cases})
                retired, changed, same = compiler_timeline(source, registry, catalogue, derive(method, retire=True), retire=True)
                self.assertTrue(retired.endswith(suffix))
                self.assertNotIn("Author" + method, retired + changed)
                self.assertEqual(same, catalogue)
        for captured in ((), ("other",), ("opening", "other"), ("opening", "opening")):
            with self.subTest(captured=captured), self.assertRaisesRegex(ValueError, "captured recipe"):
                derive(retire=True, captured=captured)

        leaf, call = "DuelChecks.MagazineChecks", self.candidate()["callers"][0]
        key = "RIDGE_SCENARIOS." + leaf
        nodes = [node("RidgeFocus"), node("Probes"), node("MagazineChecks", 7)]
        calls, yields = edge("RidgeFocus", "Probes"), edge("Probes", "MagazineChecks", "method-group-reference")
        registered = lambda **change: {**inventory, "managedProbeChildren":{**children, **change}}
        reviewed = lambda *added: {**inventory, "reviewedGameplayDue":{
            **due, "childSelectors":[*due["childSelectors"], *added]}}
        routed = lambda rows: {**inventory, "managedRoutes":rows}
        for label, message, change in (
                ("other registered case", "one reviewed predicate", dict(key="RIDGE_SCENARIOS.DuelChecks.ShelterChecks")),
                ("unregistered case", "one reviewed predicate", dict(key="RIDGE_SCENARIOS.DuelChecks.Unknown")),
                ("child of the case", "one reviewed predicate", dict(key=key + ".0")),
                ("other declaring type", "compiler candidate", dict(declaringType="Crossing.OtherChecks")),
                ("unknown provider", "undivided aggregate", dict(key="UNKNOWN." + leaf)),
                ("ungrouped provider", "undivided aggregate", dict(key="RIDGE_FOCUS." + leaf)),
                ("missing registration", "registered compiler case",
                 dict(rows=registered(**{parent:[c for c in children[parent] if c != leaf]}))),
                ("repeated registration", "registered compiler case", dict(rows=registered(**{parent:[*children[parent], leaf]}))),
                ("second parent", "registered compiler case", dict(rows=registered(**{"DuelChecks.Elsewhere":[leaf]}))),
                ("divided case", "undivided aggregate", dict(rows=reviewed([self.NESTED, "MagazineChecks/seat-0", key + ".0"]))),
                ("repeated review", "one reviewed predicate", dict(rows=reviewed(*[[self.NESTED, leaf, key]] * 2))),
                ("substituted review", "Selector does not run", dict(rows=reviewed([self.NESTED, "DuelChecks.Other", key]))),
                ("missing route", "undivided aggregate", dict(rows=routed([r for r in routes if r[0] != self.NESTED]))),
                ("repeated route", "undivided aggregate",
                 dict(rows=routed([*routes, *(r for r in routes if r[0] == self.NESTED)]))),
                ("call site", "registered compiler case", dict(callers=[call])),
                ("missing call facts", "registered compiler case", dict(callers=None)),
                ("moved declaration", "registered compiler case", dict(line=8)),
                ("missing graph", "registered compiler case", dict(nodes=[], edges=[])),
                ("overload", "registered compiler case", dict(nodes=[*nodes, {**nodes[2], "id":"other", "line":90}])),
                ("repeated identity", "Repeated compiler method identity", dict(nodes=[*nodes, nodes[2]])),
                ("missing parent", "registered compiler case", dict(nodes=nodes[1:], edges=[yields])),
                ("missing edge owner", "Missing compiler call owner", dict(nodes=nodes[1:])),
                ("never referenced", "parent does not run", dict(edges=[calls])),
                ("referenced twice", "parent does not run", dict(edges=[calls, yields, yields])),
                ("referenced elsewhere too", "parent does not run",
                 dict(edges=[calls, yields, edge("Elsewhere", "MagazineChecks", "method-group-reference")])),
                ("referenced only elsewhere", "parent does not run",
                 dict(edges=[calls, edge("Elsewhere", "MagazineChecks", "method-group-reference")])),
                ("iterator never called", "parent does not run", dict(edges=[yields])),
                # The method graph is valid in each of these. Only the typed mentions differ.
                ("field alias", "another possible dispatch", dict(references=[mention(), mention("escape", 90)])),
                ("field lambda", "another possible dispatch", dict(references=[mention(), mention("invocation", 90)])),
                ("field family", "another possible dispatch", dict(references=[mention(), mention("family", 90)])),
                ("unresolved mention", "another possible dispatch", dict(references=[mention(), mention("unresolved", 90)])),
                ("second yield", "another possible dispatch", dict(references=[mention(), mention()])),
                ("escape in the parent", "another possible dispatch", dict(references=[mention("escape")])),
                ("yield on another line", "another possible dispatch", dict(references=[mention(line=6)])),
                ("yield in another file", "another possible dispatch", dict(references=[mention(path="Crossing/Tests/Other.cs")])),
                ("no mentions", "another possible dispatch", dict(references=[])),
                ("missing mention facts", "another possible dispatch", dict(references=None)),
                ("parent registered elsewhere", "registered compiler case", dict(rows=routed(
                    [[*r[:3], "Crossing/Tests/Other.cs", *r[4:]] if r[2] == parent else r for r in routes]))),
                ("repeated alias route", "owning case", dict(rows=routed(
                    [*routes, *(r for r in routes if r[1:3] == ["RIDGE_FOCUS", parent])]))),
                ("repeated variant", "aggregate|Repeated selector", dict(count=2)),
                ("argument", "Unsupported literal arguments", dict(args=("0",)))):
            with self.subTest(label), self.assertRaisesRegex(ValueError, message):
                derive(**change)
        with self.subTest("parameterized method"), self.assertRaises(ValueError):
            derive(parameters=[{"type":"int","name":"seat"}], args=("0",))

    def test_compiler_graph_never_rescans_edges_per_method(self):
        class Edges(list):
            passes = 0

            def __iter__(self):
                self.passes += 1
                return super().__iter__()

        # A call chain with a cycle and a fan-out back to its start.
        edges = Edges({"from":f"n{n}", "to":f"n{target}", "kind":"invocation"}
                      for n in range(500) for target in (n + 1, 0))
        edges.append({"from":"n500", "to":"leaf", "kind":"method-group-reference"})
        graph = convert_preparation.compiler_graph({"schema":1, "compilerErrors":0, "graphEdges":edges, "graphNodes":[
            {"id":f"n{n}", "name":f"n{n}", "declaringType":"Crossing.DuelChecks"} for n in range(501)]})
        self.assertEqual(convert_preparation.called_from(graph, "n0"), {f"n{n}" for n in range(501)})
        self.assertEqual(convert_preparation.called_from(graph, "n499"), {f"n{n}" for n in range(501)})
        # The shared owner check and the index, however many methods are reached.
        self.assertEqual(edges.passes, 2)
        self.assertEqual([edge["from"] for edge in graph.incoming["leaf"]], ["n500"])

    def test_direct_case_binds_its_sole_typed_registration(self):
        from scenario import grouped_probes as partition
        project = Path(convert_preparation.__file__).resolve().parent.parent
        real = json.loads((project/"Tools/checkout_inventory.json").read_text())
        def direct_fixture(method, path):
            leaf = "DuelChecks." + method
            suites = "Crossing/Tests/Checks.cs"
            nodes = [{"id":name, "name":name, "declaringType":owner, "path":file, "line":line} for name, owner, file, line in (
                (method, "Crossing.DuelChecks", path, 12), ("Neighbour", "Crossing.DuelChecks", path, 90),
                ("RoleProbes", "Checks", suites, 114), ("OtherProbes", "Checks", suites, 140))]
            edge = lambda source="RoleProbes", kind="method-group-reference": {
                "from":source, "to":method, "kind":kind, "line":116}
            mention = lambda use="escape", line=116, file=suites: {"path":file, "line":line, "use":use}
            # Discovery's typed row: the suite's own list, read by it and by its membership check.
            listed = {"suite":"RIDGE_ROLES", "list":"RoleProbes", "name":leaf, "method":method, "line":116,
                      "dispatches":1, "listUses":["registration", "validation"], "references":[mention()]}
            row = {**self.candidate(method, ()), "path":path, "line":12, "callers":[], "references":[mention()]}
            return row, nodes, edge, mention, listed

        leaf = "DuelChecks.BridgeNavigationPaid0"
        root, key = "case:public/RIDGE_ROLES/" + leaf, "RIDGE_ROLES." + leaf
        path = "Crossing/Tests/BridgeNavigationChecks.cs"
        row, nodes, edge, mention, listed = direct_fixture("BridgeNavigationPaid0", path)
        neighbour = {**listed, "name":"DuelChecks.Neighbour", "method":"Neighbour"}

        def derive(typed=(listed, neighbour), rows=real, nodes=nodes, edges=(edge(),), selector=key,
                   recipes=("bridge",), captured=("bridge",), retire=False, candidate=row, **change):
            row = {**candidate, **change}
            facts = {"schema":1, "compilerErrors":0, "candidates":[row], "graphNodes":nodes, "graphEdges":list(edges)}
            if typed is not None:
                facts["probeRegistrations"] = list(typed)
            plan, = convert_preparation.compiler_plans(facts, rows, [{
                "method":"DuelChecks." + row["method"], "boundary":"After the opening", "retire":retire,
                "variants":[{"selector":selector, "recipe":r, "args":[]} for r in recipes]}],
                partition, lambda keys: {k: captured for k in keys})
            return plan

        plan = derive()
        variant, = plan["variants"]
        self.assertEqual((variant["originalRoot"], variant["originalPredicate"], variant["cases"]), (root, leaf, [key]))
        self.assertIs(plan["completeVariants"], True)
        self.assertTrue(derive(retire=True)["retireGenericTimeline"])
        for captured in ((), ("other",), ("bridge", "other")):
            with self.subTest(captured=captured), self.assertRaisesRegex(ValueError, "captured recipe"):
                derive(retire=True, captured=captured)
        # A suite without a membership check needs no second read of its list.
        self.assertEqual(derive([{**listed, "listUses":["registration"]}])["variants"], plan["variants"])

        typed = lambda **change: dict(typed=[{**listed, **change}, neighbour])
        both = lambda *uses: dict(references=list(uses), typed=[{**listed, "references":list(uses)}, neighbour])
        routes, due = real["managedRoutes"], real["reviewedGameplayDue"]
        # A directly registered runtime ticket can still own several frozen assertions.
        coupled = "RIDGE_ROLES.DuelChecks.FieldReports"
        field_row, field_nodes, field_edge, _, field_registration = direct_fixture(
            "FieldReports", "Crossing/Tests/FieldReports.cs")
        self.assertIn(["case:public/RIDGE_ROLES/DuelChecks.FieldReports", "ResidentsAndPaidTicket", coupled],
                      due["childSelectors"])
        with self.assertRaisesRegex(ValueError, "Selector does not run DuelChecks.FieldReports"):
            derive(typed=[field_registration], nodes=field_nodes, edges=[field_edge()],
                   selector=coupled, candidate=field_row)

        routed = lambda rows: dict(rows={**real, "managedRoutes":rows})
        edited = lambda index, value: routed([[*r[:index], value, *r[index + 1:]] if r[0] == root else r for r in routes])
        reviewed = lambda row: dict(rows={**real, "reviewedGameplayDue":{**due, "childSelectors":[*due["childSelectors"], row]}})
        children = lambda **change: dict(rows={**real, "managedProbeChildren":{**real["managedProbeChildren"], **change}})
        case, registration, another = "undivided direct case", "typed direct registration", "another possible dispatch"
        for label, message, change in (
                ("alias route", case, routed([*routes, ["case:public/ALIAS/" + leaf, "ALIAS", leaf, path, "ordinary", root]])),
                ("unreferenced alias route", case, routed([*routes, ["case:public/ALIAS/" + leaf, "ALIAS", leaf, path, "ordinary", None]])),
                ("repeated route", case, routed([*routes, *(r for r in routes if r[0] == root)])),
                ("held route", case, edited(4, "official-aggregate-held")),
                ("other source", case, edited(3, "Crossing/Tests/Other.cs")),
                ("borrowed root", case, edited(5, "case:public/OTHER/DuelChecks.Else")),
                ("missing route", "registered compiler case", routed([r for r in routes if r[0] != root])),
                ("other suite's selector", "registered compiler case", dict(selector="SCENARIOS." + leaf)),
                ("registered parent too", case, children(**{"DuelChecks.Elsewhere":[leaf]})),
                ("divided case", case, children(**{leaf:["Part"]})),
                ("divided selector", case, reviewed([root, "ForeignOrders/seat-0", key + ".0"])),
                ("reviewed under another name", case, reviewed([root, "ForeignOrders/seat-0", "RIDGE_ROLES.Renamed"])),
                ("call site", case, dict(callers=self.candidate()["callers"])),
                ("missing call facts", case, dict(callers=None)),
                ("moved declaration", case, dict(line=13)),
                ("overload", case, dict(nodes=[*nodes, {**nodes[0], "id":"other", "line":70}])),
                ("missing typed facts", registration, dict(typed=None)),
                ("missing registration", registration, dict(typed=[neighbour])),
                ("repeated registration", registration, dict(typed=[listed, listed])),
                ("second suite", registration, dict(typed=[listed, {**listed, "suite":"OTHER"}])),
                ("other suite", registration, typed(suite="OTHER")),
                ("other name", registration, typed(name="DuelChecks.Neighbour")),
                ("swapped delegate", registration, dict(typed=[{**listed, "method":"Neighbour"}, {**neighbour, "method":row["method"]}])),
                ("substituted delegate", registration, typed(method="Neighbour")),
                ("unknown list", registration, typed(list="Missing")),
                ("field alias", another, both(mention(), mention("escape", 300))),
                ("alias on the same line", another, both(mention(), mention())),
                ("comparison", another, both(mention(), mention("comparison", 42))),
                ("invoked elsewhere", another, both(mention(), mention("invocation", 300))),
                ("unresolved mention", another, both(mention(), mention("unresolved", 300))),
                ("alias only in the candidate", another, dict(references=[mention(), mention("escape", 300)])),
                ("alias only in the registration", another, typed(references=[mention(), mention("escape", 300)])),
                ("other line", another, both(mention(line=117))),
                ("other file", another, both(mention(file=path))),
                ("missing mention facts", another, dict(references=None)),
                ("second method reads it", another, dict(edges=[edge(), edge("OtherProbes")])),
                ("list never holds it", another, dict(edges=[])),
                ("another list holds it", another, dict(edges=[edge("OtherProbes")])),
                ("called by its list", another, dict(edges=[edge(kind="invocation")])),
                ("suite dispatched elsewhere", another, typed(dispatches=2)),
                ("suite never dispatched", another, typed(dispatches=0)),
                ("list read elsewhere", another, typed(listUses=["registration", "validation", "escape"])),
                ("list registered twice", another, typed(listUses=["registration", "registration"])),
                ("list only validated", another, typed(listUses=["validation"])),
                ("repeated recipes", "Repeated selector", dict(recipes=("bridge", "second")))):
            with self.subTest(label), self.assertRaisesRegex(ValueError, message):
                derive(**change)

    def test_reviewed_family_case_binds_its_yielded_method(self):
        owner, root = "DuelChecks.LaneChecks", "case:public/LANES/DuelChecks.LaneChecks"
        path, key = "Crossing/Tests/Cases.cs", "LANES.Contest"
        row = {**self.candidate("Rivals", ()), "callers":[], "line":7}
        inventory = {"reviewedGameplayDue":{"childSelectors":[[root, "Traffic", "LANES.Traffic"], [root, "Contest", key]]},
                     "managedProbeChildren":{owner:["Traffic", "Wide", "Contest"]},
                     "managedRoutes":[[root, "LANES", owner, path, "ordinary", None],
                                      ["case:public/OTHER/DuelChecks.Else", "OTHER", "DuelChecks.Else", "x.cs", "ordinary", None]]}
        nodes = [{"id":name, "name":name, "declaringType":"Crossing.DuelChecks", "path":path, "line":line}
                 for name, line in (("LaneChecks", 3), ("LaneFamilies", 4), ("Rivals", 7), ("Traffic", 9))]
        uses = lambda *kinds: [{"path":path, "line":n, "use":kind} for n, kind in enumerate(kinds)]
        # Discovery's typed row. Its coverage list only compares the delegate.
        contest = {"suite":"LANES", "owner":"LaneChecks", "list":"LaneFamilies", "name":"Contest", "method":"Rivals",
                   "line":5, "dispatches":1, "ownerReferences":2, "listReferences":1,
                   "references":uses("family", "comparison")}
        traffic = {**contest, "name":"Traffic", "method":"Traffic"}

        def derive(typed=(traffic, contest), rows=inventory, nodes=nodes, selector=key, recipes=("lanes",),
                   captured=("lanes",), retire=False, **change):
            facts = {"schema":1, "compilerErrors":0, "candidates":[{**row, **change}], "graphEdges":[], "graphNodes":nodes}
            if typed is not None:
                facts["familyRegistrations"] = list(typed)
            plan, = convert_preparation.compiler_plans(facts, rows, [{
                "method":"DuelChecks.Rivals", "boundary":"After the opening", "retire":retire,
                "variants":[{"selector":selector, "recipe":r, "args":[]} for r in recipes]}],
                self.grouped, lambda keys: {k: captured for k in keys})
            return plan

        plan = derive()
        variant, = plan["variants"]
        self.assertEqual((variant["originalRoot"], variant["originalPredicate"], variant["cases"]), (root, "Contest", [key]))
        self.assertIs(plan["completeVariants"], True)
        self.assertTrue(derive(retire=True)["retireGenericTimeline"])
        for captured in ((), ("other",), ("lanes", "other"), ("lanes", "lanes")):
            with self.subTest(captured=captured), self.assertRaisesRegex(ValueError, "captured recipe"):
                derive(retire=True, captured=captured)

        # The same suite without a coverage list needs no comparison.
        self.assertEqual(derive([{**contest, "references":uses("family")}])["variants"], plan["variants"])
        typed = lambda **change: dict(typed=[traffic, {**contest, **change}])
        routed = lambda *added: dict(rows={**inventory, "managedRoutes":[*inventory["managedRoutes"], *added]})
        children = lambda *names: dict(rows={**inventory, "managedProbeChildren":{owner:list(names)}})
        reviewed = lambda *rows: dict(rows={**inventory, "reviewedGameplayDue":{"childSelectors":list(rows)}})
        proof, registration, another = "reviewed family owner", "typed family registration", "another possible dispatch"
        for label, message, change in (
                ("alias route", proof, routed(["case:public/ALIAS/" + owner, "ALIAS", owner, path, "ordinary", root])),
                ("unreferenced alias", proof, routed(["case:public/ALIAS/" + owner, "ALIAS", owner, path, "ordinary", None])),
                ("repeated route", proof, routed(inventory["managedRoutes"][0])),
                ("missing route", proof, dict(rows={**inventory, "managedRoutes":inventory["managedRoutes"][1:]})),
                ("missing child", proof, children("Traffic", "Wide")),
                ("repeated child", proof, children("Traffic", "Contest", "Contest")),
                ("missing review", "one reviewed predicate", reviewed()),
                ("repeated review", "one reviewed predicate", reviewed(*[[root, "Contest", key]] * 2)),
                ("other predicate", "Selector does not run|owning case", reviewed([root, "Traffic", key])),
                ("call site", proof, dict(callers=self.candidate()["callers"])),
                ("moved declaration", proof, dict(line=8)),
                ("overload", proof, dict(nodes=[*nodes, {**nodes[2], "id":"other", "line":90}])),
                ("missing owner", proof, dict(nodes=nodes[1:])),
                ("sibling selector", registration, dict(selector="LANES.Traffic")),
                ("missing typed facts", registration, dict(typed=None)),
                ("missing registration", registration, dict(typed=[traffic])),
                ("repeated registration", registration, dict(typed=[contest, contest])),
                ("same delegate, second name", registration, dict(typed=[contest, {**contest, "name":"Renamed"}])),
                ("same delegate, earlier name", registration, dict(typed=[{**contest, "name":"Renamed"}, contest])),
                ("same delegate, second suite", registration, dict(typed=[contest, {**contest, "suite":"OTHER"}])),
                ("other suite", registration, typed(suite="OTHER")),
                ("other name", registration, typed(name="Rivals")),
                ("other owner", registration, typed(owner="Traffic")),
                ("substituted method", registration, typed(method="Traffic")),
                ("unknown list", registration, typed(list="Missing")),
                ("coverage reference only", another, typed(references=uses("comparison"))),
                ("registered twice", another, typed(references=uses("family", "family"))),
                ("invoked elsewhere", another, typed(references=uses("family", "comparison", "invocation"))),
                ("escaping delegate", another, typed(references=uses("family", "escape"))),
                ("unresolved mention", another, typed(references=uses("family", "unresolved"))),
                ("owner run elsewhere", another, typed(ownerReferences=3)),
                ("list read elsewhere", another, typed(listReferences=2)),
                ("suite dispatched elsewhere", another, typed(dispatches=2)),
                ("repeated recipes", "Repeated selector", dict(recipes=("lanes", "second")))):
            with self.subTest(label), self.assertRaisesRegex(ValueError, message):
                derive(**change)

    def test_whole_selector_retains_all_its_bound_observations(self):
        from scenario import grouped_probes
        inventory = json.loads(Path(convert_preparation.__file__).with_name("checkout_inventory.json").read_text())
        due = inventory["reviewedGameplayDue"]
        selector = "RIDGE_ROLES.DuelChecks.TacticalScoutReports"
        root = "case:public/RIDGE_ROLES/DuelChecks.TacticalIntegration"
        a, b = [[root, f"TacticalScoutReports/seat-{seat}", selector] for seat in (0, 1)]

        def bind(rows):
            return convert_preparation.aggregate_root(
                {**inventory, "reviewedGameplayDue": {**due, "childSelectors": rows}}, selector, grouped_probes)

        self.assertEqual(bind([b, a]), root)
        for rows in ([a], [a, a], [a, b, b], [a, [root, b[1], selector + ".1"]],
                     [a, [root, b[1], "OTHER"]], [a, ["other", b[1], selector]]):
            with self.assertRaisesRegex(ValueError, "undivided aggregate"):
                bind(rows)

    def test_aggregate_unbraced_loop_runs_only_its_exact_call(self):
        from scenario import grouped_probes as partition
        project = Path(convert_preparation.__file__).resolve().parent.parent
        inventory = json.loads((project/"Tools/checkout_inventory.json").read_text())
        header = "for(int seat=0;seat<2;seat++)"

        def derive(text, parent="TacticalScoutReports", method="ScoutReport", seats=("0", "1"), **change):
            key = "RIDGE_ROLES.DuelChecks." + parent
            row = self.candidate(method, (("int", "bank"),))
            call = {**row["callers"][0], "owner":parent, "ownerSha256":"a"*64, "anchor":method + "(seat)",
                    "arguments":[{"expression":"seat","constant":False}], "forLoops":[text], "loops":[], **change}
            owner = {"name":parent, "declaringType":"Crossing.DuelChecks", "path":row["path"],
                     "parameters":[], "anchorSha256":"a"*64}
            facts = {"schema":1, "compilerErrors":0, "methods":[owner], "candidates":[{**row, "callers":[call]}]}
            plan, = convert_preparation.compiler_plans(facts, inventory, [{
                "method":"DuelChecks." + method, "boundary":"After the opening",
                "variants":[{"selector":key, "recipe":"report-" + s, "args":[s]} for s in seats]}], partition)
            # The one route to this parent is its own root, which has no reference.
            self.assertEqual([v["cases"] for v in plan["variants"]], [[key]] * len(seats))
            return plan

        # The compiler's whole unbraced statement, and the braced header it already accepted.
        for parent, method in (("TacticalScoutReports", "ScoutReport"), ("TacticalCrests", "WalkingCrest")):
            for body in (f" {method}(seat);", f"\n                {method}(seat);", "\n            "):
                with self.subTest(parent=parent, body=body):
                    plan = derive(header + body, parent, method)
                    self.assertIs(plan["completeVariants"], True)
                    self.assertEqual(plan["callerAnchors"], [method + "(seat)"])
                    self.assertEqual([v["args"] for v in plan["variants"]], [["0"], ["1"]])

        reported = [{"variable":"fog","domain":"new[]{false,true}"}]
        for label, text, change in (
                ("condition", header + " if(seat==0) ScoutReport(seat);", {}),
                ("extra statement", header + " ScoutReport(seat); ScoutReport(seat);", {}),
                ("leading statement", header + " Prepare(); ScoutReport(seat);", {}),
                ("extra expression", header + " Run(ScoutReport(seat));", {}),
                ("trailing expression", header + " ScoutReport(seat).Dispose();", {}),
                ("partial call", header + " ScoutReport(seat", {}),
                ("missing terminator", header + " ScoutReport(seat)", {}),
                ("prefixed call", header + " AuthorScoutReport(seat);", {}),
                ("substituted method", header + " WalkingCrest(seat);", {}),
                ("substituted argument", header + " ScoutReport(1-seat);", {}),
                ("consistently substituted call", header + " WalkingCrest(seat);", {"anchor":"WalkingCrest(seat)"}),
                ("empty body", header + ";", {}),
                ("nested for", header + " for(int n=0;n<2;n++) ScoutReport(seat);", {}),
                ("nested foreach call", header + " foreach(bool fog in Modes()) ScoutReport(seat);", {"loops":reported}),
                ("wider bound", "for(int seat=0;seat<3;seat++) ScoutReport(seat);", {}),
                ("inclusive bound", "for(int seat=0;seat<=1;seat++) ScoutReport(seat);", {}),
                ("other start", "for(int seat=1;seat<2;seat++) ScoutReport(seat);", {}),
                ("other step", "for(int seat=0;seat<2;seat+=1) ScoutReport(seat);", {}),
                ("other variable", "for(int n=0;n<2;n++) ScoutReport(seat);", {}),
                ("missing seat", "for(int seat=0;seat<3;seat++) ScoutReport(seat);", {"seats":("0", "2")})):
            with self.subTest(label), self.assertRaisesRegex(ValueError, "aggregate loops|argument domain"):
                derive(text, **change)

    def test_proved_callback_requires_exact_frozen_members_and_unique_reference(self):
        path = "Crossing/Tests/Cases.cs"
        source = 'Collect("a world", Check);'
        root = self.NESTED
        selector = "RIDGE_SCENARIOS.DuelChecks.Batch"
        node = lambda id, name, line: dict(id=id, name=name, declaringType="Crossing.DuelChecks", path=path, line=line)
        edge = {"from":"owner","to":"leaf","kind":"method-group-reference","line":8,"dynamicDispatch":False}
        proof = dict(owner="owner", method="leaf", path=path, line=8, anchor=source,
                     sourceSha256=hashlib.sha256(source.encode()).hexdigest())
        facts = {"schema":1, "compilerErrors":0, "graphNodes":[node("owner","Batch",1), node("leaf","Check",9)],
                 "graphEdges":[edge], "localCallbackBindings":[proof]}
        row = {**self.candidate("Check", ()), "line":9, "callers":[]}
        inventory = {"managedRoutes":[[root,"RIDGE_SCENARIOS","DuelChecks.RidgeFocus",path,"ordinary",root]],
                     "managedProbeChildren":{"DuelChecks.RidgeFocus":["DuelChecks.Batch"]},
                     "reviewedGameplayDue":{"childSelectors":[], "unbound":[[root,["Batch/Check"],[]]]}}
        variants = [{"selector":selector,"args":[]}]

        def bind(new_facts=facts, new_inventory=inventory, text=source, requested=("DuelChecks.Check",)):
            with patch.object(convert_preparation, "compiler_source", return_value=text):
                return convert_preparation.proved_aggregate(row,variants,new_facts,new_inventory,self.grouped,
                                                           convert_preparation.compiler_graph(new_facts),requested)

        self.assertEqual(bind(),([source],root,["Batch/Check"],[selector]))
        with self.assertRaisesRegex(ValueError,"Unproved compiler callback"):
            bind({**facts,"localCallbackBindings":[proof,proof]})
        with self.assertRaisesRegex(ValueError,"Missing, repeated or changed"):
            bind({**facts,"graphEdges":[edge,{**edge,"kind":"invocation"}]})
        with self.assertRaisesRegex(ValueError,"Incomplete frozen compiler callback"):
            changed = {**inventory,"reviewedGameplayDue":{"childSelectors":[],
                       "unbound":[[root,["Batch/Check","Batch/Missing"],[]]]}}
            bind(new_inventory=changed)
        with self.assertRaisesRegex(ValueError,"Changed compiler aggregate source"):
            bind(text=source.replace("Check", "Other"))
        for requested in ((), ("DuelChecks.Other",), ("DuelChecks.Check", "DuelChecks.Check")):
            with self.assertRaisesRegex(ValueError,"Missing, repeated or substituted compiler callback request"):
                bind(requested=requested)
        self.assertIsNone(bind({**facts,"localCallbackBindings":[]}))

    def test_mixed_callbacks_require_the_exact_restored_member_and_fixture(self):
        from copy import deepcopy
        path = "Crossing/Tests/Cases.cs"
        registry = "Crossing/Tests/ScenarioSaved.cs"
        catalogue = "Crossing/Tests/Fixtures/Situations/catalogue.json"
        source = "Collect(Check); Collect(Restore);"
        digest = lambda text: hashlib.sha256(text.encode()).hexdigest()
        root = self.NESTED
        selector = "RIDGE_SCENARIOS.DuelChecks.Batch"
        archive = "A" * 64
        node = lambda id, name, line: dict(id=id, name=name, declaringType="Crossing.DuelChecks", path=path, line=line)
        edge = {"from":"owner","to":"leaf","kind":"method-group-reference","line":8,"dynamicDispatch":False}
        proof = dict(owner="owner", method="leaf", path=path, line=8, anchor="Collect(Check)", sourceSha256=digest(source))
        saved = dict(proof, method="saved", anchor="Collect(Restore)",
                     restored=dict(recipe="saved-arm", startGameplay=False, sources={registry:digest("registry")}))
        facts = {"schema":1, "compilerErrors":0,
                 "graphNodes":[node("owner","Batch",1), node("leaf","Check",9), node("saved","Restore",15)],
                 "graphEdges":[edge], "localCallbackBindings":[proof,saved]}
        row = {**self.candidate("Check", ()), "line":9, "callers":[]}
        inventory = {"managedRoutes":[[root,"RIDGE_SCENARIOS","DuelChecks.RidgeFocus",path,"ordinary",root]],
                     "managedProbeChildren":{"DuelChecks.RidgeFocus":["DuelChecks.Batch"]},
                     "reviewedGameplayDue":{"childSelectors":[], "unbound":[[root,["Batch/Check","Batch/Restore"],[]]]}}
        variants = [{"selector":selector, "args":[]}]
        request = {"method":"DuelChecks.Restore", "restoreArchive":archive, "variants":[
            {"recipe":"saved-arm", "selector":selector, "args":[]}]}
        files = {path:source, registry:"registry", catalogue:json.dumps({"version":1,"cases":{selector:["saved-arm"]}})}

        def bind(requests=(request,), snapshot=files, observed=archive):
            with patch.object(convert_preparation, "compiler_source", side_effect=snapshot.__getitem__), \
                    patch.object(convert_preparation, "validate_final_timeline", return_value=observed):
                return convert_preparation.proved_aggregate(row,variants,facts,inventory,self.grouped,
                    convert_preparation.compiler_graph(facts),["DuelChecks.Check","DuelChecks.Restore"],restored=requests)

        self.assertTrue(convert_preparation.valid_request(request))
        self.assertEqual(bind(), (["Collect(Check)"], root, ["Batch/Check"], [selector]))
        with self.assertRaisesRegex(ValueError, "substituted restored callback"):
            bind(())
        wrong = deepcopy(request)
        wrong["variants"][0]["recipe"] = "other-arm"
        with self.assertRaisesRegex(ValueError, "Changed restored compiler callback"):
            bind((wrong,))
        with self.assertRaisesRegex(ValueError, "Unbound restored callback fixture"):
            bind(snapshot={**files, catalogue:json.dumps({"version":1,"cases":{"RIDGE_SCENARIOS.Other":["saved-arm"]}})})
        with self.assertRaisesRegex(ValueError, "Changed restored callback archive"):
            bind(observed="B"*64)
        for changed in ({**files, path:source + " drift"}, {**files, registry:"different registry"}):
            with self.assertRaisesRegex(ValueError, "Changed compiler aggregate source"):
                bind(snapshot=changed)

    def test_proved_nested_loop_requires_exact_family_and_ordered_frozen_bounds(self):
        path = "Crossing/Tests/Cases.cs"
        source = "Check(seat);"
        root = "case:public/OTHER/DuelChecks.Outer"
        selector = "OTHER.DuelChecks.Outer.Batch"
        node = lambda id, name, line: dict(id=id, name=name, declaringType="Crossing.DuelChecks", path=path, line=line)
        edge = {"from":"batch","to":"leaf","kind":"invocation","line":8,"dynamicDispatch":False}
        sha = hashlib.sha256(source.encode()).hexdigest()
        family = {"suite":"OTHER","owner":"outer","method":"batch","name":"DuelChecks.Outer.Batch","sources":{path:sha}}
        loop = {"owner":"batch","method":"leaf","path":path,"line":8,"anchor":"Check(seat)",
                "sourceSha256":sha,"values":[0,1]}
        facts = {"schema":1, "compilerErrors":0,
                 "graphNodes":[node("outer","Outer",1),node("batch","Batch",3),node("leaf","Check",9)],
                 "graphEdges":[edge],"nestedProbeBindings":[family],"literalLoopBindings":[loop]}
        row = {**self.candidate(),"line":9}
        inventory = {"managedRoutes":[[root,"OTHER","DuelChecks.Outer",path,"ordinary",None]],
                     "managedProbeChildren":{"DuelChecks.Outer":["DuelChecks.Outer.Batch"]},
                     "reviewedGameplayDue":{"childSelectors":[], "unbound":[[root,["Batch/Check/0","Batch/Check/1"],[]]]}}
        variants = [{"selector":selector,"args":[value]} for value in ("0","1")]

        def bind(new_facts=facts, arms=variants):
            with patch.object(convert_preparation, "compiler_source", return_value=source):
                return convert_preparation.proved_aggregate(row,arms,new_facts,inventory,self.grouped,
                                                           convert_preparation.compiler_graph(new_facts),("DuelChecks.Check",)*2)

        self.assertEqual(bind(),(["Check(seat)"],root,["Batch/Check/0","Batch/Check/1"],[selector]))
        with self.assertRaisesRegex(ValueError,"Changed compiler nested loop bounds"):
            bind(arms=list(reversed(variants)))
        with self.assertRaisesRegex(ValueError,"Changed compiler nested loop bounds"):
            bind({**facts,"literalLoopBindings":[{**loop,"values":[0,2]}]})
        with self.assertRaisesRegex(ValueError,"Unproved compiler nested"):
            bind({**facts,"nestedProbeBindings":[{**family,"method":"outer"}]})
        with self.assertRaisesRegex(ValueError,"Ambiguous compiler nested"):
            bind({**facts,"nestedProbeBindings":[family,{**family,"suite":"OTHER_ALIAS"}]})
        with self.assertRaisesRegex(ValueError,"Repeated compiler nested"):
            bind({**facts,"nestedProbeBindings":[family,family]})

    def test_aggregate_repeated_enum_call_sites(self):
        from scenario import grouped_probes as partition
        digest = lambda text: hashlib.sha256(text.encode()).hexdigest()
        project = Path(convert_preparation.__file__).resolve().parent.parent
        inventory = json.loads((project/"Tools/checkout_inventory.json").read_text())
        key = "RIDGE_SCENARIOS.DuelChecks.GuardScreen"
        fields = ("Hold", "ArmedOnly")
        # A synthetic parent: two enum arms and two live siblings in one loop.
        # It never reads the game's own test, which its conversion rewrites.
        candidate = self.candidate("RunScreen", (("int", "seat"), ("FirePolicy", "stance")))
        path, prefix = candidate["path"], candidate["prefix"]
        actual = ("        internal static void GuardScreen()\n        {\n"
                  "            for (int seat = 0; seat < 2; seat++)\n            {\n"
                  "                RunScreen(seat, FirePolicy.Hold);\n"
                  "                RunScreen(seat, FirePolicy.ArmedOnly);\n"
                  "                FirstSibling(seat);\n                SecondSibling(seat);\n            }\n"
                  "            Console.WriteLine(\"PASS both arms\");\n        }\n\n" + prefix +
                  "            Require(actor>0 && stance!=FirePolicy.Free);\n        }\n\n"
                  "        private static void FirstSibling(int seat)\n        {\n            Require(seat>=0);\n        }\n\n"
                  "        private static void SecondSibling(int seat)\n        {\n            Require(seat<2);\n        }\n")

        def describe(source):
            """Compiler-shaped facts for the parent and its calls in this text."""
            start = source.index("internal static void GuardScreen()")
            parent = source[start:source.index("\n        }\n", start) + len("\n        }")]
            line = lambda text, at=0: source.count("\n", 0, source.index(text, at)) + 1
            loop = parent[parent.index("for ("):].split("{")[0]
            common = {"path":path, "owner":"GuardScreen", "ownerSha256":digest(parent), "loops":[], "forLoops":[loop]}
            seat = {"expression":"seat", "type":"int", "symbol":"seat", "constant":False, "constantValue":None}
            calls = [{**common, "anchor":(anchor := f"RunScreen(seat, FirePolicy.{name})"), "anchorSha256":digest(anchor),
                      "line":line(anchor, start), "arguments":[seat, {
                          "expression":"FirePolicy." + name, "type":"global::Crossing.FirePolicy",
                          "symbol":"Crossing.FirePolicy." + name, "constant":True,
                          "constantValue":{"ArmedOnly":1, "Hold":2}[name]}]} for name in fields]
            declared = line("private static void RunScreen(")
            owner = {"name":"GuardScreen", "declaringType":"Crossing.DuelChecks", "path":path, "line":line("internal static void GuardScreen()"),
                     "parameters":[], "parameterKinds":[], "anchorSha256":digest(parent), "callers":[]}
            leaf = {"name":"RunScreen", "declaringType":"Crossing.DuelChecks", "path":path, "line":declared,
                    "parameters":[{"name":"seat","type":"int"}, {"name":"stance","type":"global::Crossing.FirePolicy"}],
                    "parameterKinds":["Struct", "Enum"], "callers":calls}
            row = {**candidate, "line":declared, "callers":calls, "sourceSha256":digest(source)}
            return {"schema":1, "compilerErrors":0, "methods":[owner, leaf], "candidates":[row]}

        variants = [{"selector":key, "recipe":f"run-screen-{seat}-{name.lower()}", "args":[seat, "FirePolicy." + name]}
                    for seat in ("0", "1") for name in fields]
        names = tuple(v["recipe"] for v in variants)

        def derive(facts=None, chosen=variants, source=actual, captured=names, retire=False):
            request = {"method":"DuelChecks.RunScreen", "boundary":"After the opening", "variants":chosen, "retire":retire}
            with patch.object(convert_preparation, "compiler_source", return_value=source):
                plan, = convert_preparation.compiler_plans(facts or describe(source), inventory, [request], partition,
                                                           lambda keys: {k: captured for k in keys})
            return plan

        plan = derive()
        # The default reader resolves a compiler path from its own checkout.
        with TemporaryDirectory() as temp:
            checkout = Path(temp)
            (checkout/path).parent.mkdir(parents=True)
            (checkout/path).write_text(actual)
            with patch.object(convert_preparation, "__file__", str(checkout/"Crossing/Tools/convert_preparation.py")):
                self.assertEqual(convert_preparation.compiler_source(path), actual)
        self.assertEqual(plan["callerAnchors"], [f"RunScreen(seat, FirePolicy.{name})" for name in fields])
        for variant in plan["variants"]:
            self.assertEqual(set(variant["cases"]), {key, "RIDGE_MANAGED.DuelChecks.GuardScreen",
                                                     "RIDGE_FOCUS.DuelChecks.RidgeFocus", "DUEL_MANAGED.GuardScreen"})
        source, registry, catalogue = compiler_timeline(
            actual, "                return recipes;\n", {"version":1,"cases":{}}, plan)
        self.assertIn('(1,FirePolicy.ArmedOnly) => "run-screen-1-armedonly"', source)
        self.assertIn("AuthorRunScreen(0,FirePolicy.Hold)", registry)
        retiring = derive(source=source, facts=describe(actual), retire=True)
        retired, changed, _ = compiler_timeline(source, registry, catalogue, retiring, retire=True)
        self.assertNotIn("AuthorRunScreen", retired + changed)
        # The parent, both live siblings and every later assertion keep their exact text.
        self.assertEqual(retired[:retired.index("internal sealed record RunScreenOutputs")].rstrip(),
                         actual[:actual.index("private static void RunScreen(")].rstrip())
        suffix = actual[actual.index(prefix) + len(prefix):]
        self.assertTrue("void FirstSibling(" in suffix and "void SecondSibling(" in suffix and retired.endswith(suffix))
        for captured in (names[:2], names[:-1], (*names, "first-sibling-0"), ()):
            with self.subTest(captured=captured), self.assertRaisesRegex(ValueError, "captured recipe"):
                derive(captured=captured, retire=True)

        # Correctly rehashed parents whose real control flow is not the proved one.
        hold, armed = (f"                RunScreen(seat, FirePolicy.{name});\n" for name in fields)
        for label, before, after in (
                ("conditional call", hold, "                if (seat == 0)\n    " + hold),
                ("conditional block", hold, "                if (seat == 0) {\n" + hold + "                }\n"),
                ("early continue", armed, "                if (seat == 1) continue;\n" + armed),
                ("changed variable", hold, "                seat += 0;\n" + hold),
                ("duplicate call", armed, armed + hold),
                ("unreported call", armed, armed + "                RunScreen(seat, FirePolicy.Free);\n"),
                ("call outside the loop", "            for (int seat", "            RunScreen(0, FirePolicy.Free);\n            for (int seat"),
                ("wider loop", "seat < 2; seat++", "seat < 3; seat++"),
                ("huge loop", "seat < 2; seat++", "seat < 2000000000; seat++"),
                ("second loop", hold, "                for (int n = 0; n < 2; n++)\n    " + hold)):
            self.assertEqual(actual.count(before), 1, label)
            with self.subTest(label), self.assertRaises(ValueError):
                derive(source=actual.replace(before, after))
        with self.subTest("unhashed edit"), self.assertRaisesRegex(ValueError, "exact compiler aggregate"):
            derive(describe(actual), source=actual.replace(hold, armed + hold))

        def altered(edit):
            # Fresh facts for each control. The candidate and method share one caller list.
            facts = describe(actual)
            owner, leaf = facts["methods"]
            edit(facts, owner, leaf, leaf["callers"], [call["arguments"][1] for call in leaf["callers"]])
            return facts

        for label, edit in {
                "missing call": lambda f, o, m, c, e: c.pop(),
                "repeated call": lambda f, o, m, c, e: c.append(c[0]),
                "other owner": lambda f, o, m, c, e: c[1].update(owner="Elsewhere"),
                "other owner body": lambda f, o, m, c, e: c[1].update(ownerSha256="b"*64),
                "other path": lambda f, o, m, c, e: c[1].update(path="Crossing/Tests/Other.cs"),
                "changed line": lambda f, o, m, c, e: c[1].update(line=c[0]["line"]),
                "changed anchor hash": lambda f, o, m, c, e: c[1].update(anchorSha256="b"*64),
                "changed anchor": lambda f, o, m, c, e: c[1].update(anchor="RunScreen(seat, FirePolicy.Free)"),
                "missing loop": lambda f, o, m, c, e: c[1].update(forLoops=[]),
                "swapped arguments": lambda f, o, m, c, e: c[1]["arguments"].reverse(),
                "missing leaf facts": lambda f, o, m, c, e: f["methods"].pop(),
                "overloaded leaf": lambda f, o, m, c, e: f["methods"].append(m),
                "different leaf callers": lambda f, o, m, c, e: m.update(callers=c[:1]),
                "missing parameter kinds": lambda f, o, m, c, e: m.pop("parameterKinds"),
                "not an enum": lambda f, o, m, c, e: m.update(parameterKinds=["Struct", "Struct"]),
                "other enum type": lambda f, o, m, c, e: e[1].update(type="global::Crossing.Standby"),
                "other enum member": lambda f, o, m, c, e: e[1].update(symbol="Crossing.FirePolicy.Free"),
                "other enum symbol": lambda f, o, m, c, e: e[1].update(symbol="Crossing.Standby.ArmedOnly"),
                "computed value": lambda f, o, m, c, e: e[1].update(constant=False),
                "missing value": lambda f, o, m, c, e: e[1].update(constantValue=None),
                "boolean value": lambda f, o, m, c, e: e[1].update(constantValue=True),
                "aliased value": lambda f, o, m, c, e: e[1].update(constantValue=e[0]["constantValue"])}.items():
            with self.subTest(label), self.assertRaises(ValueError):
                derive(altered(edit))

        last = variants[-1]
        for label, chosen in {
                "missing variant": variants[:-1],
                "one call only": variants[::2],
                "one seat only": variants[:2],
                "repeated variant": [*variants[:-1], variants[0]],
                "extra member": [*variants, {**last, "recipe":"run-screen-1-free", "args":["1", "FirePolicy.Free"]}],
                "substituted member": [*variants[:-1], {**last, "args":["1", "FirePolicy.Free"]}],
                "numeric member": [*variants[:-1], {**last, "args":["1", "1"]}],
                "qualified member": [*variants[:-1], {**last, "args":["1", "Crossing.FirePolicy.ArmedOnly"]}],
                "request expression": [*variants[:-1], {**last, "args":["1", "Pick(FirePolicy.ArmedOnly)"]}],
                "short arguments": [*variants[:-1], {**last, "args":["1"]}],
                "renamed selector": [{**v, "selector":key + ".RunScreen"} for v in variants],
                "other parent": [{**v, "selector":"RIDGE_SCENARIOS.DuelChecks.MixedPassage"} for v in variants]}.items():
            with self.subTest(label), self.assertRaises(ValueError):
                derive(chosen=chosen)
        with patch.object(convert_preparation, "compiler_source", side_effect=FileNotFoundError), \
                self.assertRaisesRegex(ValueError, "Missing compiler source"):
            convert_preparation.aggregate_domain(describe(actual)["candidates"][0], variants, describe(actual))

    def test_partition_negatives(self):
        for root in (self.NESTED, self.WHOLE):
            inventory, keys = self.layout(root)
            due = inventory["reviewedGameplayDue"]
            other, other_keys = self.layout(root, "Other")
            scoped = [[r, n, s, "DuelChecks.Elsewhere"] for r, n, s, _ in due["compilerPartitions"]]
            moved = [["case:public/RIDGE_MANAGED/DuelChecks.Moved", n, k] for _, n, k in due["childSelectors"]]
            # Consistently forged partition, reviewed row and both child lists.
            forged_suffix = due["compilerPartitions"][1][2].rpartition(".")[0] + "." + "0" * 20
            forged_key = keys[1].partition(".")[0] + "." + forged_suffix
            forged = {**inventory,
                      "reviewedGameplayDue":{**due,
                          "compilerPartitions":[due["compilerPartitions"][0], [*due["compilerPartitions"][1][:2],
                                                forged_suffix, due["compilerPartitions"][1][3]]],
                          "childSelectors":[due["childSelectors"][0], [*due["childSelectors"][1][:2], forged_key]]},
                      "managedProbeChildren":{owner:[*children[:1], forged_suffix]
                                              for owner, children in inventory["managedProbeChildren"].items()}}
            cases = {
                "incomplete domain": (inventory, keys[1:], (["1"],), None),
                "forged suffix": (forged, [keys[0], forged_key], (["0"], ["1"]), None),
                "trailing changed bound": (inventory, keys, (["0"], ["1"]),
                                           self.candidate(loop="for (int seat=0;seat<=1;seat++)\n            ")),
                "huge bound": (inventory, keys, (["0"], ["1"]),
                               self.candidate(loop="for (int seat=0;seat<" + "9" * 40 + ";seat++)\n")),
                "swapped seats": (inventory, keys, (["1"], ["0"]), None),
                "missing variant": (inventory, keys[:1], (["0"],), None),
                "changed selector": (inventory, [keys[0], keys[1] + "0"], (["0"], ["1"]), None),
                "wrong method": (other, other_keys, (["0"], ["1"]), None),
                "wrong scope": ({**inventory, "reviewedGameplayDue":{**due, "compilerPartitions":scoped}},
                                keys, (["0"], ["1"]), None),
                "wrong root": ({**inventory, "reviewedGameplayDue":{**due, "childSelectors":moved}},
                               keys, (["0"], ["1"]), None),
                "mixed registration": ({**inventory, "reviewedGameplayDue":{
                    **due, "compilerPartitions":due["compilerPartitions"][:1]}}, keys, (["0"], ["1"]), None),
                "repeated partition": ({**inventory, "reviewedGameplayDue":{
                    **due, "compilerPartitions":due["compilerPartitions"] * 2}}, keys, (["0"], ["1"]), None),
                "malformed partition": ({**inventory, "reviewedGameplayDue":{
                    **due, "compilerPartitions":[p[:3] for p in due["compilerPartitions"]]}}, keys, (["0"], ["1"]), None),
                "other loop variable": (inventory, keys, (["0"], ["1"]),
                                        self.candidate(parameters=(("int", "bank"),), loop="for(int bank=0;bank<2;bank++)")),
                "wider loop": (inventory, keys, (["0"], ["1"]), self.candidate(loop="for(int seat=0;seat<3;seat++)")),
                "second argument": (inventory, keys, (["0", "false"], ["1", "false"]),
                                    self.candidate(parameters=(("int", "seat"), ("bool", "mode")))),
            }
            for name, (changed, selectors, args, candidate) in cases.items():
                with self.subTest(root=root, case=name), self.assertRaises(ValueError):
                    self.derive(changed, selectors, args, candidate=candidate)


if __name__ == "__main__":
    unittest.main()
