"""A comparison must prove which branches ran, even when the player fell back cleanly."""
import json
import os
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import watch_experiment as experiment


# A synthetic viewer path fixture shared across fresh, retained and stop checks.
ROUTED_PLANTS = (
    "Ridge plant path routed\n"
    "PUBLIC BOUNDS frame=1 rows=1 batches=1 indices=3 casters=0 faces=3,0,0,0,0,0\n"
    "PILOT PLANTS sites=4 rows=3 batches=1 indices=9 casters=3 faces=12\n"
    "PILOT PLANT ROUTING mirror=True casterRejects=0 components=2 directOnly=1 reflectedOnly=1 shared=0 "
    "shadowOnly=0 crossShadows=0 rejectedAfterSelection=1 submittedRows=2 draws=2 indices=6 casterIndices=3 "
    "shadowRows=0 fullShadowOnlyIndices=0 reducedRows=0 savedIndices=0 shadowOnlyIndices=0 "
    "directColorIndices=3 reflectedColorIndices=3 directCasterIndices=3 reflectedCasterIndices=0\n"
    "PILOT PLANTS PACKED rows=2 batches=2 indices=6 casters=3 allocatedPoseBytes=128 catalogueRows=0 indexedMain=0 indexedMirror=0 plan=direct\n"
    "Ridge plant submissions indexed=0 direct=2 probes=1\n"
    "Plant completion fences=0 readbacks=1 pending=0 errors=0 deferredFenceFrames=0\n")


class LandscapeLightTests(unittest.TestCase):
    # A fixed lens is safe to reuse only when the study cannot affect the
    # baked survey, submission counts or LOD. Keep this linked to the shader.
    def test_grove_response_is_fragment_only(self):
        import re
        import watch
        valley = watch.ROOT/"Crossing/Assets/Valley/Resources/Valley"
        source = "\n".join(p.read_text() for p in [valley/"ValleySurface.shader", *valley.glob("*.hlsl")])
        source = re.sub(r"/\*.*?\*/|//[^\n]*", "", source, flags=re.S)
        def affected(code):
            uses = {}
            reads = 0
            symbol = "_RidgeGroveStudy"
            for m in re.finditer(r"(?ms)^([ \t]*)\w+ +(\w+)\s*\([^;{}]*\)\s*(?::\s*\w+)?\s*\{(.*?)^\1\}", code):
                reads += m[3].count(symbol)
                uses.setdefault(m[2], set()).update(re.findall(r"\b\w+\b", m[3]))
            self.assertEqual(reads+1, code.count(symbol))  # uniform declaration
            changed = {symbol}
            while more := {name for name, words in uses.items() if words & changed} - changed:
                changed.update(more)
            return {name for name in re.findall(r"#pragma (?:vertex|fragment) (\w+)",code) if name in changed}
        self.assertEqual(affected(source), {"Fragment","ShadowFragment","DepthFragment","NormalsFragment"})
        self.assertIn("SurveyVertex", affected(source.replace("SurveyPoint o;", "SurveyPoint o; o.clip.x=_RidgeGroveStudy.x;")))

    def test_static_material_authority_and_restoration(self):
        import watch
        from types import SimpleNamespace
        base = dict(schema=2,sky="Day",heath=[0]*4,grove=[0]*4,succession=0,receiver=0)
        a, b = dict(grove=[-1]*4), dict(grove=[1]*4)
        valid = dict(base, groveAlternatives=[a,b])
        raw = json.dumps(valid).encode()
        self.assertEqual(watch.checked_study(raw), valid)
        with tempfile.TemporaryDirectory() as d:
            file = Path(d)/"study.json"
            file.write_bytes(raw+b" ")
            with self.assertRaisesRegex(ValueError, "Study changed"):
                watch.locked_study(SimpleNamespace(landscape_study=str(file), study_sha256=watch.stops.sha(raw)))
        for invalid in (dict(sky="Rain"),dict(succession=.5),dict(heath=[1]*4),dict(receiver=1),
                        *(dict(groveAlternatives=choices) for choices in
                          ([],[a],[a,a],[a,b,a],[a,base],[a,dict(grove=[0]*4)],[b,dict(a,sky="Day")],
                           [b,dict(grove=[True]*4)],[a,dict(grove=[1.001]*4)]))):
            with self.subTest(invalid=invalid), self.assertRaises(ValueError):
                watch.checked_study(json.dumps(dict(valid,**invalid)).encode())
        rows = [dict(pixelsSha256=i,frameSha256=i,eye=0,grove=i) for i in (0,1,2,0)]
        watch.material_match(rows, rows[:3])
        for i, delta in ((1,dict(eye=1)),(2,dict(pixelsSha256=1)),(3,dict(frameSha256=2)),(3,dict(grove=1))):
            with self.assertRaises(ValueError):
                watch.material_match(rows[:i]+[dict(rows[i], **delta)]+rows[i+1:])
        with self.assertRaises(ValueError):
            watch.material_match(rows, rows[1:])
        with self.assertRaisesRegex(ValueError,"Cannot mix motion"):
            watch.landscape_receipt("",False,watch.CLIFF,materials=True)

    # A baked low key would make updated terrain look unchanged. Exercise
    # the same shelf changes independently of the sealed player and require
    # the actual light on all receivers, including a signed-equivalent key.
    def test_default_light_refuses_a_relabelled_control(self):
        import watch
        empty = [0]*4
        args = dict(schema=2, heath=empty, grove=empty, succession=0, receiver=0)
        measured = dict(study="", receiver=0, succession=0, centre=dict(x=0, z=0),
                        turns=dict.fromkeys("xyzw",0), region=dict.fromkeys("xyzw",0),
                        heath=dict.fromkeys("xyzw", 0), grove=dict.fromkeys("xyzw", 0),
                        climate=dict.fromkeys("xyzw", 0), rainVertices=0, cloud=0, bank=.08, weatherEV=0, sun=3.76)
        rays = dict(Low=(-.001329069,.989543021,-.143942207,-.009136798),
                    Angled=(-.063102802,.889433288,-.129379918,-.433805600),
                    High=(-.142719685,.849826466,-.292618719,-.414488062),
                    Day=(-.065769323,.931794727,-.215121763,-.284878237))
        for label in rays:
            look = watch.checked_study(json.dumps(dict(args, sky=label)).encode())
            for actual, light in rays.items():
                with self.subTest(label=label, actual=actual):
                    row = dict(measured, treatment=label, key=dict(zip("xyzw", light)))
                    if actual != label:
                        with self.assertRaisesRegex(ValueError, "reach the renderer"):
                            watch.observed_study(row, look, "")
                    else:
                        watch.observed_study(row, look, "")
                        row["key"] = {k: -v for k, v in row["key"].items()}
                        watch.observed_study(row, look, "")
        with self.assertRaises(ValueError):
            watch.checked_study(json.dumps(dict(args, sky="Low", receiver=1)).encode())
        # Cloud redistributes one daylight key before any film or grading.
        # Guard the loaded light independently of sky labels and post EV.
        for name in ("Overcast", "Rain"):
            wet = name == "Rain"
            look = watch.checked_study(json.dumps(dict(args, sky=name)).encode())
            row = dict(measured, treatment=name, key=dict(zip("xyzw", rays["Day"])),
                       climate=dict(zip("xyzw", (1,1,0,0) if wet else empty)),
                       rainVertices=110592 if wet else 0, cloud=1, bank=.16,
                       weatherEV=-.25 if wet else 0, sun=measured["sun"]*.73)
            watch.observed_study(row, look, "")
            for drift in (dict(sun=row["sun"]/2), dict(sun=measured["sun"]), dict(weatherEV=.25)):
                with self.subTest(sky=name, drift=drift), self.assertRaisesRegex(ValueError, "reach the renderer"):
                    watch.observed_study(dict(row, **drift), look, "")


    # A relabelled or misplaced visual treatment could win at another site.
    # Check all families, the edge wrap and refusals before reserving a player.
    def test_regional_survey_at_fixed_points(self):
        import watch
        args = dict(schema=2, sky="Day", heath=[0]*4, grove=[0]*4, succession=0, receiver=0)
        blank = dict.fromkeys("xyzw",0)
        row = dict(study="a"*64, treatment="Day", receiver=0, succession=0, heath=blank, grove=blank,
                   climate=blank, rainVertices=0, cloud=0, bank=.08, weatherEV=0, sun=3.76,
                   key=dict(zip("xyzw",(-.065769323,.931794727,-.215121763,-.284878237))))
        def study(turns,**kwargs):
            return watch.checked_study(json.dumps({**args, "turns":turns, **kwargs}).encode())
        for x,z,anchor in [(299,1062,[1,-1,0]),(-258,1078,[-1,0,1]),(136,449.5,[-1,0,1])]:
            for turn in ([1]*4, [2]*4, [3]*4, [1,3,1,2]):
                look = study(turn)
                actual = dict(row,centre=dict(x=x,z=z),turns=dict(zip("xyzw",turn)),
                              region=dict(zip("xyzw",[anchor[t-1] for t in turn])))
                watch.observed_study(actual,look,row["study"])
                for name in ("turns","region"):
                    bad = dict(actual[name])
                    bad["z"] = (2 if bad["z"]==1 else 1) if name=="turns" else (1 if not bad["z"] else 0)
                    with self.assertRaisesRegex(ValueError,"region"):
                        watch.observed_study({**actual,name:bad},look,row["study"])
        for invalid in (None,0,[],[1,2,3],[1]*5,[0]*4,[-1]*4,[True]*4,[2.5]*4,[4]*4):
            with self.assertRaises(ValueError):
                study(invalid)
        for change in (dict(receiver=2),dict(succession=.5),dict(grove=[1]*4),
                       dict(heath=[1]*4),dict(groveAlternatives=[])):
            with self.assertRaises(ValueError):
                study([1]*4,**change)
        # Interpolation on both sides of the cyclic seam must be continuous.
        from math import isfinite
        for turn in (1,2,3):
            values = [watch.study_region(turn,k*.25,500) for k in range(-5600,5601)]
            self.assertTrue(all(isfinite(v) and -1<=v<=1 for v in values))
            self.assertEqual((min(values),max(values)),(-1,1))
            self.assertLess(max(abs(a-b) for a,b in zip(values,values[1:])),.025)


class ExperimentTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.directory = Path(temp.name)
        self.input = self.directory/"trial.json"
        self.cmd = []
        self.env = {"CROSSING_EXPERIMENT": str(self.input)}

    def prepare(self, resource="player", **settings):
        self.input.write_text(json.dumps(dict(version=1) | settings))
        return experiment.prepare(self.cmd, self.env, self.directory, resource)

    def test_refuse_invalid_options_and_wrong_resources(self):
        for settings in ({"plants":"compute"}, {"plants":"reference", "upload":"mapped"},
                         {"plants":"resident", "upload":"setdata"},
                         {"local":{}}, {"local":{"qualityFloor":True}}, {"local":{"x\ny":1}},
                         {"local":{"qualityFloor":-1}}, {"local":{"workload":2},"workload":"memory"},
                         {"opaque":"full"}, {"arm":"temporal","mask":"on","opaque":"2x"},
                         {"arm":"interpolation","mask":"on","opaque":"full"},
                         {"arm":"native","mask":"off","opaque":"full"},
                         {"issue":"verify","device":"verify"}, {"walkers":"reference"}, {"walkers":1}, {"walkers":"Shared"},
                         {"instrumentation":"metal"}, {"traces":"-logFile"}, {}, {"version":"1"}):
            with self.subTest(settings=settings), self.assertRaises(ValueError):
                self.env["CROSSING_EXPERIMENT"] = str(self.input)
                self.prepare(**settings)
        with self.assertRaises(ValueError):
            experiment.decode(b'{"version":1,"wear":"full","wear":"region"}')
        with self.assertRaises(ValueError):
            self.env.update(CROSSING_EXPERIMENT=str(self.input), CROSSING_FULL_WEAR="1")
            self.prepare(wear="region")
        self.assertEqual(self.cmd, [])

    # Watch owns this fast admission check. MatchLibrary still validates the
    # decoded archive in the player. Revisit with changes to Describe or the
    # scenario replay receipt. An in-tick stop cannot prove the final outcome.
    def test_issue_admission_uses_archive_end_before_reserving_a_player(self):
        import watch
        import positions
        replay = self.directory/"game.rcm"
        replay.write_bytes(b"synthetic same-tick concession")
        source = watch.digest(replay)
        self.input.write_text(json.dumps(dict(version=1, issue="verify")))
        signature = "a"*64
        survey = dict(BoardCode="88888888", SurveyStamp="0123456789ABCDEF")

        def receipt(applied, winner, solo=False):
            return dict(Tick=7, Applied=applied, fingerprint=signature if applied == 2 else "b"*64,
                        cursor=dict(tick=7, first=1, last=2, applied=applied, inputs=applied-1,
                                    sourceSha256=source, pov=0, actors={}),
                        original=dict(EndTick=7, InputCount=2, FinalFingerprint=signature,
                                      Staged=False, arena="Ridge", Solo=solo, **survey),
                        observations=dict(Tick=7, Winner=winner, **survey))

        def bind(folder, request, digest, *_):
            plan = watch.stops.prepare(json.loads(request.read_bytes()), digest)
            (folder/"request.json").write_bytes(request.read_bytes())
            (folder/"sequence.json").write_bytes(experiment.canonical(plan))
            return plan

        def attempt(key, cursor, known=None, *, dry=True):
            folder = self.directory/key
            plan = self.directory/(key+".json")
            plan.write_text(json.dumps(dict(version=1, expected=["here"], shots=[
                dict(name="here", action="seek", cursor=cursor, camera="home")])))
            args = watch.parse_case(["--output", str(folder), "--sequence", str(plan),
                                     "--replay", str(folder/".."/replay.name)] + (["--dry-run"] if dry else []))
            with patch.dict(os.environ, CROSSING_EXPERIMENT=str(self.input)), patch.object(watch.stops, "bind", bind):
                watch.prepare_case(args, folder, source, None, known)

        with patch.object(positions, "run_batch") as inspect, patch.object(positions, "output") as output:
            for part in ("original", "observations"):
                incomplete = receipt(2, 0)
                del incomplete[part]["SurveyStamp"]
                with self.assertRaisesRegex(ValueError, "Malformed survey stamp"):
                    attempt("missing-stamp-"+part, incomplete)
            changed = receipt(2, 0)
            changed["observations"]["SurveyStamp"] = "0123456689ABCDEE"  # Same folded label.
            with self.assertRaisesRegex(ValueError, "Inconsistent replay survey"):
                attempt("changed-geometry", changed)
            for dry in (True, False):
                with self.assertRaisesRegex(ValueError, "finished multiplayer"):
                    attempt("unfinished"+str(dry), receipt(2, -1), dry=dry)
            attempt("solo", receipt(2, -1, solo=True))
            finished, before = receipt(2, 0), receipt(1, -1)
            known = {}
            attempt("finished", finished, known)
            attempt("same-archive", before, known)
            with self.assertRaisesRegex(ValueError, "conflicting"):
                attempt("contradiction", receipt(2, 1), known)
            with self.assertRaisesRegex(ValueError, "Inconsistent"):
                attempt("wrong-fingerprint", dict(finished, fingerprint="c"*64))
            inspect.assert_not_called()
            output.return_value = finished
            known = {}
            attempt("partial", before, known)
            attempt("raw", before["cursor"], known)
            inspect.assert_called_once_with([], self.directory/"partial"/"issue-source",
                                            [dict(key="end", args=["replay", str(replay.resolve(strict=True))])])
            output.return_value = receipt(2, -1)
            with self.assertRaisesRegex(ValueError, "finished multiplayer"):
                attempt("partial-unfinished", before)
            output.return_value = before
            with self.assertRaisesRegex(ValueError, "Missing or conflicting"):
                attempt("still-partial", before)

    def test_issue_panel_binds_both_private_exports_to_the_last_seat(self):
        folder = self.directory
        stop = dict(name="here", tick=18, applied=4, pov=0, actor=23)
        record = b"local-copy"
        fingerprint = "AB"*32
        (folder/"sequence.json").write_text(json.dumps(dict(shots=[stop])))
        frame = dict(stop, authority=fingerprint, seats=experiment.participant_limits()[0], paired=True,
                     audience=False, contacts=[23], owners=[0], serial=1, events=[1])
        (folder/"frames.jsonl").write_text(json.dumps(frame))
        raw = self.prepare(issue="verify")
        self.assertEqual(self.cmd, ["-ridge-verify-issue"])
        a, b = "a"*32, "b"*32
        log = f"Issue panel verified tick=18 applied=4 viewer=0 capture={a} test={b} refused=unavailable"
        (folder/"unity.log").write_text(log)
        root = folder/"home"/"RidgeIssues"
        note = dict(version=1, tick=18, applied=4, inputs=0, checkpoint=17, viewer=0, replay=True, paused=True,
                    stock=9, rare=1, revision=1, eventSerial=1, events=[dict(serial=1)],
                    hasSeed=False, seed=0, inspected=23, selected=[],
                    contacts=[dict(id=23, seat=0, kind="Worker", x=20, y=5, health=100)], expectation="None",
                    description="Watch issue capture", sourceSha256=experiment.sha(record),
                    finalFingerprint=fingerprint.lower())
        steps = dict(version=3, tick=18, applied=4, perspective=0, actors={"subject": dict(id=23, seat=0)},
                     steps=[dict(expect={"view.Tick":18, "view.Stock":9, "view.Rare":1, "view.ConfigRevision":1,
                                         "subject.Health":100, "subject.X":20, "subject.Y":5})])
        for key in (a, b):
            dest = root/key
            dest.mkdir(parents=True)
            if key == b:
                note.update(expectation="Actor", description="Watch actor test")
                (dest/"steps.json").write_text(json.dumps(steps))
            (dest/"issue.json").write_text(json.dumps(note))
            (dest/"match.rcm").write_bytes(record)
        for invalid in ("", log+"\n"+log, log.replace("applied=4", "applied=3"), log.replace(b, a)):
            with self.assertRaises(ValueError):
                experiment.proof(folder, raw, invalid)
        for change in (dict(contacts=[]), dict(contacts=[23, 99]), dict(owners=[1]), dict(audience=True),
                       dict(pov=False), dict(events=[]), dict(serial=2)):
            (folder/"frames.jsonl").write_text(json.dumps(dict(frame, **change)))
            with self.assertRaises(ValueError):
                experiment.proof(folder, raw, log)
        (folder/"frames.jsonl").write_text(json.dumps(frame))
        _, maximum = experiment.participant_limits()
        def move(seat):
            (folder/"sequence.json").write_text(json.dumps(dict(shots=[dict(stop, pov=seat)])))
            (folder/"frames.jsonl").write_text(json.dumps(dict(frame, pov=seat, seats=maximum, paired=False)))
            for path in (root/a/"issue.json", root/b/"issue.json"):
                path.write_text(json.dumps(dict(json.loads(path.read_bytes()), viewer=seat)))
            (root/b/"steps.json").write_text(json.dumps(dict(steps, perspective=seat)))
            return log.replace("viewer=0", f"viewer={seat}")
        experiment.proof(folder, raw, move(maximum-1))
        with self.assertRaises(ValueError):
            experiment.proof(folder, raw, move(maximum))
        move(0)
        (folder/"frames.jsonl").write_text(json.dumps(frame))
        experiment.confirm(folder, raw)
        manifest = experiment.sha(raw)
        self.assertEqual(experiment.binding(folder, manifest)["factors"], {"issue":"verify"})
        with patch.object(experiment, "issue_reader", return_value="0"*64), self.assertRaisesRegex(ValueError, "reader"):
            experiment.binding(folder, manifest)
        for path in (root/a/"match.rcm", root/b/"steps.json", root/a/"issue.json"):
            saved = path.read_bytes()
            path.write_bytes(saved+b" ")
            with self.assertRaises(ValueError):
                experiment.binding(folder, manifest)
            path.write_bytes(saved)
        data = root/b/"steps.json"
        forged = dict(steps, steps=steps["steps"] + [dict(order={"action":"Pause"})])
        data.write_text(json.dumps(forged))
        with self.assertRaisesRegex(ValueError, "actor test"):
            experiment.proof(folder, raw, log)
        data.write_text(json.dumps(steps))
        for plan in (dict(shots=[stop], staged=True), dict(shots=[dict(stop, pov=-1)]),
                     dict(shots=[dict(stop, generation=1), stop])):
            (folder/"sequence.json").write_text(json.dumps(plan))
            with self.assertRaises(ValueError):
                experiment.binding(folder, manifest)
        with self.assertRaises(ValueError):
            experiment.decode(raw, timing=True)

    def test_walkers_require_one_nonempty_class_one_submission_of_the_requested_path(self):
        for name, flag, wrong in (("shared", "0", "procedural"), ("procedural", "1", "shared")):
            with self.subTest(name=name):
                folder = self.directory/name
                folder.mkdir()
                self.input.write_text(json.dumps(dict(version=1, walkers=name)))
                env = {"CROSSING_EXPERIMENT": str(self.input)}
                raw = experiment.prepare([], env, folder, "player")
                self.assertEqual(env, {"CROSSING_PROCEDURAL_WALKERS": flag})
                log = f"Ridge walker pose {name} class=1 instances=3\n"
                other = log.replace(name, wrong)
                for invalid in ("", other, log+other, log+log, log.replace("class=1","class=0"),
                                log.replace("class=1","class=2"), log.replace("=3","=0"),
                                log.replace("=3","=-1"), log.replace("=3","=3 fallback")):
                    with self.subTest(invalid=invalid), self.assertRaisesRegex(ValueError, "effective walkers"):
                        experiment.proof(folder, raw, invalid)
                (folder/"unity.log").write_text(log)
                experiment.confirm(folder, raw)
                manifest = experiment.sha(raw)
                self.assertEqual(experiment.binding(folder, manifest)["factors"], {"walkers":name})
                (folder/"unity.log").write_text(other)
                with self.assertRaisesRegex(ValueError, "Unverified Watch experiment"):
                    experiment.binding(folder, manifest)

    def test_inherited_walker_control_cannot_participate_in_an_experiment(self):
        self.env["CROSSING_PROCEDURAL_WALKERS"] = "1"
        with self.assertRaisesRegex(ValueError, "inherited factors"):
            self.prepare(wear="full")

    def test_measurement_binds_implicit_sync_and_refuses_drift(self):
        for mode in ("verify", "async"):
            self.env["CROSSING_EXPERIMENT"] = str(self.input)
            with self.assertRaisesRegex(ValueError, "Separate capture"):
                self.prepare("measure", readback=mode)
        self.env["CROSSING_EXPERIMENT"] = str(self.input)
        raw = self.prepare("measure", wear="full")
        self.assertEqual(self.env["CROSSING_READBACK"], "sync")
        self.assertEqual(raw, self.input.read_bytes())
        log = self.directory/"unity.log"
        for readback in ("", "Ridge readback async\n", "Ridge readback sync\nRidge readback verify\n"):
            log.write_text("Ridge ground wear full updates\n"+readback)
            with self.assertRaisesRegex(ValueError, "effective readback"):
                experiment.confirm(self.directory, raw, timing=True)
        log.write_text("Ridge ground wear full updates\nRidge readback sync\n")
        experiment.confirm(self.directory, raw, timing=True)
        claim = experiment.binding(self.directory, experiment.sha(raw))
        self.assertEqual(claim["factors"], {"wear":"full", "readback":"sync"})
        (self.directory/"readback.jsonl").write_text("{}\n")
        with self.assertRaisesRegex(ValueError, "effective readback"):
            experiment.binding(self.directory, experiment.sha(raw))

    def test_device_check_requires_the_whole_panel_outside_timing(self):
        with self.assertRaisesRegex(ValueError, "Admin checks"):
            self.prepare("measure",device="verify")
        self.env["CROSSING_EXPERIMENT"]=str(self.input)
        raw = self.prepare(device="verify")
        self.assertEqual(self.cmd, ["-ridge-verify-device"])
        (self.directory/"local-effective.txt").write_text("qualityFloor=75\nworkload=0\n")
        good = "Device panel verified 2 fields\n"
        self.assertEqual(experiment.proof(self.directory,raw,good)[0], {"device":"verify"})
        for missing in ("",good+good,good.replace("2","1")):
            with self.assertRaises(ValueError):
                experiment.proof(self.directory,raw,missing)
        (self.directory/"unity.log").write_text(good)
        experiment.confirm(self.directory, raw)
        manifest = experiment.sha(raw)
        row = dict(effective=experiment.binding(self.directory, manifest)["effective"])
        batch = dict(complete=True, experiment=manifest)
        self.assertTrue(experiment.retained(self.directory, batch, row)["pinned"])
        profile = self.directory/"local-effective.txt"
        profile.write_text("qualityFloor=80\nworkload=0\n")
        with self.assertRaisesRegex(ValueError, "changed Watch experiment"):
            experiment.retained(self.directory, batch, row)
        profile.write_text("qualityFloor=75\nqualityFloor=75\n")
        with self.assertRaisesRegex(ValueError, "Malformed local receipt"):
            experiment.retained(self.directory, batch, row)

    def test_local_overrides_use_the_actual_player_profile(self):
        raw = self.prepare(local={"qualityFloor":90, "defaultPitch":3200})
        request = self.directory/"local-request.txt"
        effective = self.directory/"local-effective.txt"
        self.assertEqual(self.cmd, ["-ridge-local-settings", str(request.resolve())])
        self.assertEqual(request.read_bytes(), b"defaultPitch=3200\nqualityFloor=90\n")
        for bad in ("qualityFloor=90\n", "qualityFloor=75\ndefaultPitch=3200\n",
                    "qualityFloor=90\ndefaultPitch=3200\nqualityFloor=90\n"):
            effective.write_text(bad)
            with self.assertRaises(ValueError):
                experiment.proof(self.directory, raw, "")
        (self.directory/"unity.log").write_text("captured\n")
        effective.write_text("qualityFloor=90\nworkload=0\ndefaultPitch=3200\n")
        experiment.confirm(self.directory, raw)
        digest = experiment.sha(raw)
        first = experiment.binding(self.directory, digest)
        effective.write_text("qualityFloor=90\nworkload=2\ndefaultPitch=3200\n")
        self.assertNotEqual(first["effective"], experiment.binding(self.directory, digest)["effective"])
        effective.write_text("qualityFloor=89\nworkload=0\ndefaultPitch=3200\n")
        with self.assertRaisesRegex(ValueError, "effective local"):
            experiment.binding(self.directory, digest)
        request.write_bytes(b"qualityFloor=89\n")
        with self.assertRaisesRegex(ValueError, "Changed local input"):
            experiment.binding(self.directory, digest)

    def test_workload_must_match_the_local_profile_when_both_are_observed(self):
        raw = self.prepare(workload="adaptive", device="verify")
        (self.directory/"unity.log").write_text(
            "Ridge workload adaptive=True memory=False\nDevice panel verified 2 fields\n")
        profile = self.directory/"local-effective.txt"
        profile.write_text("workload=1\nthermalHigh=2\n")
        experiment.confirm(self.directory, raw)
        claim = experiment.binding(self.directory, experiment.sha(raw))
        self.assertEqual(claim["fixed"], experiment.sha(experiment.canonical(dict(thermalHigh=2))))
        profile.write_text("workload=0\nthermalHigh=2\n")
        with self.assertRaisesRegex(ValueError, "Conflicting local workload"):
            experiment.binding(self.directory, experiment.sha(raw))

    def test_single_plant_path_rejects_controls_before_capture(self):
        # No experiment can switch the camera-routing implementation.
        for key in ("plants","upload"):
            with self.subTest(key=key), self.assertRaises(ValueError):
                experiment.decode(json.dumps({"version":1,key:"direct","wear":"region"}))
        for key in ("CROSSING_PLANT_DRAWS","CROSSING_PLANT_UPLOAD"):
            for value in ("","direct"):
                with self.subTest(key=key,value=value),self.assertRaisesRegex(ValueError,"retired plant"):
                    self.env={"CROSSING_EXPERIMENT":str(self.input),key:value}
                    self.prepare(traces="mesh")

    def test_routed_plant_evidence_reconciles_batches_and_completion(self):
        self.assertEqual(experiment.routed_plants(ROUTED_PLANTS),
                         dict(path="routed",plans={"direct":1},indexedMain=0,indexedMirror=0,viewerRows=2,probeRows=1,passes=1,emptyPasses=0))
        for old,new in (("plant path routed","plant path other"),("indexed=0","indexed=1"),
                        ("direct=2","direct=0"),("probes=1","probes=2"),("PUBLIC BOUNDS","OMITTED"),
                        ("PLANTS PACKED","OMITTED"),("submittedRows=2","submittedRows=1"),
                        ("catalogueRows=0","catalogueRows=3"),("allocatedPoseBytes=128","allocatedPoseBytes=64"),
                        ("directOnly=1","directOnly=9"),("mirror=True","mirror=False"),
                        ("rows=1 batches=1","rows=1 batches=0"),("indices=3 casters=0","indices=0 casters=0"),
                        ("faces=3,0,0,0,0,0","faces=0,0,0,0,0,0"),("shadowRows=0","shadowRows=1"),
                        (" reflectedCasterIndices=0",""),("directColorIndices=3","directColorIndices=0"),
                        ("pending=0","pending=1"),("errors=0","errors=1"),
                        ("Plant completion","Plant BRG groups=1\nPlant completion"),
                        ("Plant completion","Plant draws Unknown\nPlant completion")):
            with self.subTest(old=old),self.assertRaises(ValueError):
                self.assertIn(old,ROUTED_PLANTS)
                experiment.routed_plants(ROUTED_PLANTS.replace(old,new))
        with self.assertRaises(ValueError):
            experiment.routed_plants(ROUTED_PLANTS*2)
        # A stop can face bare water. A public probe cannot earn viewer credit.
        zero = ROUTED_PLANTS.replace("direct=2","direct=0").replace("rows=3 batches=1 indices=9 casters=3 faces=12",
                "rows=0 batches=0 indices=0 casters=0 faces=0").replace("components=2 directOnly=1 reflectedOnly=1",
                "components=0 directOnly=0 reflectedOnly=0").replace("rejectedAfterSelection=1","rejectedAfterSelection=0")
        zero = zero.replace("submittedRows=2 draws=2","submittedRows=0 draws=0").replace("rows=2 batches=2","rows=0 batches=0")
        zero = zero.replace("indices=6 caster","indices=0 caster").replace("casterIndices=3","casterIndices=0").replace("casters=3","casters=0")
        zero = zero.replace("ColorIndices=3","ColorIndices=0").replace("CasterIndices=3","CasterIndices=0")
        self.assertEqual(experiment.routed_plants(zero),
                         dict(path="routed",plans={"direct":1},indexedMain=0,indexedMirror=0,viewerRows=0,probeRows=1,passes=1,emptyPasses=1))

    def test_single_lens_plant_traffic_is_exclusive_and_retired(self):
        mixed=ROUTED_PLANTS.replace("indexedMirror=0 plan=direct","indexedMirror=1 plan=indexed").replace(
            "indexed=0 direct=2","indexed=1 direct=1")
        observed=experiment.routed_plants(mixed)
        self.assertEqual((observed["indexedMain"],observed["indexedMirror"],observed["viewerRows"]),(0,1,2))
        self.assertEqual(observed["plans"],{"indexed":1})
        # Every accepted viewer claim owns a separate completion tail.
        first=mixed.index("PILOT PLANTS sites=")
        end=mixed.index("Ridge plant submissions")
        twice=(mixed[:end]+mixed[first:]).replace("indexed=1 direct=1","indexed=2 direct=2")
        with self.assertRaises(ValueError):
            experiment.routed_plants(twice)
        self.assertEqual(experiment.routed_plants(twice.replace("fences=0","fences=1"))["plans"],{"indexed":2})
        with self.assertRaises(ValueError):
            experiment.routed_plants(ROUTED_PLANTS.replace("plan=direct","plan=retiring"))
        for reason in ("lobby","pressure","size","unavailable","busy"):
            status=experiment.routed_plants(ROUTED_PLANTS.replace("plan=direct","plan="+reason))
            self.assertEqual(status["plans"],{reason:1})
            self.assertEqual(status["indexedMain"]+status["indexedMirror"],0)
        for old,new in (("indexedMirror=1","indexedMirror=2"),("plan=indexed","plan=direct"),
                        ("direct=1","direct=2"),("indexed=1","indexed=0"),("readbacks=1","readbacks=0"),
                        ("indexedMain=0","indexedMain=1"),("pending=0","pending=1"),
                        ("reflectedOnly=1","reflectedOnly=0"),("casters=3 allocated","casters=6 allocated")):
            self.assertIn(old,mixed)
            with self.subTest(rejected=new),self.assertRaises(ValueError):
                experiment.routed_plants(mixed.replace(old,new))

    def test_exact_launch_and_refuse_fallback(self):
        raw = self.prepare(traces="graph", visibility="shared", wear="full")
        self.assertEqual(self.cmd, ["-ridgeTraceGraph"])
        log = ("Ridge trace mesh True\nRidge trace alternative RidgeTraceGraph\n"
               "Ridge ground wear full updates\nRidge visibility shared RG16\n")
        for bad in (log.replace("mesh True","mesh False"), log.replace("Graph","Particles"),
                    log+"Ridge visibility separate RGBA32 overlay\n"):
            with self.subTest(log=bad), self.assertRaises(ValueError):
                experiment.proof(self.directory, raw, bad)
        (self.directory/"unity.log").write_text(log)
        experiment.confirm(self.directory, raw)
        verified = json.loads((self.directory/"effective.json").read_bytes())
        self.assertEqual(verified["observed"], experiment.decode(raw))
        (self.directory/"experiment.json").write_bytes(raw+b"\n")
        with self.assertRaises(ValueError):
            experiment.proof(self.directory, raw, log)

    def test_ordinary_trace_batch_is_also_the_unforced_control(self):
        raw = self.prepare(traces="mesh", workload="both")
        self.assertEqual(self.cmd, ["-ridge-workload","both"])
        log = "Ridge trace mesh True\nRidge workload adaptive=True memory=True\n"
        profile = self.directory/"local-effective.txt"
        profile.write_text("workload=3\ndynamicResolution=1\n")
        self.assertEqual(experiment.proof(self.directory,raw,log)[0], experiment.decode(raw))
        with self.assertRaises(ValueError):
            experiment.proof(self.directory,raw,log.replace("memory=True","memory=False"))
        (self.directory/"unity.log").write_text(log)
        experiment.confirm(self.directory, raw)
        binding = experiment.binding(self.directory, experiment.sha(raw))
        self.assertEqual(binding["fixed"], experiment.sha(experiment.canonical(dict(dynamicResolution=1))))
        profile.write_text("workload=1\ndynamicResolution=1\n")
        with self.assertRaisesRegex(ValueError, "workload"):
            experiment.proof(self.directory, raw, log)

    def test_line_reference_requires_a_diagnostic_override(self):
        raw = self.prepare(traces="line")
        self.assertEqual(self.cmd, ["-ridgeLineTracers"])
        with self.assertRaises(ValueError):
            experiment.proof(self.directory,raw,"Ridge trace mesh True\n")

    def test_gpu_instrumentation_requires_an_actual_completed_buffer(self):
        import watch_graphics
        raw = self.prepare("measure", instrumentation="metal")
        (self.directory/"gpu-info.json").write_text(json.dumps(dict(api="Metal", plugin="IUnityGraphicsMetalV2",
                                                                   events=1)))
        markers = self.directory/"metal.csv"
        header = ",".join(watch_graphics.CLOCK_COLUMNS) + "\n"
        markers.write_text(header)
        with self.assertRaises(experiment.feature_evidence.InvalidExperiment) as failure:
            experiment.proof(self.directory, raw, "Ridge readback sync\n", timing=True)
        self.assertEqual(failure.exception.classification, "inconclusive")
        event = dict.fromkeys(watch_graphics.CLOCK_COLUMNS, 1)
        event.update(phase=4, status=4, error=0, gpuStart=2, gpuEnd=3, complete=4)
        markers.write_text(header + ",".join(map(str, event.values())) + "\n")
        self.assertEqual(experiment.proof(self.directory, raw, "Ridge readback sync\n", timing=True)[0]["instrumentation"], "metal")

    def test_temporal_agreement(self):
        from test_watch import NATIVE
        config = dict(version=1, arm="combined", mask="on", opaque="full")
        self.input.write_text(json.dumps(config))
        with self.assertRaisesRegex(ValueError, "reference resolution"):
            experiment.prepare(self.cmd, dict(self.env), self.directory, "gpu", NATIVE)
        self.assertFalse((self.directory/"experiment.json").exists())
        raw = self.prepare("gpu", arm="combined", mask="on", opaque="full")
        (self.directory/"metal").mkdir()
        p = self.directory/"metal/evidence.jsonl"
        row = dict(arm="combined", opaque="full", reset=True, requested=True, produced=True, contextMask=True,
                   sequence=1, generation=1, pov=0, tick=10, action="seek", submitted=0, eventState="reset",
                   candidateSha="", candidateLinearSha="")
        p.write_text(json.dumps(row))
        self.assertEqual(experiment.proof(self.directory, raw, "")[0], experiment.decode(raw))
        p.write_text(json.dumps(dict(row, contextMask=False)))
        with self.assertRaises(ValueError):
            experiment.proof(self.directory, raw, "")

    def capture(self, folder, mode):
        frame = dict(name="west", frame=61, frameSha256="ab"*32, pixelsSha256="cd"*32)
        (folder/"frames.jsonl").write_text(json.dumps(frame))
        (folder/"sequence.json").write_text(json.dumps(dict(resolution=[1440,900], shots=[dict(name="west", action="seek")])))
        audit = dict(frame, mode=mode, published=65, generation=1, width=1440, height=900,
                     format="R8G8B8A8_SRGB", controlFrame=frame["frameSha256"] if mode=="verify" else "",
                     controlPixels=frame["pixelsSha256"] if mode=="verify" else "")
        (folder/"readback.jsonl").write_text(json.dumps(audit))
        return audit

    def test_readback_bound_to_rendered_frames(self):
        raw = self.prepare(readback="async", ground="mip1")
        entry = self.capture(self.directory, "async")
        audit = self.directory/"readback.jsonl"
        text = "Ridge readback async\nPublic ground submitted 1024x810\nGround mip 1 RGBA8\n"
        self.assertEqual(experiment.proof(self.directory, raw, text)[0], experiment.decode(raw))
        for field, bad in dict(frame=60, published=60, generation=2, width=1, height=0, format="sRGB",
                               name="east", mode="verify", controlFrame=entry["frameSha256"],
                               frameSha256="00"*32, pixelsSha256="00"*32).items():
            with self.subTest(field=field), self.assertRaisesRegex(ValueError, "readback"):
                audit.write_text(json.dumps(dict(entry, **{field:bad})))
                experiment.proof(self.directory, raw, text)
        control = self.capture(self.directory, "verify")
        for field in ("controlFrame", "controlPixels"):
            audit.write_text(json.dumps(dict(control, **{field:""})))
            self.assertFalse(experiment.readback_matches(self.directory, "Ridge readback verify", "verify"))

    def test_functional_verify_readback_and_explicit_timing_control(self):
        for resource, mode in (("player", "verify"), ("measure", "sync")):
            with self.subTest(resource=resource):
                folder = self.directory/mode
                folder.mkdir()
                self.input.write_text(json.dumps(dict(version=1, readback=mode)))
                env = {"CROSSING_EXPERIMENT": str(self.input)}
                raw = experiment.prepare([], env, folder, resource)
                self.assertEqual(env["CROSSING_READBACK"], mode)
                (folder/"unity.log").write_text(f"Ridge readback {mode}\n")
                if mode == "verify":
                    self.capture(folder, mode)
                experiment.confirm(folder, raw, timing=resource == "measure")
                claim = experiment.binding(folder, experiment.sha(raw))
                self.assertEqual(claim["factors"], {"readback":mode})
