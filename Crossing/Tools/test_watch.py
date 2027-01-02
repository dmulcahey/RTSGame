"""Fabricated controls for the offscreen analyzer. These are not game measurements."""
from contextlib import redirect_stderr, redirect_stdout
import io
import json
import os
import runpy
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

from PIL import Image

import watch
import watch_defaults
from test_feature_evidence import BATCH
from test_watch_experiment import ROUTED_PLANTS


def native_startup():
    count = os.getenv("MERIDIAN_JOB_WORKERS", "1")
    return (f"JobSystem: Creating JobQueue using job-worker-count value {count}\n"
            "GfxDevice: creating device client; kGfxThreadingModeClientWorkerNativeJobs\n"
            f"Watch runtime backend=IL2CPP device=Metal graphics=NativeGraphicsJobs workers={count}\n" + BATCH + ROUTED_PLANTS)


QUIET = ("Watch combatAudio requested=disabled started=False status=disabled reason=fixed-control "
         "rate=0 channels=0 pulls=0 samples=0 peak=0 voices=0 plays=0 nearby=0 full=0 "
         "maxPlaying=0 maxMixed=0 signalPulls=0 overlapPulls=0 cues=0 sitePlays=0 trace=False "
         "isolated=False sourcePulls=0 listenerPulls=0\n")
SIGNAL = ("Watch combatAudio requested=offline started=True status=signal reason=none "
          "rate=48000 channels=2 pulls=124 samples=182272 peak=0.13 voices=6 plays=9 nearby=2 full=1 "
          "maxPlaying=5 maxMixed=5 signalPulls=25 overlapPulls=2 cues=7 sitePlays=1 trace=False "
          "isolated=True sourcePulls=27 listenerPulls=26\n")
POOL = ("Watch combatPool generations=1 combatGates=31 siteGates=1 retiredGates=0 unboundGates=0 "
        "mutedGates=0 mutedPulls=0 violations=0\n")
RETIRED = "Watch combatRetired generation=3 seat=0 index=124\n"
PATHS = "Ridge visibility shared RG16\nRidge trace mesh True\nRidge ground wear region copies\n"
TEST_DRAWS = 13  # Synthetic public survey with its own offered pairs.
NATIVE = (3472, 2266)  # Step 1 target. A workload input, never a device capability.


def scene_log(size):
    width, height = size
    return ("Watch camera target R16G16B16A16_SFloat, Linear space\n"
            f"Watch scene requested=1 scale=1 width={width} height={height} format=R16G16B16A16_SFloat generation=1\n")


def walker_snapshot(frames, session, busy=0):
    """One family, one lens, three levels. Counters include every prior cycle."""
    return dict(Mode="production", Errors=0, Pending=0, Session=session if frames else 0, Sequence=frames,
                RepeatedFallbacks=0, MainRendered=0, MirrorRendered=0,
                Families=[dict(Id=key, Primary=n, Mirror=0, Rows=4*n, Levels=3 if n else 0,
                               RedrawPrimary=0, RedrawMirror=0, RedrawRows=0) for key, n in
                          (("WorkerCU", frames), ("WorkerFS", 0), ("WalkerCU", 0), ("WalkerFS", 0),
                           ("PatrolCU", 0), ("HeavyCU", 0), ("HeavyFS", 0))],
                Frames=frames, Enrolled=4*frames, Commands=6*frames, Dispatches=3*frames, Fallbacks=busy, Busy=busy,
                NativeSelections=4*frames, NativeMirrors=2 if frames else 0, ReleasedMirrors=0,
                NativeRows=8*frames, NativeDirtyRows=4*frames, DensePublishes=frames, DenseExtraRows=0,
                SparsePublishes=0, StablePublishes=frames, DirtyRanges=frames, BytesCopied=256*frames,
                BytesUploaded=256*frames, BytesRead=4*frames, Interpolated=frames, Readbacks=frames, Fences=0,
                UploadStrategy="Scatter", ClockFrequency=10000000, InputSeeds=2 if frames else 0,
                DenseExtraBytes=0, DenseTrimmedBytes=0, DenseSplits=0, DenseInteriorBytes=0,
                SharedPublishes=0, SharedInputBytes=0, MergedRanges=0, MergeExtraBytes=0, StagingMisses=0,
                PoseCalls=0, SweepCalls=frames, PoseBytes=0, SweepBytes=256*frames,
                PatchDispatches=0, PatchRows=0, PatchCopyBytes=0, PatchIndexBytes=0, PatchObserved=0,
                PatchCompletedPages=0, PatchObservedTicks=0, PlanTicks=frames, CopyTicks=frames,
                AcquireTicks=frames, SetDataTicks=frames, PatchTicks=0,
                RetainedPoses=0, RetainedSelections=0, RetainedInputRows=0, RetainedInputFrames=0,
                RedrawFrames=0, RedrawRows=0,
                RepeatedFrames=0, RepeatedSelections=0, RepeatedEnrolled=0, RepeatedInterpolated=0,
                RepeatedInversesReused=0, RepeatedPoseBytes=0, RepeatedSweepBytes=0, RepeatedStablePublishes=0,
                RepeatedDirtyRows=0, RepeatedDenseExtraBytes=0, RepeatedDenseTrimmedBytes=0,
                Waits=0, PageMarkers=frames, TailMarkers=frames, LateInvalidations=0, Witnesses=0,
                PositionMismatches=0, VerifiedPositions=0)


class HeldInputTests(unittest.TestCase):
    def test_retained_slots_are_not_enrollment_or_busy_attempts(self):
        # One successful retained prefix has four slots, two selected
        # actors and two stable columns. Neither requires a concurrent reader.
        from watch_graphics import residency
        start = dict(walker_snapshot(1, 1), Enrolled=2)
        held = dict(start, Frames=2, Sequence=2, Enrolled=4, NativeRows=16, NativeSelections=8,
                    Readbacks=2, PageMarkers=2, TailMarkers=2, BytesRead=8, StablePublishes=3,
                    RepeatedFrames=1, RepeatedSelections=4, RepeatedEnrolled=2, RepeatedInversesReused=2,
                    RepeatedStablePublishes=2, RetainedPoses=4, RetainedSelections=4,
                    RetainedInputRows=4, RetainedInputFrames=1)
        # Stable uploads alone are insufficient proof of skipped formation.
        rebuilt = dict(held, RetainedInputFrames=0, RetainedInputRows=0)
        busy = dict(held, Busy=1, Fallbacks=1, NativeSelections=12, RepeatedSelections=8,
                    RetainedSelections=8, RetainedPoses=8)
        for key, value in (("RetainedInputFrames",0), ("RetainedInputFrames",2), ("RetainedInputRows",0),
                           ("RetainedInputRows",3), ("RetainedInputRows",5), ("RetainedSelections",3), ("RetainedPoses",3),
                           ("RepeatedStablePublishes",1), ("RepeatedInversesReused",0), ("RepeatedInversesReused",1)):
            with self.subTest(key=key,value=value), self.assertRaises(ValueError):
                residency(dict(held, **{key:value}), start)
        with self.assertRaises(ValueError):
            residency(dict(busy,RetainedInputRows=8,RetainedInputFrames=2),held)
        with self.assertRaises(ValueError):
            residency(dict(held, Mode="omit", VerifiedPositions=8))
        for key in ("RetainedPoses","RetainedSelections","RetainedInputRows","RetainedInputFrames",
                    "RedrawFrames","RedrawRows"):
            with self.subTest(missing=key), self.assertRaises(ValueError):
                residency({k:v for k,v in rebuilt.items() if k!=key})
        self.assertEqual(residency(held,start)["RetainedInputRows"], 4)
        self.assertEqual(residency(rebuilt,start)["RetainedInputFrames"], 0)
        self.assertEqual(residency(busy,held)["RetainedInputRows"], 0)


def live_capture(folder, args, metadata):
    """Exercise the production command, environment and receipts with a synthetic subprocess."""
    opening = ""
    if not args.workload:
        fields = dict(pair.split("=") for pair in metadata.split())
        extra = f" pairedDraws={TEST_DRAWS}"
        if "requested" not in fields:
            extra = f" requested={fields['starts']}" + extra
        metadata = metadata.rstrip("\n") + extra
        fields = dict(pair.split("=") for pair in metadata.split())
        opening = (f"Watch openings pairedDraws={TEST_DRAWS} requested={fields['requested']} "
                   f"assigned={fields['starts']} stamp={fields['stamp']}\n")
    config = {k: v for k, v in vars(args).items() if k not in ("gpu", "timing")}
    (folder / "case.json").write_text(json.dumps(config))
    defaults = args.configuration == "defaults"
    width, height = args.width, args.height
    def fake_player(command, *, env, **kwargs):
        assert ("-noaudio" in command) != defaults
        assert env["CROSSING_WATCH_DEFAULTS"] == str(int(defaults))
        assert (env["CROSSING_WATCH_WIDTH"], env["CROSSING_WATCH_HEIGHT"]) == (str(width), str(height))
        assert env["HOME"] == str(folder / "home")
        for cycle in range(args.cycles + 1):
            snapshot = walker_snapshot(args.warmup_ticks + cycle*args.ticks, cycle + 1)
            (folder / f"walkers-{cycle}.json").write_text(json.dumps(snapshot))
        (folder / "player.txt").write_text(
            "Unity\nBuild\nModel\nDevice\nMetal\nHigh\n"
            f"vSync=0 target=60 size={width}x{height}\n{metadata}\ngraphics=NativeGraphicsJobs workers=1\ncpuTimerFrequency=1000\n")
        ordinary = ("hdr:0,pacing:0,quality:1,dynamicResolution:1,workload:3,cpuSteps:2,gpuSteps:3,"
                    "thermalSteps:3,trimMs:250")
        selected = ordinary if defaults else ordinary.replace("pacing:0", "pacing:60").replace("workload:3", "workload:0")
        device = (f"configuration={args.configuration} width={width} height={height} scale=1 fps=60 vsync=0 "
                  "high=True aa=SubpixelMorphologicalAntiAliasing dynamic=True profile=isolated input=none presentation=offscreen capture=linearFP16 "
                  f"settings={selected} locked=none\n")
        samples = ("frames=120 polls=7 cpu=90 gpu=80 thermal=5 memory=7 warning=7 power=2 lowPower=1 trims=0 "
                   "maxCpu=1 maxGpu=2 maxThermal=0 maxReclaim=0" if defaults else
                   "frames=0 polls=0 cpu=0 gpu=0 thermal=0 memory=0 warning=0 power=0 lowPower=0 trims=0 "
                   "maxCpu=0 maxGpu=0 maxThermal=0 maxReclaim=0")
        timing = ("fresh=105 missing=5 repeated=8 older=2 main=90 render=70 wait=60 waitExceedsMain=20 "
                  "gpu=85 gpuLongerThanReduction=1 gpuUnbounded=50 gpuConsistent=30 gpuContradictory=5 gpuInvalid=1"
                  if defaults else
                  "fresh=0 missing=0 repeated=0 older=0 main=0 render=0 wait=0 waitExceedsMain=0 "
                  "gpu=0 gpuLongerThanReduction=0 gpuUnbounded=0 gpuConsistent=0 gpuContradictory=0 gpuInvalid=0")
        (folder / "unity.log").write_text(native_startup() + PATHS +
            "Watch camera target R16G16B16A16_SFloat, Linear space\n"
            f"Watch profile defaults={ordinary} initial={selected} hdr=Auto target=60\n{opening}"
            f"Ridge workload adaptive={defaults} memory={defaults}\nWatch device phase=start {device}"
            f"Watch scene requested=1 scale=1 width={width} height={height} format=R16G16B16A16_SFloat generation=1\n"
            f"Watch device phase=end {device}Ridge workloadSamples {samples}\nRidge timing {timing}\n" + (SIGNAL if defaults else QUIET))
    with patch.dict(os.environ, {"CROSSING_WATCH_DEFAULTS": "stale"}, clear=True), \
            patch.object(watch.isolation, "slot"), patch.object(watch.isolation, "check"), \
            patch.object(watch, "player_backend", return_value="IL2CPP"), \
            patch.object(watch.isolation, "command", side_effect=fake_player):
        return watch.capture(args, folder, config, None, lambda: "arm64")


def field_trial_fixture(opening="a"*32, single_id="b"*32, group_id="e"*32, stress_open="d"*32,
                        stress_id="f"*32, digest="c"*64, single_frames=(7, 9),
                        crew_frames=tuple(range(1, 12)), pressure_frames=tuple(range(1, 12))):
    """Shared fabricated field-order trials reused by unit and live_result checks."""
    first = dict(unit=42, x=49000, y=3000, acceptedTick=18, sequence=1, pointerQueueMs=16,
                 inputAt=100, previewAt=101, receivedAt=107, startX=40000, startY=2000, heading=0)

    def cut(frame, tick, lens, sub=None):
        return dict(frame=frame, tick=tick, lensAt=lens, submission=frame if sub is None else sub,
                    distance=32, fov=50, grade=4,
                    eye=dict(x=0, y=4, z=1), rotation=dict(x=0, y=0, z=0, w=1))

    motion = dict(cut(single_frames[1], 19, 115, 9), beginAt=110, readAt=119, pixels="c"*64)
    ctrl = dict(opening=opening, id=single_id, fingerprint="D"*64, crew=2, orders=[first], inputTick=17,
                endTick=20, motion=motion, firstSequence=1, drainAt=99, motionAt=116, frequency=1000,
                openingTick=1, cutTick=0, visibleTraces=0, traceTick=0, pressureSha256="", pressureStaged=False,
                clickTraces=0, clickTraceTick=0, responseTraces=0, responseTraceTick=0,
                selectedUnit=42, select=dict(x=327, y=275), target=cut(single_frames[0], 17, 72, 7),
                width=1440, height=900, screenWidth=640, screenHeight=480, hudWidth=1440, hudHeight=900,
                hudPress=dict(x=713, y=600), capturedPress=dict(x=713, y=300), clickTolerance=6,
                queuedAt=89, capturedAt=90, ackAt=116, observedAt=109, press=dict(x=713, y=300),
                targetX=first["x"], targetY=first["y"])
    single = dict(first, id=ctrl["id"], fingerprint=ctrl["fingerprint"], endTick=20, movedTick=19,
                  acceptanceMs=7, movementMs=16)

    def crew_row(frames, row_id, open_id, **extra):
        row_motion = dict(cut(frames[8], 19, 115, 9), beginAt=110, readAt=119, pixels="c"*64)
        return dict(ctrl, id=row_id, opening=open_id, firstSequence=2, endTick=22, resumedTick=21,
                    selectedBefore=1, dragFrom=dict(x=320, y=270), dragTo=dict(x=694, y=300),
                    yard=dict(cut(frames[0], 10, 12, 1), eye=dict(x=-6, y=4, z=1)),
                    sweeping=dict(cut(frames[1], 11, 18, 2), eye=dict(x=-4, y=4, z=1)),
                    survey=cut(frames[2], 12, 30, 3), cutTick=12, click=cut(frames[3], 13, 40, 4),
                    down=cut(frames[4], 14, 50, 5), up=cut(frames[5], 15, 60, 6),
                    target=cut(frames[6], 16, 72, 7), delayed=cut(frames[7], 17, 94, 8), motion=row_motion,
                    orders=[first, dict(first, sequence=2, unit=43, x=48000)],
                    overview=dict(row_motion, frame=frames[9], submission=10, tick=20, beginAt=140, lensAt=142,
                                  readAt=145, distance=92, pixels="f"*64),
                    home=dict(row_motion, frame=frames[10], submission=11, tick=20, beginAt=155, lensAt=160,
                              readAt=170), **extra)

    crew = crew_row(crew_frames, group_id, opening)
    stress = crew_row(pressure_frames, stress_id, stress_open, openingTick=2, traceTick=16,
                      clickTraces=2, clickTraceTick=13, visibleTraces=1, pressureSha256=digest)
    return cut, first, motion, ctrl, single, crew, stress


class FreshMenuAdmission(unittest.TestCase):
    """Watch owns the one untimed menu exception. Run on changes to controls,
    census binding or scheduler routing. Private queue, fake sensors, no GPU."""
    def setUp(self):
        from workspace import SEAL
        temp = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        self.root = temp / "project"
        self.root.mkdir()
        self.enterContext(patch.dict(os.environ, {}, clear=True))
        self.enterContext(patch.object(watch, "ROOT", self.root))
        player = self.root / "Crossing/Builds/Diagnostics/The Crossing.app/Contents/MacOS/The Crossing"
        player.parents[3].mkdir(parents=True)
        self.enterContext(patch.object(watch, "PLAYER", player))
        self.seal = self.root / SEAL
        self.seal.write_bytes(b"fixture")
        census = self.root / "current1a.unitylog"
        census.write_bytes(b"synthetic Null log")
        source = watch.digest(self.seal)
        inputs = self.root / "census1.json"
        inputs.write_text(json.dumps(dict(seal=source)))
        done = self.root / "census1-completed.json"
        done.write_text(json.dumps(dict(input=watch.digest(inputs), source=source,
                                        proof={census.name: watch.digest(census)})))
        for path in (census, inputs, done):
            path.chmod(0o600)
        self.enterContext(patch.object(watch, "live_census", return_value=watch.digest(census)))
        self.folder = temp / "output"
        self.base = ["--output", str(self.folder), "--lobby", "--configuration", "defaults",
                     "--cycles", "1", "--ticks", "60", "--resolution", "1920", "1080"]
        self.desk = ["--live-desk", str(census)]
        self.fresh = self.base + self.desk + ["--fresh-menu"]

    def test_measured_desk_requires_guarded_exclusive_west(self):
        west = self.base + self.desk + ["--view","west","--seed","905595137","--desk-interval"]
        args = watch.parse_case(west)
        self.assertEqual(watch.resource_for(args), "measure")
        self.assertEqual(watch_defaults.controls(vars(args))["CROSSING_WATCH_DESK_INTERVAL"],"1")
        for request in (self.fresh+["--desk-interval"], self.base+["--desk-interval"],
                        west+["--timing"], west+["--no-record"], west+["--speed","2"],
                        west+["--resolution","1440","900"], west+["--view","east"]):
            with self.subTest(request=request), redirect_stderr(io.StringIO()), self.assertRaises((ValueError,SystemExit)):
                watch.parse_case(request)
        with patch.dict(os.environ, CROSSING_GPU_TAGS="1"), redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
            watch.parse_case(west)
        self.seal.write_bytes(b"changed source")
        with self.assertRaisesRegex(ValueError, "does not qualify"):
            watch.parse_case(west)

    def test_measured_desk_rechecks_user_sessions_and_internal_scale(self):
        args = watch.parse_case(self.base+self.desk+["--view","west","--seed","905595137","--desk-interval"])
        env = watch_defaults.controls({k:v for k,v in vars(args).items() if k not in ("gpu","timing")})
        with patch.object(watch.isolation,"check_live_desk") as verified, \
             patch.object(watch.isolation,"measurement_sessions") as blocked:
            for label in ("watch-start","watch-exit"):
                blocked.return_value = []
                watch.check_capture_session(label,args,env)
                verified.assert_called_with(label,env)
                for process in ("EpicWebHelper","EpicGamesLauncher"):
                    blocked.return_value = [process]
                    with self.assertRaisesRegex(ValueError,process):
                        watch.check_capture_session(label,args,env)
        _, scenes = watch_defaults.scene_targets(scene_log((1920,1080)),(1920,1080))
        device = dict(start=dict(high="True"),backend="IL2CPP",overrides={},scenes=scenes)
        watch.desk_native(device)
        for change in (dict(width=1440,height=810,scale=.75,requested=.75),dict(requested=.75),dict(height=1079)):
            with self.assertRaisesRegex(ValueError,"native desk"):
                watch.desk_native(dict(device,scenes=scenes+[dict(scenes[0],**change)]+scenes))

    def test_only_qualified_untimed_click(self):
        args = watch.parse_case(self.fresh)
        self.assertEqual(watch.resource_for(args), "player")
        self.assertEqual(watch.resource_for(watch.parse_case(self.base)), "measure")
        west = watch.parse_case(self.base + self.desk + ["--view", "west", "--seed", "905595137"])
        self.assertEqual(watch.resource_for(west), "measure")
        for flags in ("--timing", "--seed 123", "--view all", "--ticks 61", "--no-record", "--gpu"):
            with self.subTest(flags=flags), redirect_stderr(io.StringIO()), self.assertRaises((ValueError, SystemExit)):
                watch.parse_case(self.fresh + flags.split())
        for name in ("CROSSING_GPU_TAGS", "CROSSING_COMBAT_CUES", "CROSSING_WATCH_SEQUENCE",
                     "CROSSING_EXPERIMENT", "CROSSING_READBACK", "CROSSING_STAGE_DRAWS"):
            with self.subTest(name=name), patch.dict(os.environ, {name: "1"}), self.assertRaises(ValueError):
                watch.resource_for(args)
        self.seal.write_bytes(b"another source")
        with self.assertRaisesRegex(ValueError, "does not qualify"):
            watch.resource_for(args)

    def prepare_queue(self):
        from contextlib import nullcontext
        iso = watch.isolation
        args = watch.parse_case(self.fresh)
        config, plan = watch.prepare_case(args, self.folder, None, None)
        quiet = dict(ready=True, degraded=False, pressure_level=1, memory_free_pct=70,
                     used_mib=20000, compressed_growth_mib_s=0, swap_growth_mib_s=0,
                     cpu_busy_pct=5, gpu_busy_pct=5, disk_busy_pct=5)
        ps = f"{os.getpid()} {os.getppid()} /bin/watch"
        for key, value in (("ROOT", self.root), ("LOCK", self.root / "lock")):
            self.enterContext(patch.object(iso, key, value))
        for key, value in (("preflight", None), ("_workspace", nullcontext()),
                           ("load_profile", dict(resources={})), ("sample", quiet),
                           ("hardware", dict(cpu_count=18, memory_mib=49152)),
                           ("player_memory", dict(pressure=1, available_pct=70))):
            self.enterContext(patch.object(iso, key, return_value=value))
        scan = self.enterContext(patch.object(iso.subprocess, "check_output", return_value=ps))
        return iso, args, config, plan, scan

    def test_direct_menu_reservation_requires_current_case_through_spawn(self):
        iso, args, config, _, _ = self.prepare_queue()
        env = watch.player_environment(self.folder, config)
        env["CROSSING_METAL_WALKERS"] = "production"
        fake = {"CROSSING_WATCH_"+k:v for k,v in dict(
            FRESH_MENU="1", LIVE_DESK="1", CYCLES="0", LOBBY="1", RECORD="1",
            TICKS="999999", VIEW="invalid", SEED="42").items()}
        spawn = self.enterContext(patch.object(iso.subprocess, "Popen"))
        self.enterContext(redirect_stderr(io.StringIO()))
        with patch.object(iso, "_workspace") as attach:
            with self.assertRaises(RuntimeError), iso.slot("player", landscape=True, fresh_menu=fake):
                self.fail("Admitted a fabricated menu request")
            self.seal.write_bytes(b"stale source")
            with self.assertRaises(RuntimeError), iso.slot("player", landscape=True, fresh_menu=env):
                self.fail("Admitted a stale source")
            self.seal.write_bytes(b"fixture")
            attach.assert_not_called()
        with iso.slot("player", landscape=True, fresh_menu=env):
            iso.check_live_desk("watch-start", env)
            workers = os.environ["MERIDIAN_JOB_WORKERS"]
            env["MERIDIAN_JOB_WORKERS"] = workers
            command = watch_defaults.command(watch.PLAYER, args, self.folder/"unity.log")
            command.extend(["-job-worker-count", workers])
            def deny(controls, launch=command):
                with self.assertRaises(RuntimeError), iso.process(
                        launch, env=controls, cwd=watch.PLAYER.parents[3],
                        memory_trace=self.folder/"player-memory.jsonl"):
                    self.fail("Started after the request changed")
            deny({k:v for k,v in env.items() if k not in ("CROSSING_WATCH_LIVE_DESK","CROSSING_WATCH_FRESH_MENU")})
            deny(env, command + ["-nographics"])
            deny(dict(env, MERIDIAN_JOB_WORKERS="99"))
            for path in (self.seal, Path(args.live_census), self.folder/"case.json"):
                data = path.read_bytes()
                path.write_bytes(b"0")
                deny(env)
                path.write_bytes(data)
            iso.check_live_desk("watch-exit", env)
        spawn.assert_not_called()

    def test_capture_owns_full_gpu_and_checks_both_edges(self):
        iso, args, config, plan, scan = self.prepare_queue()

        class BeforeChild(Exception):
            pass

        def process_surveys():
            return sum(call.args == (["/bin/ps", "-axo", "pid=,ppid=,comm="],)
                       for call in scan.call_args_list)

        def check(*argv, env, **options):
            self.assertEqual(process_surveys(), 1)
            job = iso._authenticate()
            self.assertEqual((job["resource"], job["cost"][1:], job["limit"]), ("player", [15259, 1], 1))
            self.assertEqual(iso._desk_limit(job, iso.PLAYER_STOP_BYTES, env), 16_000_000_000)
            for changes in (dict(active=False), dict(pid=1), dict(project=[]), dict(fresh_menu=None),
                            dict(cost=[1.5, 15259, .125]), dict(trial="other")):
                with self.assertRaises(RuntimeError):
                    iso._desk_limit(dict(job, **changes), iso.PLAYER_STOP_BYTES, env)
            for key in ("CROSSING_WATCH_SEED", "CROSSING_WATCH_TIMING", "CROSSING_WATCH_VIEW"):
                with self.assertRaises(RuntimeError):
                    iso._desk_limit(job, iso.PLAYER_STOP_BYTES, dict(env, **{key:"changed"}))
            raise BeforeChild

        with patch.object(iso.subprocess, "Popen", side_effect=check), redirect_stderr(io.StringIO()), \
                self.assertRaises(BeforeChild):
            watch.capture(args, self.folder, config, plan, lambda: "arm64")
        # Boot metadata also uses check_output and is outside both process guards.
        self.assertEqual(process_surveys(), 2)
        with iso._registry() as state:
            self.assertEqual(state["jobs"], [])

    def test_cpu_peer_only_on_independent_project(self):
        iso = watch.isolation
        menu = dict(resource="player", active=False, landscape=True, limit=1,
                    project=[[1,2]], cost=[1.5,15259,1])
        peer = dict(resource="native", active=True, pid=51, ticket="peer", project=[[1,3]], cost=[1,1536,0])
        quiet = dict(ready=True, degraded=False, pressure_level=1, memory_free_pct=70,
                     used_mib=20000, compressed_growth_mib_s=0, swap_growth_mib_s=0,
                     cpu_busy_pct=5, gpu_busy_pct=5, disk_busy_pct=5)
        with patch.object(iso, "hardware", return_value=dict(cpu_count=18, memory_mib=49152)), \
                patch.object(iso, "sample", return_value=quiet):
            for change, reason in (({}, None), (dict(project=menu["project"]), "project in use"),
                                   (dict(resource="gpu", cost=[2,15259,.25]), "aggregate CPU, memory or GPU budget"),
                                   (dict(resource="measure"), "exclusive request ahead")):
                job = dict(menu)
                with tempfile.TemporaryFile() as lease:
                    self.assertEqual(iso._admit(dict(jobs=[dict(peer,**change),job]),job,lease,{}), reason)
                self.assertEqual(job["active"], reason is None)
        with patch.object(iso, "_registry") as registry, patch.dict(os.environ, MERIDIAN_TICKET="owner"), \
                patch.object(iso.subprocess, "check_output") as scan:
            registry.return_value.__enter__.return_value = dict(jobs=[peer])
            for pid, name, blocked in ((51, "CrossingServer", False), (52, "CrossingServer", True),
                                       (51, "The Crossing", True), (51, "Unity", True)):
                scan.return_value = f"{os.getpid()} {os.getppid()} /bin/watch\n99 {pid} /bin/{name}"
                self.assertEqual(bool(iso._other_blockers(trial=False, live_desk=True)), blocked)
            scan.return_value = ""
            with self.assertRaises(RuntimeError):
                iso._other_blockers(trial=False, live_desk=True)


class ReplayTests(unittest.TestCase):
    def test_pinned_worker_opening_is_bound_before_launch(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary).resolve()
            worker, destination = root/"worker", root/"watch"
            worker.mkdir(mode=0o700)
            destination.mkdir(mode=0o700)
            origins = root/"probe"/"openings"
            origins.mkdir(parents=True, mode=0o700)
            raw = b"synthetic probe origin"
            key = watch.stops.sha(raw).upper()
            state = "B"*64
            case = dict(seed=68231, compact=False, lobby=False, pairedDraws=16, requested=10, starts=10, west="FarShore",
                        scenario="live", fault="none", initialState=state, ticks=150)
            for name, data in (("case", case), ("opening", {"key":key}),
                               ("manifest", {"opening":key}), ("result", {"status":"passed"})):
                path = worker/(name+".json")
                path.write_text(json.dumps(data))
                path.chmod(0o600)
            origin = origins/key
            origin.write_bytes(raw)
            origin.chmod(0o600)
            command = ["--output",str(destination),"--same-opening",str(worker),
                       "--seed","68231","--starts","10","--ticks","150"]
            with patch.dict(os.environ, CROSSING_RECORD_DIR=str(root)):
                args = watch.parse_case(command)
                self.assertEqual((args.same_opening_sha256, args.initial_state,
                                  args.same_opening_starts, args.same_opening_paired_draws), (key, state, 10, 16))
                # A legitimately resolved pair (requested=10, assigned starts=13) binds on requested and retains exact assignment.
                changed = dict(case, starts=13)
                (worker/"case.json").write_text(json.dumps(changed))
                args = watch.parse_case(command)
                self.assertEqual((args.same_opening_sha256, args.initial_state,
                                  args.same_opening_starts, args.same_opening_paired_draws), (key, state, 13, 16))
                with self.assertRaises(SystemExit):
                    watch.parse_case([*command, "--landscape", str(destination/"lens.json")])
                for wrong_request in (11, 13):
                    args.starts = wrong_request
                    with self.subTest(wrong_request=wrong_request), self.assertRaisesRegex(ValueError, "inputs differ"):
                        watch.bind_opening(args, destination)
                args.starts = 16
                (worker/"case.json").write_text(json.dumps(dict(changed, requested=16)))
                with self.assertRaisesRegex(ValueError, "opening assignment"):
                    watch.bind_opening(args)
                args.starts = 10
                for bad in ({k:v for k,v in changed.items() if k!="requested"},
                            {k:v for k,v in changed.items() if k!="pairedDraws"},
                            {k:v for k,v in changed.items() if k!="starts"},
                            dict(changed, pairedDraws=0), dict(changed, starts=16),
                            dict(changed, starts=True), dict(changed, requested=True),
                            dict(changed, requested=-1), dict(changed, requested=16)):
                    (worker/"case.json").write_text(json.dumps(bad))
                    with self.subTest(bad=bad), self.assertRaises(ValueError):
                        watch.bind_opening(args)
                # Valid-looking substitutions between first and second admission calls must fail before origin.bin is created.
                for drifted in (dict(changed, starts=11), dict(changed, pairedDraws=17),
                                dict(changed, initialState="C"*64)):
                    (worker/"case.json").write_text(json.dumps(drifted))
                    with self.subTest(drifted=drifted), self.assertRaisesRegex(ValueError, "changed during admission"):
                        watch.bind_opening(args, destination)
                    self.assertFalse((destination/"origin.bin").exists())
                (worker/"case.json").write_text(json.dumps(changed))
                origin.write_bytes(raw+b"changed")
                with self.assertRaisesRegex(ValueError, "opening bytes"):
                    watch.bind_opening(args)
                origin.write_bytes(raw)
                watch.bind_opening(args, destination)
                self.assertEqual((destination/"origin.bin").read_bytes(),raw)
                origin.unlink()
                with self.assertRaises(FileNotFoundError):
                    watch.bind_opening(args)
                with redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
                    watch.parse_case(command+["--fresh-menu"])

    def test_live_history_control(self):
        line = "Live history verified held=31 rewind=30 live=33 viewer=0\n"
        self.assertEqual(watch.live_history(line), dict(held=31, rewind=30, live=33, viewer=0))
        for bad in ("", line + line, line.replace("=30", "=31"), line.replace("=33", "=31"),
                    line.replace("=0", "=1")):
            with self.subTest(bad=bad), self.assertRaisesRegex(ValueError, "history control|historical perspective"):
                watch.live_history(bad)

    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.folder = Path(temp.name)
        self.source = self.folder / "source.rcm"
        self.source.write_bytes(b"synthetic archive")
        self.base = ["--output", str(self.folder), "--replay", str(self.source)]
        self.command = self.base + ["--stop", "bridge", "23", "--inputs", "0", "--view", "east",
                                    "--pose", "1", "2", "3", "40", "45", "-24"]
        self.args = watch.parse_case(self.command)
        self.frame = self.folder / "bridge.png"
        self.stop = dict(name="bridge", tick=23, pov=1, camera="pose", sourceSha256=watch.digest(self.source),
                         seats=watch.stops.participant_limits()[0], paired=True,
                         first=6, applied=6, last=13, rate=30, rendered=3, seconds=23/30, distance=40,
                         centre=dict(x=1, y=2, z=3), pitch=45, yaw=336, frame=43)
        self.write_stop(watch.stops.SIZE)

    def write_stop(self, size):
        (self.folder / "case.json").write_text(json.dumps(vars(self.args)))
        image = Image.new("RGB", size)
        image.putpixel((0, 0), (1, 2, 3))
        image.save(self.frame, compress_level=1)
        self.stop.update(frameSha256=watch.digest(self.frame),
                         pixelsSha256=watch.stops.sha(image.transpose(Image.Transpose.FLIP_TOP_BOTTOM).tobytes()))
        (self.folder / "unity.log").write_text(ROUTED_PLANTS + scene_log(size) + "Ridge readback sync\n")

    def test_menu_uses_fresh_physical_survey(self):
        # One label can describe two different public surveys. Both the live
        # match and the fresh reconstruction have to bind the complete stamp.
        header = dict(seed="615", requested="0", starts="0", pairedDraws="1", board="1234ABCD", stamp="000000001234ABCD",
                      survey="1", rules="5678CDEF")
        contract = dict(width=900, height=600, version=1, guardSpeedMmPerSecond=1000)
        line = ("Watch openings pairedDraws=1 requested=0 assigned=0 stamp=000000001234ABCD\n"
                "LIVE MENU draws=615,1 requested=0 starts=0 board=1234ABCD stamp=000000001234ABCD "
                "expected=1234ABCD expectedStamp=000000001234ABCD width=900 height=600 "
                "version=1 rules=5678CDEF guard=1000 cliffs=10 reaches=9")
        same = watch.menu_roll(line, header, contract)
        self.assertEqual((same["requested"], same["starts"], same["surveyStamp"]), (0, 0, header["stamp"]))
        changed_header = dict(header, pairedDraws="4", requested="1", starts="3")
        changed_line = ("Watch openings pairedDraws=4 requested=1 assigned=3 stamp=000000001234ABCD\n"
                        "LIVE MENU draws=615,1 requested=1 starts=3 board=1234ABCD stamp=000000001234ABCD "
                        "expected=1234ABCD expectedStamp=000000001234ABCD width=900 height=600 "
                        "version=1 rules=5678CDEF guard=1000 cliffs=10 reaches=9")
        moved = watch.menu_roll(changed_line, changed_header, contract)
        self.assertEqual((moved["requested"], moved["starts"]), (1, 3))
        for bad_line, bad_header in (
                (changed_line.replace("LIVE MENU draws=615,1 requested=1", "LIVE MENU draws=615,1 requested=2"), changed_header),
                (changed_line.replace("LIVE MENU draws=615,1 requested=1 starts=3", "LIVE MENU draws=615,1 requested=1 starts=1"), changed_header),
                (changed_line.replace(" requested=1", "", 1), changed_header),
                (changed_line, {k: v for k, v in changed_header.items() if k != "requested"})):
            with self.subTest(bad_line=bad_line[:80]), self.assertRaises(ValueError):
                watch.menu_roll(bad_line, bad_header, contract)
        other = "100000000234ABCD"
        self.assertEqual(watch.survey_code(other), header["board"])
        for key in ("stamp", "expectedStamp"):
            for value in ("", f" {key}={other}"):
                with self.subTest(key=key, value=value), self.assertRaises(ValueError):
                    watch.menu_roll(line.replace(f" {key}={header['stamp']}", value), header, contract)
        with self.assertRaises(ValueError):
            watch.menu_roll(line, dict(header, stamp=other), contract)

    def test_input_to_motion_receipt(self):
        host, opening, saved = "a"*64, "b"*32, "c"*32
        line = ("Watch drill verified tick=4 checkpoints=2\n"
                f"Watch input verified host={host} id={saved} board=1234ABCD stamp=000000001234ABCD unit=42 x=49000 y=3000 "
                f"accepted=8 moved=9 end=11 queueMs=16.2 acceptedMs=27 movedMs=50 fingerprint={'F'*64}\n")
        def check(text):
            return watch.input_receipt(text, opening, "1234ABCD", "000000001234ABCD", host)
        receipt = check(line)
        self.assertEqual((receipt["id"], receipt["unit"], receipt["pointerQueueMs"]), (saved, 42, 16.2))
        for bad in ("", line*2, line.replace("checkpoints=2", "checkpoints=1"),
                    line.replace(" stamp=000000001234ABCD", ""), line.replace("000000001234ABCD", "100000000234ABCD"),
                    line.replace(host, "0"*64), line.replace(saved, opening),
                    line.replace("1234ABCD", "other"), line.replace("moved=9", "moved=8"),
                    line.replace("end=11", "end=8"), line.replace("16.2", "0"), line.replace("27", "nan"),
                    line.replace("movedMs=50", "movedMs=12")):
            with self.subTest(line=bad), self.assertRaisesRegex(ValueError, "field input receipt"):
                check(bad)

    def test_field_order_receipts(self):
        flag = "--verify-field-orders"
        live = watch.parse_case(["--output", str(self.folder), flag])
        self.assertTrue(live.verify_live_issues and live.verify_field_orders)
        self.assertFalse(watch.parse_case(["--output", str(self.folder), "--verify-live-issues"]).verify_field_orders)
        for args in (self.command, ["--output", str(self.folder), "--no-record"]):
            with self.assertRaises(SystemExit), redirect_stderr(io.StringIO()):
                watch.parse_case(args + [flag])
        opening, digest = "a"*32, watch.digest(watch.PRESSURE_FIXTURE)
        cut, first, motion, ctrl, single, crew, stress = field_trial_fixture(opening=opening, digest=digest)
        resolution = ctrl["width"], ctrl["height"]
        def check(individual=ctrl, **changes):
            log = "".join("Watch field verified " + json.dumps(row) + "\n" for row in (individual, dict(crew, **changes)))
            return watch.field_receipt(log, opening, single, resolution)
        proof = check()["group"]
        self.assertEqual((proof["movementMs"], proof["offscreenMs"], proof["orders"][1]["previewMs"]), (16, 19, 1))
        # Each link restarts at one. Batches can share clocks and a fast
        # socket can publish before the desk lays out its pending previews.
        # Preview order follows HUD slots, not necessarily request order.
        second = crew["orders"][1]
        check(orders=[dict(first, receivedAt=100, previewAt=102), dict(second, receivedAt=100)])
        check(orders=[first, dict(second, inputAt=101, previewAt=102, receivedAt=108)], ackAt=109)
        # Motion of the first member can precede a later member's decision.
        check(firstSequence=1, orders=[first, dict(second, acceptedTick=19, receivedAt=121)], ackAt=130)
        check(firstSequence=1, orders=[first, dict(second, receivedAt=112)], ackAt=119)
        check(firstSequence=1, orders=[first, dict(second, receivedAt=109)], ackAt=117)
        # Corrupted clocks can otherwise produce plausible positive intervals.
        # Check the producer ordering before attributing the delay to the HUD.
        for bad in (dict(orders=[dict(first, inputAt=101), second]),
                    dict(orders=[first, dict(second, acceptedTick=17)]),
                    dict(orders=[dict(first, receivedAt=108), second]),
                    # All members inherit one queue delay from DrainFieldPointer.
                    dict(orders=[first, dict(second, pointerQueueMs=99)]),
                    dict(orders=[dict(o, pointerQueueMs=True) for o in crew["orders"]]),
                    dict(orders=[first, dict(second, inputAt=102, previewAt=102)]),
                    dict(orders=[dict(first, previewAt=108), second], ackAt=107),
                    dict(orders=[dict(first, previewAt=110), second]),
                    dict(firstSequence=1, orders=[first, dict(second, receivedAt=112)], ackAt=117),
                    dict(ackAt=111), dict(ackAt=120), dict(firstSequence=True),
                    dict(crew=2.0), dict(resumedTick=21.5), dict(selectedBefore=True)):
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                check(**bad)
        with self.assertRaises(ValueError):
            check(individual=dict(ctrl, ackAt=120))
        # A 1440x900 Watch target can extend past the 640x480 batch window.
        # Reject projection or hit testing against the window, even for a
        # press whose coordinates also happen to fit inside that window.
        self.assertGreater(proof["press"]["x"], proof["screenWidth"])
        inner = dict(x=599.75, y=294.75)
        check(press=inner, capturedPress=inner, hudPress=dict(x=599.75, y=605.25))
        for individual, group in ((dict(ctrl, width=1330, hudWidth=1330), {}),
                                  (dict(ctrl, width=1441, hudWidth=1441), dict(width=1441, hudWidth=1441))):
            with self.assertRaisesRegex(ValueError, "requested Watch target"):
                check(individual, **group)
        # The game exports the actual click boundary. Equality starts a drag.
        check(dragTo=dict(x=320 + crew["clickTolerance"], y=270))
        for bad in (dict(orders=list(reversed(crew["orders"]))), dict(orders=[first, dict(first, sequence=2)]),
                    dict(orders=[dict(first, previewAt=0), crew["orders"][1]]), dict(firstSequence=3),
                    dict(orders=[dict(first, previewAt=100.5), crew["orders"][1]]),
                    dict(press=dict(x=-10, y=-1), capturedPress=dict(x=-10, y=-1)),
                    dict(press=dict(x=1440, y=1), capturedPress=dict(x=1440, y=1)),
                    dict(capturedPress=ctrl["select"]), dict(ackAt=116.5),
                    dict(dragTo=dict(x=319 + crew["clickTolerance"], y=270)),
                    dict(screenWidth=0), dict(hudWidth=640, hudHeight=480),
                    dict(press=inner, capturedPress=inner, hudPress=dict(x=599.75, y=185.25)),
                    dict(hudPress=dict(x=710, y=600)), dict(sweeping=cut(2, 11, 18)),
                    dict(sweeping=dict(crew["sweeping"], eye=dict(x=-3, y=7, z=1))),
                    dict(down=crew["click"]), dict(up=cut(6, 14, 61)), dict(target=cut(7, 15, 72)),
                    dict(delayed=cut(8, 17, 89)), dict(delayed=dict(crew["delayed"], submission=7)),
                    dict(click=dict(crew["click"], lensAt=40.1)), dict(motion=dict(motion, readAt=119.5)),
                    dict(frequency=10), dict(opening=ctrl["id"]), dict(id=ctrl["id"]),
                    dict(motion=dict(motion, tick=18)), dict(motion=dict(motion, lensAt=109)),
                    dict(motionAt=120), dict(home=dict(crew["home"], tick=21)),
                    dict(home=dict(crew["home"], frame=2)), dict(home=dict(crew["home"], pixels="f"*64)),
                    dict(resumedTick=20), dict(selectedBefore=2), dict(dragFrom=crew["dragTo"]),
                    dict(visibleTraces=1), dict(capturedAt=88), dict(observedAt=111), dict(ackAt=104)):
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                check(**bad)

        # Lawful ridge lift during FlyTo: pivot Y rises to max(interpolated Y, grade)
        # under the actual camera rotation and lens distance, while XZ stays collinear.
        check(sweeping=dict(crew["sweeping"], eye=dict(x=-3, y=7, z=1), grade=7))
        import math
        pitch = math.radians(48)
        rot = dict(x=math.sin(pitch/2), y=0.0, z=0.0, w=math.cos(pitch/2))
        fy, fz = -math.sin(pitch), math.cos(pitch)
        dist = 38.0
        def angled(base, px, py, pz, grade):
            return dict(base, rotation=rot, distance=dist, grade=grade,
                        eye=dict(x=px, y=py - fy*dist, z=pz - fz*dist))
        pitched_yard = angled(crew["yard"], -12.0, 4.0, 2.0, 4.0)
        pitched_survey = angled(crew["survey"], 0.0, 6.0, 8.0, 6.0)
        # u = 0.5 -> interp pivot = (-6, 5, 5); ordinary (grade <= 5) and lifted (grade = 8.5 > 5).
        pitched_plain = angled(crew["sweeping"], -6.0, 5.0, 5.0, 3.5)
        pitched_lifted = angled(crew["sweeping"], -6.0, 8.5, 5.0, 8.5)
        check(yard=pitched_yard, survey=pitched_survey, sweeping=pitched_plain)
        check(yard=pitched_yard, survey=pitched_survey, sweeping=pitched_lifted)
        for bad_sweep in (
                # Missing, nonfinite or wrong-type grade must reject (all other fields valid).
                {k: v for k, v in pitched_plain.items() if k != "grade"},
                dict(pitched_plain, grade=None), dict(pitched_plain, grade=True),
                dict(pitched_plain, grade="3.5"), dict(pitched_plain, grade=float("nan")),
                dict(pitched_plain, grade=float("inf")),
                # Unlifted eye when grade demands a lift, or wrong lifted height, must reject.
                angled(crew["sweeping"], -6.0, 5.0, 5.0, 8.5),
                angled(crew["sweeping"], -6.0, 8.6, 5.0, 8.5),
                # Wrong XZ, endpoint (u=0 or u=1), overshoot (u>1) or wrong lens must reject.
                angled(crew["sweeping"], -6.0, 8.5, 5.05, 8.5),
                angled(crew["sweeping"], -12.0, 4.0, 2.0, 4.0),
                angled(crew["sweeping"], 0.0, 6.0, 8.0, 6.0),
                angled(crew["sweeping"], 3.0, 8.5, 9.5, 8.5),
                dict(pitched_lifted, distance=40.0),
                dict(pitched_lifted, fov=60),
                dict(pitched_lifted, rotation=dict(x=0.0, y=0.0, z=0.0, w=1.0))):
            with self.subTest(bad_sweep=bad_sweep), self.assertRaises(ValueError):
                check(yard=pitched_yard, survey=pitched_survey, sweeping=bad_sweep)

        # A replayed effect from the checkpoint or an unrelated crew command
        # must fail before these functional samples can be compared.
        def paired(staged=False, individual=ctrl, group_row=crew, **changes):
            row = {**stress, "pressureStaged": staged, **changes}
            log = "".join("Watch field verified " + json.dumps(item) + "\n"
                          for item in (individual, group_row, row))
            return watch.field_receipt(log, opening, single, resolution, digest, pressure_staged=staged)
        calm = check()
        self.assertIsNone(calm["pressure"])
        self.assertIsNone(calm["stagedPressure"])
        self.assertIs(calm["pressureStaged"], False)
        unstaged = paired()
        self.assertIs(unstaged["pressureStaged"], False)
        self.assertIsNone(unstaged["stagedPressure"])
        self.assertIs(unstaged["pressure"]["pressureStaged"], False)
        proof = unstaged["pressure"]["intervalsMs"]
        self.assertEqual((proof["sendToReceipt"]["n"], proof["captureToReadback"]["median"]), (2, 29))
        staged_receipt = paired(staged=True)
        self.assertIs(staged_receipt["pressureStaged"], True)
        self.assertIsNone(staged_receipt["pressure"])
        self.assertIs(staged_receipt["stagedPressure"]["pressureStaged"], True)
        self.assertEqual((staged_receipt["stagedPressure"]["intervalsMs"]["sendToReceipt"]["n"],
                          staged_receipt["stagedPressure"]["intervalsMs"]["captureToReadback"]["median"]), (2, 29))
        self.assertEqual(len(staged_receipt["notes"]), len(unstaged["notes"]) + 1)
        paired(responseTraces=1, responseTraceTick=18)
        paired(sweeping=dict(crew["sweeping"], eye=dict(x=-2, y=4, z=1), distance=32.00001))
        for bad in (dict(visibleTraces=0), dict(traceTick=15), dict(traceTick=18), dict(openingTick=16),
                    dict(width=1441, hudWidth=1441),
                    dict(clickTraces=0), dict(clickTraceTick=12), dict(responseTraces=1, responseTraceTick=17),
                    dict(motion=dict(motion, distance=4)), dict(overview=dict(crew["overview"], distance=500)),
                    dict(sweeping=dict(crew["sweeping"], distance=999)), dict(sweeping=dict(crew["sweeping"], fov=99)),
                    dict(sweeping=dict(crew["sweeping"], rotation=dict(x=1, y=0, z=0, w=0))),
                    dict(target=dict(crew["target"], eye=dict(x=1, y=4, z=1))),
                    dict(up=dict(crew["up"], rotation=dict(x=1, y=0, z=0, w=0))),
                    dict(orders=[dict(first, startY=2100), crew["orders"][1]]),
                    dict(select=dict(x=326, y=275)), dict(selectedUnit=43),
                    dict(id=ctrl["id"]), dict(opening=opening), dict(pressureSha256="a"*64),
                    dict(targetX=42), dict(press=dict(x=724, y=300)), dict(dragTo=dict(x=699, y=300)),
                    dict(orders=[dict(first, unit=41), crew["orders"][1]]), dict(ackAt=143)):
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                paired(**bad)
        # Every selected trial must emit a real typed bool pressureStaged matching the request.
        for bad_flag in (0, 1, "false", "true", None):
            with self.subTest(bad_ctrl_flag=bad_flag), self.assertRaises(ValueError):
                check(individual=dict(ctrl, pressureStaged=bad_flag))
            with self.subTest(bad_group_flag=bad_flag), self.assertRaises(ValueError):
                check(pressureStaged=bad_flag)
            for staged_req in (False, True):
                with self.subTest(staged=staged_req, bad_pressure_flag=bad_flag), self.assertRaises(ValueError):
                    paired(staged=staged_req, pressureStaged=bad_flag)
        with self.assertRaises(ValueError):
            check(individual={k: v for k, v in ctrl.items() if k != "pressureStaged"})
        with self.assertRaises(ValueError):
            log = "".join("Watch field verified " + json.dumps(row) + "\n"
                          for row in (ctrl, {k: v for k, v in crew.items() if k != "pressureStaged"}))
            watch.field_receipt(log, opening, single, resolution)
        for staged_req in (False, True):
            with self.subTest(missing_on_pressure=staged_req), self.assertRaises(ValueError):
                log = "".join("Watch field verified " + json.dumps(row) + "\n"
                              for row in (ctrl, crew, {k: v for k, v in stress.items() if k != "pressureStaged"}))
                watch.field_receipt(log, opening, single, resolution, digest, pressure_staged=staged_req)
            with self.subTest(mismatched_pressure=staged_req), self.assertRaises(ValueError):
                paired(staged=staged_req, pressureStaged=not staged_req)
            with self.subTest(staged_on_ctrl=staged_req), self.assertRaises(ValueError):
                paired(staged=staged_req, individual=dict(ctrl, pressureStaged=True))
            with self.subTest(staged_on_group=staged_req), self.assertRaises(ValueError):
                paired(staged=staged_req, group_row=dict(crew, pressureStaged=True))
        with self.assertRaises(ValueError):
            check(individual=dict(ctrl, pressureStaged=True))
        with self.assertRaises(ValueError):
            check(pressureStaged=True)
        with self.assertRaisesRegex(ValueError, "--field-pressure"):
            watch.field_receipt("", opening, single, resolution, None, pressure_staged=True)
        with self.assertRaisesRegex(ValueError, "--field-pressure"):
            watch.field_receipt("", opening, single, resolution, digest, pressure_staged=1)

    def test_field_pressure_requires_private_functional_input(self):
        self.source.chmod(0o600)
        argv = ["--output", str(self.folder / "case"), "--field-pressure", str(self.source)]
        for extra in ([], ["--verify-field-orders", "--timing"], ["--verify-field-orders", "--no-record"]):
            with self.assertRaises(SystemExit), redirect_stderr(io.StringIO()):
                watch.parse_case(argv + extra)
        for bad_staged in (
                ["--output", str(self.folder / "only-staged"), "--field-pressure-staged"],
                ["--output", str(self.folder / "orders-staged"), "--verify-field-orders", "--field-pressure-staged"],
                argv + ["--field-pressure-staged"],
                argv + ["--verify-field-orders", "--field-pressure-staged", "--timing"],
                argv + ["--verify-field-orders", "--field-pressure-staged", "--no-record"]):
            with self.subTest(bad_staged=bad_staged), self.assertRaises(SystemExit), redirect_stderr(io.StringIO()):
                watch.parse_case(bad_staged)
        argv.append("--verify-field-orders")
        live = watch.parse_case(argv)
        self.assertFalse(hasattr(live, "field_pressure_staged"))
        config, _ = watch.prepare_case(live, Path(live.output), None, None)
        copy = Path(config["field_pressure"])
        watch.private_file(copy)
        self.assertNotEqual(copy, self.source)
        self.assertEqual(watch.digest(copy), watch.digest(self.source))
        self.assertNotIn("field_pressure_staged", config)
        self.assertNotIn("CROSSING_WATCH_FIELD_PRESSURE_STAGED", watch_defaults.controls(config))
        self.assertEqual(watch_defaults.controls(config)["CROSSING_WATCH_FIELD_PRESSURE_SHA256"], watch.digest(copy))
        staged_argv = ["--output", str(self.folder / "staged"), "--verify-field-orders",
                       "--field-pressure", str(self.source), "--field-pressure-staged"]
        # A valid ordinary recording cannot stand in for the reviewed depot
        # preparation, even with the same seed and private deposits.
        self.source.write_bytes(watch.PRESSURE_FIXTURE.with_name("original.rcm").read_bytes())
        err = io.StringIO()
        with self.assertRaises(SystemExit), redirect_stderr(err):
            watch.parse_case(staged_argv)
        self.assertIn("reviewed field-pressure contact", err.getvalue())
        self.assertFalse((self.folder / "staged").exists())
        with self.assertRaisesRegex(ValueError, "reviewed field-pressure contact"):
            watch.field_receipt("", "a"*32, {}, (1440, 900), watch.digest(self.source), pressure_staged=True)
        self.source.write_bytes(watch.PRESSURE_FIXTURE.read_bytes())
        staged = watch.parse_case(staged_argv)
        self.assertIs(staged.field_pressure_staged, True)
        staged_config, _ = watch.prepare_case(staged, Path(staged.output), None, None)
        self.assertIs(staged_config["field_pressure_staged"], True)
        staged_env = watch_defaults.controls(staged_config)
        self.assertEqual(staged_env["CROSSING_WATCH_FIELD_PRESSURE_STAGED"], "1")
        self.assertEqual(staged_env["CROSSING_WATCH_FIELD_PRESSURE_SHA256"], watch.digest(self.source))
        self.assertEqual(watch.host_binary(False), watch.HOST)
        self.assertEqual(watch.host_binary(True), watch.PRESSURE_HOST)
        self.assertEqual(watch.HOST.parts[-3:], ("Builds", "Host", "CrossingServer"))
        self.assertEqual(watch.PRESSURE_HOST.parts[-3:], ("Builds", "PressureHost", "CrossingServer"))
        for bad in (0, 1, None, "true"):
            with self.subTest(bad_host_flag=bad), self.assertRaises(ValueError):
                watch.host_binary(bad)
        stale = watch.parse_case(argv)
        self.source.write_bytes(b"changed")
        with self.assertRaisesRegex(ValueError, "Changed pressure"):
            watch.prepare_case(stale, self.folder / "stale", None, None)
        self.source.chmod(0o644)
        with self.assertRaises(SystemExit), redirect_stderr(io.StringIO()):
            watch.parse_case(argv)

    def test_private_match_permissions(self):
        self.source.chmod(0o600)
        watch.private_file(self.source)
        for mode in (0o640, 0o604):
            self.source.chmod(mode)
            with self.assertRaisesRegex(ValueError, "owner-only"):
                watch.private_file(self.source)
        self.source.chmod(0o600)
        other = self.folder / "alias"
        other.symlink_to(self.source)
        with self.assertRaisesRegex(ValueError, "owner-only"):
            watch.private_file(other)
        self.folder.chmod(0o750)
        with self.assertRaisesRegex(ValueError, "owner-only"):
            watch.private_file(self.source)

    def test_measurements_never_share_an_offscreen_slot(self):
        live = ["--output", str(self.folder / "measure")]
        self.assertEqual(watch.resource_for(watch.parse_case(live)), "measure")
        with redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
            watch.parse_case(live + ["--gpu"])
        stop = self.base + ["--stop", "held", "1"]
        for flags, expected in (([], "player"), (["--gpu"], "gpu"), (["--timing"], "measure")):
            self.assertEqual(watch.resource_for(watch.parse_case(stop + flags)), expected)
        with redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
            watch.parse_case(stop + ["--timing", "--gpu"])

    def test_fixed_replay_and_live_resolutions(self):
        live = self.base[:2]
        width, height = watch.stops.SIZE
        default = watch.parse_case(live)
        self.assertEqual((default.width, default.height, default.configuration, default.graphics),
                         (width, height, "fixed", "native"))
        # A boot file requesting native jobs did not activate them under
        # batch mode. Keep an explicit probe and reject the observed drift.
        probe = watch.parse_case(live + ["--graphics", "build"])
        self.assertEqual(probe.graphics, "build")
        self.assertEqual(watch.watch_graphics.MODES[probe.graphics][0], ())
        text = native_startup().replace("ClientWorkerNativeJobs", "NonThreaded").replace("NativeGraphicsJobs", "SingleThreaded")
        with self.assertRaisesRegex(ValueError, "graphics mismatch"):
            watch.watch_graphics.runtime(text, probe.graphics, "IL2CPP")
        live_mode = watch.parse_case(live + ["--configuration", "defaults", "--resolution", "2048", "1152"])
        self.assertEqual((live_mode.configuration, live_mode.width, live_mode.height), ("defaults", 2048, 1152))
        self.assertEqual(live_mode.graphics, default.graphics)
        self.assertEqual(watch.watch_graphics.MODES[default.graphics][0], ("-force-gfx-jobs", "native"))
        same = [*self.command, "--configuration", "fixed", "--resolution", str(width), str(height)]
        self.assertEqual(watch.parse_case(same).graphics, "native")
        self.assertEqual((self.args.width, self.args.height), (width, height))
        native = watch.parse_case([*self.command, "--resolution", *map(str, NATIVE)])
        self.assertEqual((native.width, native.height), NATIVE)
        env = watch.player_environment(self.folder, vars(native))
        self.assertEqual(tuple(int(env["CROSSING_WATCH_" + k]) for k in ("WIDTH", "HEIGHT")), NATIVE)
        for args in (self.command + ["--configuration", "defaults"],
                     self.command + ["--resolution", "0", str(height)],
                     live + ["--resolution", "1", "0"], live + ["--resolution", str(2**31), "1"]):
            with self.subTest(args=args), redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
                watch.parse_case(args)
        args = watch.parse_case(live + ["--resolution", str(2**31-1), "1"])
        self.assertEqual(args.width, 2**31-1)  # Actual texture admission is owned by the player.

    def test_offline_mix_needs_samples_and_distinct_playing_sources(self):
        observed = watch_defaults.audio(SIGNAL, True)
        self.assertEqual(observed["evidence"]["result"], "verified")
        self.assertTrue(observed["overlap"])
        self.assertEqual(observed["individualMixContribution"], "untested")
        self.assertEqual(observed["unwitnessedPlays"], 2)
        self.assertEqual(observed["evidence"]["capability"], "unknown")
        independent = SIGNAL.replace("overlapPulls=2", "overlapPulls=0")
        self.assertFalse(watch_defaults.audio(independent, True)["overlap"])
        for field in ("maxMixed", "maxPlaying"):
            self.assertFalse(watch_defaults.audio(independent.replace(field + "=5", field + "=1"), True)["overlap"])
            with self.assertRaises(ValueError):
                watch_defaults.audio(SIGNAL.replace(field + "=5", field + "=1"), True)
        for before, after in (("peak=0.13", "peak=nan"), ("peak=0.13", "peak=1"), ("maxMixed=5", "maxMixed=7"),
                              ("signalPulls=25", "signalPulls=125"), ("samples=182272", "samples=1"),
                              ("started=True", "started=False"), ("plays=9", "plays=0"),
                              ("overlapPulls=2", "overlapPulls=26"), ("cues=7", "cues=10"),
                              ("maxPlaying=5", "maxPlaying=0"), ("maxMixed=5", "maxMixed=0"),
                              ("cues=7", "cues=0"), ("reason=none", "reason=unsupported"),
                              ("trace=False", "trace=True"), (" overlapPulls=2", "")):
            with self.subTest(before=before), self.assertRaises(ValueError):
                watch_defaults.audio(SIGNAL.replace(before, after), True)
        for bad in ("", QUIET, SIGNAL + SIGNAL):
            with self.assertRaises(ValueError):
                watch_defaults.audio(bad, True)
        unavailable = QUIET.replace("requested=disabled", "requested=offline").replace(
            "status=disabled reason=fixed-control", "status=unavailable reason=no-output-format").replace(
            "isolated=False", "isolated=True")
        untested = ("Watch combatAudio requested=offline started=True status=untested reason=no-combat "
                    "rate=48000 channels=2 pulls=1 samples=1024 peak=0 voices=4 plays=0 nearby=0 full=0 "
                    "maxPlaying=0 maxMixed=0 signalPulls=0 overlapPulls=0 cues=0 sitePlays=0 trace=False "
                    "isolated=True sourcePulls=0 listenerPulls=0\n")
        failed = untested.replace("untested reason=no-combat", "failed reason=render-failed")
        for row in (unavailable, untested, failed):
            audio = watch_defaults.audio(row, True)
            self.assertEqual(audio["evidence"]["result"], "untested")
            self.assertFalse(audio["overlap"])
            self.assertEqual(audio["evidence"]["capability"], "unknown")
        site = untested.replace("peak=0 ", "peak=0.2 ").replace("sitePlays=0", "sitePlays=1")
        self.assertEqual(watch_defaults.audio(site, True)["status"], "untested")
        for bad in (site.replace("untested reason=no-combat", "signal reason=none"),
                    failed.replace("render-failed", "unsupported"),
                    unavailable.replace("no-output-format", "unsupported")):
            with self.assertRaises(ValueError):
                watch_defaults.audio(bad, True)

    def test_listener_must_be_isolated_and_concurrent_with_the_sources(self):
        # A real offscreen run had four active combat gates and a nonzero
        # peak, yet Unity bound the desk filter to its AudioSource. Keep this
        # cheap rejection until Unity supplies endpoint IDs on filter reads.
        invalid = QUIET.replace("requested=disabled", "requested=offline").replace(
            "disabled reason=fixed-control", "failed reason=invalid-gate-layout")
        rejected = watch_defaults.audio(invalid, True)
        self.assertFalse(rejected["isolated"] or rejected["overlap"])
        self.assertEqual(rejected["evidence"]["result"], "untested")
        missing = SIGNAL.replace("signal reason=none", "failed reason=missing-listener-signal").replace(
            "signalPulls=25 overlapPulls=2 cues=7", "signalPulls=0 overlapPulls=0 cues=0").replace(
            "listenerPulls=26", "listenerPulls=0")
        self.assertEqual(watch_defaults.audio(missing, True)["status"], "failed")
        self.assertFalse(watch_defaults.audio(missing, True)["overlap"])
        self.assertTrue(watch_defaults.audio(SIGNAL, True)["isolated"])
        warning = "OnAudioFilterRead callback of script WatchAudioGate was first attached to an AudioSource"
        for bad in (warning + "\n" + SIGNAL, SIGNAL.replace("isolated=True", "isolated=False"),
                    SIGNAL.replace("sourcePulls=27", "sourcePulls=24"),
                    SIGNAL.replace("listenerPulls=26", "listenerPulls=0"),
                    SIGNAL.replace("listenerPulls=26", "listenerPulls=125"),
                    invalid.replace("started=False", "started=True"),
                    missing.replace("listenerPulls=0", "listenerPulls=2")):
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                watch_defaults.audio(bad, True)

    def test_combat_gate_intersection_covers_every_required_pull(self):
        # 25 common pulls, two source-only and one listener-only fill all 28.
        # Revisit this parser check if Evidence.Observe changes the gate predicates.
        full = SIGNAL.replace("pulls=124", "pulls=28")
        self.assertEqual(watch_defaults.audio(full, True)["signalPulls"], 25)
        for bad in (full.replace("sourcePulls=27", "sourcePulls=28"),
                    full.replace("listenerPulls=26", "listenerPulls=27"),
                    full.replace("sourcePulls=27 listenerPulls=26", "sourcePulls=28 listenerPulls=28")):
            with self.subTest(bad=bad), self.assertRaisesRegex(ValueError, "more same-pull signals"):
                watch_defaults.audio(bad, True)

    def test_combat_slot_cannot_return_to_a_displaced_cue(self):
        # Watch verifies the same source lifetime as Decision. A silent pull
        # is inconclusive. Only reassignment or a viewer cut retires ownership.
        first, next_shot, impact = "3,0,12,7,0,1", "3,0,13,8,0,1", "3,0,13,8,1,3"
        row = SIGNAL.replace("trace=False", "trace=True").replace("signalPulls=25", "signalPulls=3").replace(
            "overlapPulls=2", "overlapPulls=1").replace("cues=7", "cues=3")
        def observed(a, b, c, last=3, owners=RETIRED + POOL):
            pulls = "".join(f"Watch combatPull index={index} peak=0.12 listener=True cues={keys}\n"
                            for index, keys in zip((1, 2, last), (a, b, c)))
            return watch_defaults.audio(pulls + owners + row, True, trace=True)
        expected = [(3, 0, 12, 7, 0), (3, 0, 13, 8, 0), (3, 0, 13, 8, 1)]
        # Same three authorized keys and counters. Only the final slot owner changes.
        valid = observed(first, next_shot, next_shot + "|" + impact)
        watch_defaults.require_combat_cues(valid, expected)
        self.assertTrue(valid["overlap"])
        with self.assertRaisesRegex(ValueError, "Displaced combat cue"):
            watch_defaults.require_combat_cues(observed(first, next_shot, first + "|" + impact), expected)
        # No fresh signal in slot 1 on the second pull. Its owner may return.
        other = "3,0,13,8,0,0"
        watch_defaults.require_combat_cues(observed(first, other, first + "|" + impact, last=5), expected)
        with self.assertRaisesRegex(ValueError, "Displaced combat cue"):
            observed(first, next_shot, first + "|" + impact, last=5)
        # Simultaneous impacts can have different serials at the same tick.
        same_tick = next_shot.replace(",13,", ",12,")
        watch_defaults.require_combat_cues(observed(first, same_tick, same_tick + "|" + impact.replace(",13,", ",12,")),
                                           [expected[0], (3, 0, 12, 8, 0), (3, 0, 12, 8, 1)])
        # A later cut can legitimately reuse the old serial and physical slot.
        owners = (RETIRED.replace("index=124", "index=3") + RETIRED.replace("generation=3", "generation=4")
                  + POOL.replace("generations=1", "generations=2"))
        reset = observed(first, first, "4,0,12,7,0,1|4,0,12,7,1,3", last=4, owners=owners)
        with self.assertRaisesRegex(ValueError, "listener lifetime"):
            observed(first, first, "4,0,12,7,0,1|4,0,12,7,1,3", last=3, owners=owners)
        watch_defaults.require_combat_cues(reset, [expected[0], (4, 0, 12, 7, 0), (4, 0, 12, 7, 1)])

    def test_gated_pull_matches_authorized_cues_even_when_another_sound_survives(self):
        # Watch owns this cheap log control. Remove one expected launch while an
        # impact remains. Revisit when the seat stream or voice classes change.
        launch, hit = (3, 0, 12, 7, 0), (3, 0, 12, 7, 1)
        trace = ("Watch combatPull index=4 peak=0.12 listener=True cues=3,0,12,7,0,1|3,0,12,7,1,3\n"
                 "Watch combatPull index=7 peak=0.11 listener=True cues=3,0,12,7,1,3\n")
        row = SIGNAL.replace("trace=False", "trace=True").replace("signalPulls=25", "signalPulls=2").replace(
            "overlapPulls=2", "overlapPulls=1").replace("cues=7", "cues=2")
        row = RETIRED + POOL + row
        valid = watch_defaults.audio(trace + row, True, trace=True)
        watch_defaults.require_combat_cues(valid, [launch, hit])
        self.assertTrue(valid["overlap"])
        # Even a self-consistent aggregate cannot replace an independent expected event.
        omit = (trace + row).replace("3,0,12,7,0,1|", "").replace("overlapPulls=1", "overlapPulls=0").replace(
            "cues=2 ", "cues=1 ")
        control = watch_defaults.audio(omit, True, trace=True)
        watch_defaults.require_combat_cues(control, [hit])
        self.assertFalse(control["overlap"])
        with self.assertRaisesRegex(ValueError, "Missing or unexpected combat cue"):
            watch_defaults.require_combat_cues(control, [launch, hit])
        for bad in ("", trace.replace("listener=True", "listener=False"), trace.replace("peak=0.12", "peak=0"),
                    trace.replace("0.11 listener=True cues=3,0", "0.11 listener=True cues=3,1"),
                    trace.replace("index=7", "index=4"), trace.replace("3,0,12,7,0,1|", ""),
                    trace.replace("3,0,12,7,0,1", "3,0,12,7,1,3"),
                    trace.replace("3,0,12,7,0,1", "3,1,12,7,0,1"),
                    trace.replace("3,0,12,7,1,3", "2,0,12,7,1,3")):
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                watch_defaults.audio(bad + row, True, trace=True)
        with self.assertRaises(ValueError):
            watch_defaults.audio(trace + SIGNAL, True)

    def test_late_unbound_and_muted_sources_cannot_hide_behind_a_valid_mix(self):
        # The former trace dropped retired gates on a viewer cut. Keep these
        # synthetic controls independent of timing and of the native mixer.
        pull = "Watch combatPull index=4 peak=0.12 listener=True cues=3,0,12,7,0,1|3,0,12,7,1,3\n"
        signal = SIGNAL.replace("trace=False", "trace=True").replace("signalPulls=25", "signalPulls=1").replace(
            "overlapPulls=2", "overlapPulls=1").replace("cues=7", "cues=2")
        valid = pull + RETIRED + POOL.replace("mutedPulls=0", "mutedPulls=1") + signal
        pool = watch_defaults.audio(valid, True, trace=True)["pool"]
        self.assertEqual((pool["generations"], pool["siteGates"], pool["mutedPulls"]), (1, 1, 1))
        for key in ("retiredGates", "unboundGates", "mutedGates", "violations"):
            with self.subTest(key=key), self.assertRaisesRegex(ValueError, "stale combat source"):
                watch_defaults.audio(valid.replace(key + "=0", key + "=1"), True, trace=True)
        for bad in (valid.replace(RETIRED, ""), valid.replace(RETIRED, RETIRED * 2),
                    valid.replace("index=124", "index=4"), valid.replace("seat=0", "seat=1"),
                    valid.replace("sitePlays=1", "sitePlays=0"), valid.replace("combatGates=31", "combatGates=27"),
                    valid.replace("mutedPulls=1", "mutedPulls=98"), pull + signal, POOL + SIGNAL):
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                watch_defaults.audio(bad, True, trace="trace=True" in bad)

    def test_retirement_requires_a_play_and_site_gates_share_armour_slots(self):
        # Two gated voices and the next quiet render. A second generation
        # needs another play. A full armour pair leaves no room for a site.
        def observe(pair, *, plays=2, sites=0, site_gates=0, extra=False, gap=0):
            cuts = f"Watch combatRetired generation=3 seat=0 index={2 + gap}\n"
            if extra:
                cuts += f"Watch combatRetired generation=4 seat=0 index={3 + gap}\n"
            text = (f"Watch combatPull index=1 peak=0.12 listener=True cues={pair}\n" + cuts +
                    f"Watch combatPool generations={1+int(extra)} combatGates=2 siteGates={site_gates} "
                    "retiredGates=0 unboundGates=0 mutedGates=0 mutedPulls=0 violations=0\n"
                    "Watch combatAudio requested=offline started=True status=signal reason=none rate=48000 "
                    f"channels=2 pulls={2+int(extra)+gap} samples=8192 peak=0.12 voices=6 plays={plays} nearby=0 full=0 "
                    f"maxPlaying=2 maxMixed=2 signalPulls=1 overlapPulls=1 cues=2 sitePlays={sites} trace=True "
                    "isolated=True sourcePulls=1 listenerPulls=1\n")
            return watch_defaults.audio(text, True, trace=True)

        launch = "3,0,12,7,0,1"
        hit = "3,0,12,7,1,3"
        pair = launch + "|" + hit
        self.assertEqual(len(observe(pair, extra=True, plays=3)["pool"]["retirements"]), 2)
        self.assertEqual(observe(pair, extra=True, sites=1)["pool"]["generations"], 2)
        with self.assertRaisesRegex(ValueError, "without a play"):
            observe(pair, extra=True)
        for shots, sites, gap, limit in ((launch + "|3,0,12,8,0,0", 3, 0, 2), (pair, 2, 0, 1),
                                         (hit + "|3,0,12,8,1,2", 1, 0, 0), (hit + "|3,0,12,8,1,2", 1, 1, 1)):
            self.assertEqual(observe(shots, sites=sites, site_gates=limit, gap=gap)["pool"]["siteGates"], limit)
            with self.assertRaises(ValueError):
                observe(shots, sites=sites, site_gates=limit+1, gap=gap)

    def test_batches_are_only_for_bound_functional_sequences(self):
        args = ["--batch", "set.json", "--output", "new"]
        for flags in (["--timing"], ["--cycles", "3"], ["--gpu"], ["--view", "east"],
                      ["--jobs", "0"], ["--timeout", "-1"], ["--sequence", "shot.json"]):
            with self.subTest(flags=flags), redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
                watch.parse_case([*args, *flags])
        self.assertEqual(watch.parse_case([*args, "--jobs", "1"]).jobs, 1)
        self.assertIsNone(watch.parse_case(args).jobs)
        for flags in (["--dry-run"], ["--jobs", "1"], ["--verify-batch", "run"], ["--compare", "base"]):
            with self.subTest(flags=flags), redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
                watch.parse_case([*args, "--retry", "run", *flags])

    def test_timed_replays_force_and_check_sync_without_an_experiment(self):
        for case, readback in (("pass", "sync"), ("wrong", "async"), ("absent", ""),
                               ("plugin", "sync\nFailed to load plugin. Plugin loading is only allowed on main thread.")):
            folder = self.folder/case
            folder.mkdir()
            args = watch.parse_case(self.command + ["--timing"])
            def fake_player(command, *, env, **kwargs):
                self.assertEqual(env["CROSSING_READBACK"], "sync")
                (folder/"unity.log").write_text(native_startup() + (f"Ridge readback {readback}\n" if readback else ""))
            with self.subTest(case=case), patch.dict(os.environ), \
                 patch.object(watch.isolation, "slot"), patch.object(watch.isolation, "check"), \
                 patch.object(watch.isolation, "command", side_effect=fake_player):
                os.environ.pop("CROSSING_EXPERIMENT", None)
                os.environ.pop("CROSSING_READBACK", None)
                if case == "pass":
                    features = watch.capture(args, folder, {}, None, lambda: None)
                    self.assertEqual(features["hdrPresentation"]["result"], "untested")
                    self.assertEqual(features["graphicsThreading"]["result"], "verified")
                elif case == "plugin":
                    with self.assertRaisesRegex(RuntimeError, "Unity reported a failure"):
                        watch.capture(args, folder, {}, None, lambda: None)
                else:
                    with self.assertRaisesRegex(ValueError, "readback"):
                        watch.capture(args, folder, {}, None, lambda: None)

    def test_live_admission_confirms_worker_assignment_and_fails_ambient_factors_early(self):
        for i, (inherited, assigned) in enumerate((("7", None), ("7", "3"), (None, "2"))):
            folder = self.folder / str(i)
            folder.mkdir()
            args = watch.parse_case(["--output", str(folder)])
            def player(command, *, env, **kwargs):
                self.assertEqual(env.get("MERIDIAN_JOB_WORKERS"), assigned)
                self.assertEqual("-job-worker-count" in command, assigned is not None)
                if assigned:
                    self.assertEqual(command[-2:], ["-job-worker-count", assigned])
                (folder / "unity.log").write_text(native_startup())
                (folder / "player.txt").write_text(f"graphics=NativeGraphicsJobs workers={assigned or 1}\n")
            env = {"MERIDIAN_JOB_WORKERS": inherited} if inherited else {}
            with patch.dict(os.environ, env, clear=True), patch.object(watch.isolation, "slot") as slot, \
                    patch.object(watch.isolation, "check"), patch.object(watch, "player_backend", return_value="IL2CPP"), \
                    patch.object(watch.isolation, "command", side_effect=player):
                slot.return_value = patch.dict(os.environ, {"MERIDIAN_JOB_WORKERS": assigned} if assigned else {}, clear=True)
                watch.capture(args, folder, {}, None, lambda: "arm64")
                self.assertEqual(os.getenv("MERIDIAN_JOB_WORKERS"), inherited)
                launch = watch_defaults.load(folder / "invocation.json")
                self.assertEqual(launch["environment"].get("MERIDIAN_JOB_WORKERS"), assigned)
        for key in ("CROSSING_PLANT_DRAWS", "F17_GPU", "MTL_CAPTURE_ENABLED", "DYLD_INSERT_LIBRARIES",
                    "CROSSING_GPU_CONTROL", "CROSSING_EXPERIMENT"):
            folder = self.folder / key
            folder.mkdir()
            with self.subTest(key=key), patch.dict(os.environ, {key:"unexpected"}, clear=True), \
                    patch.object(watch.isolation, "slot") as slot, self.assertRaises(ValueError):
                watch.capture(args, folder, {}, None, lambda: None)
            slot.assert_not_called()
        timed = watch.parse_case(self.command + ["--timing"])
        watch_defaults.preflight({"CROSSING_EXPERIMENT": "verified-by-sequence"}, timed)
        watch_defaults.preflight({"CROSSING_READBACK": "sync"}, timed)
        for key in ("CROSSING_STEP_PRESSURE", "CROSSING_READBACK", "CROSSING_FULL_WEAR", "MTL_DEBUG_LAYER"):
            with self.subTest(key=key), self.assertRaises(ValueError):
                watch_defaults.preflight({key: "1"}, timed)

    def test_single_stop_keeps_the_exact_record_and_separate_activation_evidence(self):
        project = self.folder.resolve() / "project"
        project.mkdir()
        binary = project / "TestPlayer"
        binary.write_text("fixture")
        binary.chmod(0o700)
        def capture(args, folder, config, plan, available):
            (folder / "stop.json").write_text(json.dumps(self.stop))
            (folder / self.frame.name).write_bytes(self.frame.read_bytes())
            text = native_startup() + (self.folder / "unity.log").read_text().removeprefix(ROUTED_PLANTS)
            (folder / "unity.log").write_text(text)
            return watch.watch_graphics.confirm(folder, args, text, "IL2CPP", None)["features"]
        output = self.folder / "captured"
        command = ["watch.py", "--output", str(output), *self.command[2:]]
        with patch("sys.argv", command), patch.multiple(watch, ROOT=project, PLAYER=binary), \
                patch.object(watch, "capture", capture), patch.object(watch, "check_player"), \
                patch.object(watch.toolchain, "scratch"), redirect_stdout(io.StringIO()):
            watch.main()
        self.assertEqual(json.loads((output / "summary.json").read_bytes()), self.stop)
        evidence = json.loads((output / "features.json").read_bytes())
        self.assertEqual(evidence["hdrPresentation"]["environment"], "unavailable")
        self.assertEqual(evidence["graphicsThreading"]["active"], "NativeGraphicsJobs")
        self.assertEqual(evidence["resolution"], list(watch.stops.SIZE))
        self.assertEqual(evidence["scenes"][0]["outcome"], "native")

    def test_timed_experiment_proves_the_selected_walker_path_and_implicit_sync(self):
        settings = self.folder/"trial.json"
        settings.write_text('{"version":1,"walkers":"procedural"}')
        args = watch.parse_case([*self.base, "--timing", "--sequence", str(settings)])
        def fake_player(command, *, env, **kwargs):
            self.assertEqual(env["CROSSING_READBACK"], "sync")
            self.assertEqual(env["CROSSING_PROCEDURAL_WALKERS"], "1")
            (self.folder/"unity.log").write_text(native_startup() + "Ridge readback sync\nRidge walker pose procedural class=1 instances=4\n")
        with patch.dict(os.environ, CROSSING_EXPERIMENT=str(settings)), \
             patch.object(watch.isolation, "slot"), patch.object(watch.isolation, "check"), \
             patch.object(watch.isolation, "command", side_effect=fake_player):
            for key in watch.watch_experiment.ENV.values():
                os.environ.pop(key, None)
            watch.capture(args, self.folder, {}, dict(shots=[{}]), lambda: None)
        receipt = json.loads((self.folder/"effective.json").read_bytes())
        self.assertEqual(receipt["experiment"], watch.digest(settings))
        self.assertEqual(receipt["observed"], {"walkers":"procedural", "readback":"sync"})

    def test_pinned_case_order_and_unique_outputs(self):
        name = self.folder / "batch.json"
        a = dict(key="opening", replay="a.rcm", sequence="a.json")
        b = dict(key="move", replay="a.rcm", sequence="b.json", gpu=True)
        spec = dict(version=1, expected=["opening", "move"], cases=[a, b])
        name.write_text(json.dumps(spec))
        self.assertEqual(watch.inventory(name), spec)
        for bad in (dict(cases=[]), dict(cases=[a]), dict(cases=[b, a]),
                    dict(cases=[a, a], expected=["opening", "opening"]),
                    dict(cases=[a, dict(b, key="other")]), dict(cases=[a, dict(b, timing=True)]),
                    dict(cases=[a, dict(b, gpu=1)]), dict(cases=[a, dict(b, key="../bad")],
                    expected=["opening", "../bad"])):
            name.write_text(json.dumps(dict(spec, **bad)))
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                watch.inventory(name)

    def test_shared_player_replacement_is_detected(self):
        binary = self.folder / "game.app/Contents/MacOS/game"
        binary.parent.mkdir(parents=True)
        binary.write_text("fixture")
        binary.chmod(0o700)
        data = binary.parent.parent / "asset"
        data.write_bytes(b"before")
        with patch.object(watch, "PLAYER", binary):
            state, inputs = watch.player_stamp(), watch.player_stamp(contents=True)
            data.write_bytes(b"after")
            self.assertNotEqual(watch.player_stamp(), state)
            self.assertNotEqual(watch.player_stamp(contents=True), inputs)

    def check(self, **changes):
        (self.folder / "stop.json").write_text(json.dumps(dict(self.stop, **changes)))
        return watch.check_stop(self.folder, self.args)[0]

    def test_stop_requires_the_actual_native_scene_output_and_async_readback(self):
        self.args = watch.parse_case([*self.command, "--resolution", *map(str, NATIVE)])
        with self.assertRaises(ValueError):
            self.check()
        self.write_stop(NATIVE)
        self.assertEqual(self.stop, self.check())
        log = self.folder / "unity.log"
        text = log.read_text()
        for change in (text.splitlines()[-1], text.replace("requested=1", "requested=0.75"),
                       text.replace("scale=1", "scale=0.75"), text.replace("width=3472", "width=1440"),
                       text + scene_log(watch.stops.SIZE).splitlines()[1].replace("generation=1", "generation=2")):
            log.write_text(change)
            with self.subTest(change=change), self.assertRaises(ValueError):
                self.check()
        log.write_text(text.replace("readback sync", "readback async"))
        entry = dict(self.stop, generation=1, published=45, width=NATIVE[0], height=NATIVE[1],
                     mode="async", format="B8G8R8A8_SRGB", controlPixels="", controlFrame="")
        audit = self.folder / "readback.jsonl"
        audit.write_text(json.dumps(entry))
        self.assertEqual(self.stop, self.check())
        audit.write_text(json.dumps(dict(entry, width=watch.stops.SIZE[0])))
        with self.assertRaisesRegex(ValueError, "readback"):
            self.check()
        self.write_stop(watch.stops.SIZE)
        audit.unlink()
        log.write_text(text)
        with self.assertRaisesRegex(ValueError, "size"):
            self.check()

    def test_fixed_replay_never_infers_native_quality_from_a_metal_study(self):
        size = watch.stops.SIZE
        half = tuple(n//2 for n in size)
        text = scene_log(half).replace("scale=1", "scale=0.5")
        trial = dict(arm="combined", mask="off", opaque="full")
        self.assertEqual(watch_defaults.replay_scenes(text, size, config=trial)["sceneResolution"]["outcome"], "reduced")
        with self.assertRaises(ValueError):
            watch_defaults.replay_scenes(text, size)
        with self.assertRaises(ValueError):
            watch_defaults.replay_scenes(text.replace(f"width={half[0]}", f"width={half[0]+1}"), size, config=trial)
        for arm in ("temporal", "combined"):
            for changed in (scene_log(size), text.replace("requested=1", "requested=0.5")):
                with self.subTest(arm=arm, changed=changed), self.assertRaises(ValueError):
                    watch_defaults.replay_scenes(changed, size, config=dict(trial, arm=arm))
        path = self.folder / "trial.json"
        path.write_text(json.dumps(dict(version=1, arm="native", opaque="full", mask="off")))
        args = watch.parse_case([*self.base, "--sequence", str(path), "--gpu", "--dry-run",
                                 "--resolution", *map(str, NATIVE)])
        with patch.dict(os.environ, CROSSING_EXPERIMENT=str(path)), patch.object(watch.stops, "bind") as bind, \
             self.assertRaisesRegex(ValueError, "reference resolution"):
            watch.prepare_case(args, self.folder / "bad-study", None, None)
        bind.assert_not_called()
        args = watch.parse_case([*self.base, "--sequence", str(path), "--dry-run"])
        with patch.dict(os.environ, CROSSING_EXPERIMENT=str(path)), patch.object(watch.stops, "bind") as bind, \
             self.assertRaisesRegex(ValueError, "graphics reservation"):
            watch.prepare_case(args, self.folder / "bad-reservation", None, None)
        bind.assert_not_called()

    def test_before_first_input_and_default_after_all(self):
        self.assertEqual(self.stop, self.check())
        self.args = watch.parse_case(self.base + ["--stop", "bridge", "23"])
        self.assertEqual(13, self.check(applied=13, camera="overview", pov=-1)["applied"])
        with self.assertRaisesRegex(ValueError, "input position"):
            self.check(camera="overview", pov=-1)

    def test_numeric_seats_keep_their_id_and_require_the_recorded_roster(self):
        paired, maximum = watch.stops.participant_limits()
        command = self.command.copy()
        index = command.index("east")
        for seat in (0, paired, maximum-1):
            command[index] = str(seat)
            self.args = watch.parse_case(command)
            self.assertEqual(self.args.view, str(seat))
            self.assertEqual(self.check(seats=maximum, paired=False, pov=seat)["pov"], seat)
            with self.assertRaisesRegex(ValueError, "perspective"):
                self.check(seats=maximum, paired=False, pov=(seat+1) % maximum)
        with self.assertRaisesRegex(ValueError, "perspective"):
            self.check(seats=maximum-1, paired=False, pov=maximum-1)
        for bad in (str(maximum), "-1", "+1", "01", "2.0", " 0", "", "９", "9"*40):
            command[index] = bad
            with self.subTest(view=bad), redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
                watch.parse_case(command)
        self.args = watch.parse_case(self.command)
        with self.assertRaisesRegex(ValueError, "perspective"):
            self.check(seats=paired, paired=False)
        with self.assertRaisesRegex(ValueError, "perspective"):
            self.check(pov=True)
        for invalid in (dict(seats=maximum), dict(seats=True), dict(seats=maximum+1, paired=False)):
            with self.assertRaisesRegex(ValueError, "roster"):
                self.check(**invalid)
        with redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
            watch.parse_case(self.base[:2] + ["--lobby", "--view", str(paired)])
        self.assertEqual(watch.parse_case(self.base[:2] + ["--view", "0"]).view, "0")

    def test_mismatched_stop_and_frame(self):
        for key, value in dict(tick=24, name="other", pov=-1, applied=7, first=7, rendered=0,
                               sourceSha256="old", frameSha256="other", seconds=0, distance=41,
                               yaw=180, pitch=43, centre=dict(x=3, y=2, z=1)).items():
            with self.subTest(key=key), self.assertRaises(ValueError):
                self.check(**{key: value})
        self.frame.write_bytes(self.frame.read_bytes()[:24])
        with self.assertRaisesRegex(ValueError, "image"):
            self.check(frameSha256=watch.digest(self.frame))

    def test_private_player_environment_and_live_compatibility(self):
        with patch.dict(os.environ, CROSSING_WATCH_REPLAY="old"):
            child = watch.player_environment(self.folder, vars(self.args))
            self.assertEqual(child["HOME"], child["CFFIXED_USER_HOME"])
            for key in ("HOME", "TMPDIR"):
                self.assertEqual(self.folder, Path(child[key]).parent)
            self.assertEqual("0", child["CROSSING_WATCH_INPUTS"])
            self.assertEqual(str(self.source.resolve()), child["CROSSING_WATCH_REPLAY"])
            run = self.folder / "live"
            run.mkdir()
            args = watch.parse_case(["--output", str(run), "--view", "west", "--ticks", "60"])
            child = watch.player_environment(run, vars(args))
            self.assertNotIn("CROSSING_WATCH_REPLAY", child)
            self.assertEqual("1", child["CROSSING_WATCH_RECORD"])
            self.assertEqual("10", child["CROSSING_WATCH_SPEED"])
            self.assertEqual("60", child["CROSSING_WATCH_WARMUP_TICKS"])
            self.assertEqual("old", os.environ["CROSSING_WATCH_REPLAY"])

    def test_paired_start_choices_belong_to_the_generated_survey(self):
        case = ["--output", str(self.folder / "valid"), "--lobby", "--starts"]
        for invalid in ("-1", "2147483648"):
            with redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
                watch.parse_case(case + [invalid])
        last = watch.parse_case(case + [str(TEST_DRAWS - 1)])
        config, _ = watch.prepare_case(last, Path(last.output), None, "player")
        self.assertEqual(watch_defaults.controls(config)["CROSSING_WATCH_STARTS"], str(TEST_DRAWS - 1))
        for count in (1, TEST_DRAWS):
            with self.subTest(count=count):
                fields = dict(pairedDraws=str(count), requested=str(count-1), starts=str(count-1), stamp="000000001234ABCD")
                line = f"Watch openings pairedDraws={count} requested={count-1} assigned={count-1} stamp={fields['stamp']}"
                self.assertEqual(watch_defaults.opening(line, fields, count-1), (count, count-1, count-1))
                if count > 1:
                    changed_fields = dict(fields, requested="0", starts=str(count-1))
                    changed_line = f"Watch openings pairedDraws={count} requested=0 assigned={count-1} stamp={fields['stamp']}"
                    self.assertEqual(watch_defaults.opening(changed_line, changed_fields, 0), (count, 0, count-1))
                    with self.assertRaises(ValueError):
                        watch_defaults.opening(changed_line, changed_fields, count-1)
                for bad in ("0", "01", "-1", str(2**31), str(count-1)):
                    wrong = line.replace(f"pairedDraws={count}", f"pairedDraws={bad}")
                    with self.assertRaises(ValueError):
                        watch_defaults.opening(wrong, dict(fields, pairedDraws=bad), count-1)
                beyond = line.replace(f"assigned={count-1}", f"assigned={count}")
                with self.assertRaises(ValueError):
                    watch_defaults.opening(beyond, dict(fields, starts=str(count)), count-1)
                beyond_req = line.replace(f"requested={count-1}", f"requested={count}")
                with self.assertRaises(ValueError):
                    watch_defaults.opening(beyond_req, dict(fields, requested=str(count)), count)
                with self.assertRaises(ValueError):
                    watch_defaults.opening(line.replace(f" requested={count-1}", ""), fields, count-1)
                with self.assertRaises(ValueError):
                    watch_defaults.opening(line, {k: v for k, v in fields.items() if k != "requested"}, count-1)
                with self.assertRaises(ValueError):
                    watch_defaults.opening(line, dict(fields, stamp="100000000234ABCD"), count-1)
                with self.assertRaises(ValueError):
                    watch_defaults.opening(line, fields, count)
                for changed in ("", line+"\n"+line):
                    with self.assertRaises(ValueError):
                        watch_defaults.opening(changed, fields, count-1)

    def test_live_lobby_clock_and_issue_control(self):
        live = self.base[:2]
        args = watch.parse_case(live + ["--lobby", "--speed", "8", "--warmup-ticks", "60",
                                        "--verify-live-issues"])
        self.assertEqual((args.lobby, args.speed, args.warmup_ticks, args.verify_live_issues), (True, 80, 60, True))
        self.assertEqual(11, watch.parse_case(live + ["--speed", "1.1"]).speed)
        for extra in (["--lobby"], ["--speed", "1"], ["--warmup-ticks", "60"], ["--verify-live-issues"]):
            with self.subTest(extra=extra), redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
                watch.parse_case(self.command + extra)
        for extra in (["--speed", "8.1"], ["--speed", "1.01"], ["--speed", "0.9"], ["--speed", "nan"],
                      ["--verify-live-issues", "--no-record"], ["--ticks", "60", "--warmup-ticks", "61"]):
            with self.subTest(extra=extra), redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
                watch.parse_case(live + extra)

    def test_invalid_requests(self):
        for extra in ([], ["--stop", "../other", "1"], ["--stop", "a", "-1"],
                      ["--stop", "a", "1", "--inputs", "-1"],
                      ["--stop", "a", "1", "--pose", "0", "0", "0", "nan", "10", "1"]):
            with self.subTest(extra=extra), redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
                watch.parse_case(self.base + extra)


def population_fixture(seats, steps, mobiles=100, *, loss=0, shares=None):
    # A field body may act before it dies on the same step. Keep the HQ
    # and any idle mobiles in the denominator without claiming their work.
    rows = []
    for seat in range(seats):
        opened = shares[seat] if shares else mobiles // seats + (seat < mobiles % seats)
        casualty = loss if seat == 0 else 0
        now = opened - casualty
        active = (80 // seats + (seat < 80 % seats)) if loss else opened
        extra = (5 // seats + (seat < 5 % seats)) if loss else 0
        row = {k: 0 for k in watch.POPULATION_COLUMNS}
        row.update(opening=opened+1, openingMobile=opened, live=now+1, mobile=now, buildings=1,
                   complete=now+1, sensing=now, casualties=casualty, minimum=now+1, maximum=now+1,
                   liveTicks=(now+1)*steps, activeMinimum=active+(extra if steps == 1 else 0),
                   activeMaximum=active+extra, actorTicks=active*steps+extra, mobileTicks=active*steps+extra,
                   movementTicks=active*steps)
        if loss or mobiles > 100:
            row.update(combatTicks=int(seat < 2), economyTicks=10 // seats + (seat < 10 % seats))
        rows.append(row)
    return dict({k: sum(row[k] for row in rows) for k in watch.POPULATION_COLUMNS}, seats=rows)


class WorkloadTests(unittest.TestCase):
    """Fabricated receipts for the launcher. The shared C# loader tests use real staged archives."""

    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        root = Path(temp.name)
        self.source = root / "work.rcm"
        self.source.write_bytes(b"synthetic live source")
        self.manifest = root / "work.rcm.json"
        self.folder = root / "output"
        self.command = ["--workload", str(self.source), "--cycles", "1", "--output", str(self.folder)]
        self.paired, self.maximum = watch.stops.participant_limits()
        self.reference(self.maximum)

    def reference(self, seats, ticks=2):
        self.ref = dict(version=4, active=100, seats=seats, population=population_fixture(seats, ticks, loss=1), paired=False, staged=True, controller="Computer",
                        activity=dict(movement=80, combat=2, economy=10, directed=1, sensing=99, actors=85,
                                      minimum=80 if ticks > 1 else 85, maximum=85, steps=ticks, actorTicks=80*ticks+5),
                        startTick=1, endTick=ticks+1, firstApplied=0, applied=seats+1, decisions=seats, controllers=1,
                        seed=68231, survey=1, rate=30, board="1111BBBB", surveyStamp="000000001111BBBB", rules="2222CCCC",
                        winner=-1, draw=self.maximum+1, moved=80, events=seats, damage=2**31, mobile=99,
                        sourceSha256=watch.digest(self.source), canonicalHash="A"*64, fullHash="B"*64,
                        openingFingerprint="C"*64, finalFingerprint="D"*64,
                        seatsHash=[f"{i:064X}" for i in range(seats)])
        self.manifest.write_text(json.dumps(self.ref))

    def movement_reference(self, seats):
        # A separate fixture for the four worker legs. Leave actual speed
        # and per-step motion verification to the game's real archive checks.
        self.reference(seats, ticks=80)
        self.ref.update(version=2, kind="movement", population=population_fixture(seats, 80), controller="Human", applied=400, players=400, decisions=0,
                        controllers=0, moved=0, events=0, damage=0, mobile=100, legTicks=20, strideMm=50,
                        arrivals=400, departures=400, distanceMm=400000,
                        activity=dict(movement=100, combat=0, economy=0, directed=100, sensing=100, actors=100,
                                      minimum=100, maximum=100, steps=80, actorTicks=8000))
        self.manifest.write_text(json.dumps(self.ref))

    def reject(self, *extra):
        with redirect_stderr(io.StringIO()) as message, self.assertRaises(SystemExit):
            watch.parse_case([*self.command, *extra])
        return message.getvalue().splitlines()[-1]

    def test_workload_uses_exact_cuts_and_no_aliases_even_at_two_seats(self):
        for seats in (self.paired, self.maximum):
            self.reference(seats)
            args = watch.parse_case([*self.command, "--view", str(seats-1), "--speed", "8"])
            self.assertEqual((args.ticks, args.warmup_ticks, args.active, args.seats, args.record, args.speed),
                             (2, 2, self.ref["active"], seats, True, 80))
            self.assertEqual(watch.resource_for(args), "player")
            for bad in ("east", "west", str(seats), "-1", "01"):
                with self.subTest(seats=seats, bad=bad):
                    self.assertIn(f"Choose all or a staged seat ID from 0 to {seats-1}", self.reject("--view", bad))
        for flags in (["--replay", str(self.source)], ["--no-record"], ["--lobby"], ["--compact"],
                      ["--west", "FarShore"], ["--seed", "68231"], ["--starts", "0"], ["--gpu"],
                      ["--verify-live-issues"], ["--stop", "held", "1"], ["--ticks", "3"], ["--warmup-ticks", "1"]):
            with self.subTest(flags=flags):
                self.reject(*flags)

    def test_combat_cue_trace_is_private_diagnostic_only(self):
        env = {watch_defaults.CUE_TRACE: "1"}
        args = watch.parse_case([*self.command, "--configuration", "defaults"])
        watch_defaults.preflight(env, args)
        self.assertTrue(watch_defaults.diagnostic_run(args, "IL2CPP", env))
        for field, invalid in (("timing", True), ("configuration", "fixed"), ("ticks", watch.MIN_TIMING_TICKS),
                               ("replay", str(self.source)), ("workload", None)):
            with patch.object(args, field, invalid), self.assertRaises(ValueError):
                watch_defaults.preflight(env, args)
        # Launch-only timing flags are absent from private retained cases.
        del args.timing
        watch_defaults.preflight(env, args)

    def test_listener_controls_require_one_private_functional_combat_cycle(self):
        env = {watch_defaults.CUE_TRACE: "cuts"}
        args = watch.parse_case([*self.command, "--configuration", "defaults", "--view", "0"])
        watch_defaults.preflight(env, args)
        for key, value in (("view", "all"), ("view", str(args.seats)), ("cycles", 2), ("seats", 1),
                           ("expected_damage", 0), ("record", False), ("configuration", "fixed"), ("timing", True)):
            with self.subTest(key=key), patch.object(args, key, value), self.assertRaises(ValueError):
                watch_defaults.preflight(env, args)
        for settings in (env | {"CROSSING_GPU_TAGS": "1"}, {watch_defaults.CUE_TRACE: "reset"}):
            with self.assertRaises(ValueError):
                watch_defaults.preflight(settings, args)

    def test_private_listener_switch_mute_and_real_slot_reuse(self):
        # Fabricated live endpoint. Watch owns the receipt checks while
        # the post-journal actions use real sources and private grants.
        args = self.stage("0", "--configuration", "defaults")
        invocation = self.folder / "invocation.json"
        record = watch_defaults.load(invocation)
        record["environment"][watch_defaults.CUE_TRACE] = "cuts"
        invocation.write_text(json.dumps(record))
        path = self.folder / "unity.log"
        packet = f'tick={self.ref["endTick"]} applied={self.ref["applied"]}'
        rows = (
            "Watch combatPull index=4 peak=0.11 listener=True cues=0,0,2,1,0,1|0,0,2,1,1,3\n"
            "Watch combatRetired generation=0 seat=0 index=5\n"
            f"Watch listenerCut cycle=0 generation=0 seat=0 destination=1 restored=0 grantsChanged=True {packet} "
            "running=1,3 before=4 quiet=5 restoredPull=6 muted=0\n"
            "Watch combatPull index=20 peak=0.11 listener=True cues=7,0,2,1,0,1|7,0,2,1,1,3\n"
            "Watch combatRetired generation=7 seat=0 index=21\n"
            f"Watch listenerCut cycle=1 generation=7 seat=0 destination=0 restored=0 grantsChanged=False {packet} "
            "running=1 before=20 quiet=21 restoredPull=22 muted=1\n"
            "Watch combatPool generations=2 combatGates=4 siteGates=0 retiredGates=0 unboundGates=0 "
            "mutedGates=0 mutedPulls=1 violations=0\n"
            "Watch combatAudio requested=offline started=True status=signal reason=none rate=48000 channels=2 "
            "pulls=25 samples=8192 peak=0.11 voices=6 plays=4 nearby=0 full=0 maxPlaying=2 maxMixed=2 signalPulls=2 "
            "overlapPulls=2 cues=4 sitePlays=0 trace=True isolated=True sourcePulls=2 listenerPulls=2\n"
            "Watch listenerShutdown desk=128 reserved=140 regular=180 stopped=True simulated=configuration-changed\n")
        text = path.read_text()
        def result(probes):
            path.write_text(text.replace(SIGNAL, probes))
            return watch.live_result(self.folder, args, "player")["device"]["listenerControl"]
        receipt = result(rows)
        self.assertEqual(receipt["reusedSlots"], [1])
        self.assertEqual(receipt["hardwareReset"], "untested")
        self.assertTrue(result(rows.replace("samples=8192", "samples=12"))["active"])
        for samples in (8, 10):
            with self.assertRaisesRegex(ValueError, "Insufficient listener renders"):
                result(rows.replace("samples=8192", f"samples={samples}"))
        # Only 1..4 and 7..20 can have active sources. Zero-sample
        # polls while waiting for quiet do not extend these windows.
        full = rows.replace("sourcePulls=2 ", "sourcePulls=18 ").replace("combatGates=4 ", "combatGates=36 ")
        self.assertTrue(result(full)["active"])
        for bad in (full.replace("sourcePulls=18 ", "sourcePulls=19 "),
                    full.replace("combatGates=36 ", "combatGates=37 ")):
            with self.assertRaisesRegex(ValueError, "Insufficient listener renders"):
                result(bad)
        # Both control windows have an occupied impact slot on one pull.
        sites = rows.replace("sitePlays=0 ", "sitePlays=4 ").replace("siteGates=0 ", "siteGates=34 ")
        self.assertTrue(result(sites)["active"])
        with self.assertRaisesRegex(ValueError, "Insufficient listener renders"):
            result(sites.replace("siteGates=34 ", "siteGates=35 "))
        for old, new in (("grantsChanged=True", "grantsChanged=False"), ("destination=1", "destination=0"),
                         ("restored=0", "restored=1"), ("muted=1", "muted=0"), ("mutedPulls=1", "mutedPulls=0"),
                         ("running=1,3", "running=3"), ("running=1 before", "running=2 before"),
                         ("before=4", "before=3"), ("quiet=21", "quiet=22"), ("restoredPull=6", "restoredPull=20"),
                         ("reserved=140", "reserved=180"), ("stopped=True", "stopped=False"),
                         ("simulated=configuration-changed", "simulated=hardware-reset"), (packet, "tick=0 applied=0")):
            with self.subTest(old=old), self.assertRaises(ValueError):
                result(rows.replace(old, new))
        record["environment"][watch_defaults.CUE_TRACE] = "1"
        invocation.write_text(json.dumps(record))
        with self.assertRaisesRegex(ValueError, "Unexpected listener controls"):
            result(rows)

    def test_cue_trace_respects_gpu_measurements_and_the_timing_boundary(self):
        # A trace changes the work being measured. Recheck saved invocations
        # under opposite host settings so shell variables cannot hide it.
        tags = {"CROSSING_GPU_TAGS": "1"}
        trace = {watch_defaults.CUE_TRACE: "1"}
        for ticks in (watch.MIN_TIMING_TICKS - 1, watch.MIN_TIMING_TICKS):
            with self.subTest(ticks=ticks):
                self.reference(self.paired, ticks)
                args = watch.parse_case([*self.command, "--configuration", "defaults"])
                with patch.dict(os.environ, tags):
                    self.assertEqual(watch.resource_for(args), "measure")
                    watch_defaults.preflight(tags, args)
                    if ticks < watch.MIN_TIMING_TICKS:
                        watch_defaults.preflight(trace, args)
                    else:
                        with self.assertRaisesRegex(ValueError, "short functional"):
                            watch_defaults.preflight(trace, args)
                del args.timing
                with patch.dict(os.environ, CROSSING_GPU_TAGS="0"), self.assertRaisesRegex(ValueError, "short functional"):
                    watch_defaults.preflight(tags | trace, args)

    def test_private_combat_trace_requires_the_bound_player_viewer(self):
        args = self.stage("0", "--configuration", "defaults")
        invocation = self.folder / "invocation.json"
        record = watch_defaults.load(invocation)
        record["environment"][watch_defaults.CUE_TRACE] = "1"
        invocation.write_text(json.dumps(record))
        path = self.folder / "unity.log"
        witness = "Watch combatPull index=4 peak=0.12 listener=True cues=0,0,2,1,0,1|0,0,2,1,1,3\n"
        summary = SIGNAL.replace("trace=False", "trace=True").replace("signalPulls=25", "signalPulls=1").replace(
            "overlapPulls=2", "overlapPulls=1").replace("cues=7", "cues=2")
        log = path.read_text().replace(SIGNAL, witness + RETIRED.replace("generation=3", "generation=0") + POOL + summary)
        path.write_text(log)
        result = watch.live_result(self.folder, args, "player")
        self.assertTrue(result["configurationComparison"]["diagnostic"])
        watch_defaults.require_combat_cues(result["device"]["combatAudio"], [(0, 0, 2, 1, 0), (0, 0, 2, 1, 1)])
        path.write_text(log.replace("0,0,2,1,", "0,1,2,1,"))
        with self.assertRaisesRegex(ValueError, "different listener"):
            watch.live_result(self.folder, args, "player")

    def test_short_controls_share_only_below_the_live_measurement_boundary(self):
        # Keep noise out of actual measurements. A functional archive must
        # not inherit the machine-wide quiet requirement just for being live.
        for ticks, expected in ((1, "player"), (59, "player"), (60, "measure"), (61, "measure")):
            with self.subTest(ticks=ticks), patch.dict(os.environ, CROSSING_GPU_TAGS="0"):
                self.reference(self.paired, ticks)
                args = watch.parse_case(self.command)
                self.assertEqual(watch.resource_for(args), expected)
                self.assertEqual(watch.short_workload(args), expected == "player")
                self.assertEqual(watch.resource_for(watch.parse_case([*self.command, "--timing"])), "measure")
                if expected == "player":
                    self.assertEqual(watch.resource_for(watch.parse_case(
                        [*self.command, "--metal-walkers", "verify"])), "player")
                else:
                    self.assertIn("Separate walker validation", self.reject("--metal-walkers", "verify"))
                with patch.dict(os.environ, CROSSING_GPU_TAGS="1"):
                    self.assertEqual(watch.resource_for(args), "measure")

    def test_workload_rejects_impossible_counts_even_with_positive_damage(self):
        activity = self.ref["activity"]
        for key, value in (("actors", 79), ("actors", 94), ("movement", 86), ("minimum", 86),
                           ("maximum", 86), ("actorTicks", 164), ("actorTicks", 166), ("actorTicks", 2**63),
                           ("directed", 2), ("steps", 1), ("combat", True), ("sensing", 100), ("extra", 0),
                           ("economy", -1)):
            with self.subTest(key=key, value=value):
                self.manifest.write_text(json.dumps(dict(self.ref, activity=dict(activity, **{key: value}))))
                self.assertIn("activity", self.reject())
        self.manifest.write_text(json.dumps(dict(self.ref, activity=None)))
        self.assertIn("activity", self.reject())
        self.reference(self.paired, 1)
        self.ref["activity"]["minimum"] -= 1
        self.manifest.write_text(json.dumps(self.ref))
        self.assertIn("activity", self.reject())
        # Count repeated participation over the whole interval in Int64.
        self.reference(self.maximum, 108000)
        self.ref.update(active=50000, mobile=50000, population=population_fixture(self.maximum, 108000, 50000))
        self.ref["activity"].update(movement=50000, actors=50000, minimum=50000,
                                    maximum=50000, actorTicks=50000*108000)
        self.manifest.write_text(json.dumps(self.ref))
        self.assertEqual(watch.workload_reference(self.source)[1], self.ref)

    def test_combined_population_excludes_storage_and_binds_all_seats(self):
        self.reference(self.paired)
        population = population_fixture(self.paired, 2, loss=1, shares=[48, 52])
        self.ref["population"] = population
        for d in (population, population["seats"][0]):
            d.update(housed=1, transit=1, queued=2, refitting=1, reserved=1)
        self.manifest.write_text(json.dumps(self.ref))
        args = watch.parse_case(self.command)
        self.assertEqual(args.opening_mobiles, "48,52")
        self.assertEqual(watch.ordinary_population(args.expected_population, self.paired, 2), population)
        self.assertEqual(population["opening"], 102)
        self.assertEqual(population["live"], 101)
        self.assertEqual(population["actorTicks"], 165)
        missing_fire = json.loads(json.dumps(population))
        for row in (missing_fire, *missing_fire["seats"]):
            row["combatTicks"] = 0
        self.manifest.write_text(json.dumps(dict(self.ref, population=missing_fire)))
        self.assertIn("opening cohort", self.reject())
        with self.assertRaisesRegex(ValueError, "live population"):
            watch.ordinary_population("|".join([":".join("0" for _ in watch.POPULATION_COLUMNS)] * 3), 2, 2)
        for key, value in (("live", 102), ("openingMobile", 102), ("mobile", 97), ("buildings", 3),
                           ("foundations", 1), ("casualties", 0), ("replacements", 1), ("actorTicks", 161),
                           ("refitting", 3), ("sensing", 102), ("activeMinimum", 81), ("liveTicks", 2**63),
                           ("seats", population["seats"][:-1]), ("housed", True), ("transit", -1)):
            with self.subTest(key=key):
                self.manifest.write_text(json.dumps(dict(self.ref, population=dict(population, **{key:value}))))
                self.assertIn("population", self.reject().lower())
        for version in (3, 4):
            old = dict(self.ref, version=version)
            del old["population"]
            self.manifest.write_text(json.dumps(old))
            self.assertIn("schema", self.reject())

    def test_workload_refuses_malformed_or_unbound_projection(self):
        for key, value in (("version", True), ("paired", True), ("staged", 1), ("startTick", 0),
                           ("firstApplied", 1), ("endTick", 1), ("applied", 0), ("controller", "Human"),
                           ("decisions", 0), ("controllers", -1), ("sourceSha256", "0"*64), ("events", 0),
                           ("version", 1), ("version", 2), ("damage", True), ("damage", -1), ("damage", 2**31*self.maximum),
                           ("moved", 0), ("mobile", 1), ("fullHash", "b"*64), ("seats", self.maximum+1),
                           ("seatsHash", self.ref["seatsHash"][:-1]), ("seatsHash", ["A"*64]*self.maximum),
                           ("rate", False), ("draw", self.maximum-1), ("winner", self.maximum)):
            with self.subTest(key=key):
                self.manifest.write_text(json.dumps(dict(self.ref, **{key: value})))
                self.reject()
        self.reference(self.paired+1)
        self.reject()
        self.reference(self.maximum)
        self.manifest.write_text('{"staged":true,' + json.dumps(self.ref)[1:])
        self.reject()
        self.manifest.unlink()
        self.reject()

    def test_workload_rejects_repairs_alone_and_missing_damage(self):
        self.assertGreater(self.ref["events"], 0)
        self.manifest.write_text(json.dumps(dict(self.ref, damage=0)))
        self.assertIn("positive combat damage", self.reject())
        del self.ref["damage"]
        self.manifest.write_text(json.dumps(self.ref))
        self.assertIn("schema", self.reject())

    def test_movement_requires_all_commands_legs_and_actor_steps(self):
        for count in (self.paired, self.maximum):
            self.movement_reference(count)
            args = watch.parse_case([*self.command, "--view", str(count-1)])
            self.assertEqual((args.ticks, args.warmup_ticks, args.speed, args.seats, watch.resource_for(args)),
                             (80, 80, 10, count, "measure"))
        for flags in (["--no-record"], ["--view", "west"], ["--ticks", "79"], ["--warmup-ticks", "81"]):
            self.reject(*flags)
        for key, value in (("version", 3), ("version", True), ("kind", "active-roster"), ("controller", "Computer"),
                           ("staged", False), ("paired", True), ("firstApplied", 1), ("winner", 0), ("moved", 1),
                           ("events", 1), ("damage", 1), ("damage", False), ("controllers", 1), ("decisions", 1),
                           ("mobile", 101), ("applied", 399), ("players", 399), ("players", 400.0), ("arrivals", 399),
                           ("departures", 401), ("arrivals", 400.0), ("distanceMm", 399999), ("distanceMm", 400000.0),
                           ("strideMm", 49), ("legTicks", 19), ("rate", 31), ("extra", 0), ("sourceSha256", "0"*64)):
            with self.subTest(key=key, value=value):
                self.manifest.write_text(json.dumps(dict(self.ref, **{key: value})))
                self.reject()
        for key in ("kind", "damage", "activity", "players", "legTicks", "strideMm", "arrivals", "departures", "distanceMm"):
            with self.subTest(missing=key):
                self.manifest.write_text(json.dumps({k: v for k, v in self.ref.items() if k != key}))
                self.assertIn("schema", self.reject())
        for change in (dict(movement=99), dict(directed=99), dict(sensing=99), dict(combat=1), dict(economy=1),
                       dict(minimum=99, actorTicks=7999)):
            with self.subTest(change=change):
                self.manifest.write_text(json.dumps(dict(self.ref, activity=dict(self.ref["activity"], **change))))
                self.assertIn("movement", self.reject())
        # Complete aggregate counts for just three legs, or for shorter legs,
        # must not be paid as a full interval even if the distances add up.
        for legs, duration in ((3, 20), (4, 19), (5, 16)):
            steps, orders = legs*duration, legs*100
            short = dict(self.ref, endTick=1+steps, legTicks=duration, players=orders, applied=orders,
                         arrivals=orders, departures=orders, distanceMm=steps*5000,
                         activity=dict(self.ref["activity"], steps=steps, actorTicks=100*steps))
            self.manifest.write_text(json.dumps(short))
            self.assertIn("movement legs", self.reject())
        # Halving the declared rate and all its dependents preserves every
        # arithmetic relation. It must still fail before player admission.
        shortened = dict(self.ref, rate=15, endTick=41, legTicks=10, distanceMm=200000,
                         activity=dict(self.ref["activity"], steps=40, actorTicks=4000))
        self.manifest.write_text(json.dumps(shortened))
        self.assertIn("isolated", self.reject())

    def test_movement_dry_run_binds_only_the_requested_human_controls(self):
        self.movement_reference(self.maximum)
        self.enterContext(patch.object(watch, "ROOT", self.folder.parent / "project"))
        with patch("sys.argv", ["watch.py", *self.command, "--dry-run"]), patch.object(watch, "capture") as run, \
                patch.object(watch, "check_player") as player, redirect_stdout(io.StringIO()):
            watch.main()
        run.assert_not_called()
        player.assert_not_called()
        config = watch_defaults.load(self.folder / "case.json")
        env = watch.player_environment(self.folder, config)
        self.assertEqual(env["CROSSING_WATCH_MOVEMENT"], "1")
        self.assertEqual(env["CROSSING_WATCH_EXPECTED_MOVEMENT"], "400,20,50,400,400,400000")
        self.assertEqual(env["CROSSING_WATCH_EXPECTED_ACTIVITY"], "100,0,0,100,100,100,100,100,80,8000")
        self.assertEqual(env["CROSSING_WATCH_EXPECTED_DAMAGE"], "0")
        args = watch.parse_case(self.command)
        self.assertEqual(watch.bind_workload(args, self.folder), self.ref)
        for key, value in (("movement", False), ("movement", 1), ("expected_movement", "400,20,50,400,400,399999"),
                           ("expected_activity", ""), ("ticks", 79)):
            with self.subTest(key=key), patch.object(args, key, value), self.assertRaisesRegex(ValueError, "controls"):
                watch.bind_workload(args, self.folder)

    def test_workload_dry_run_pins_source_and_reference_without_a_player(self):
        # The dispatcher may keep its per-test TMPDIR under the real checkout.
        # Exercise the same boundary between a fixture project and its outputs.
        project = self.folder.parent.resolve() / "project"
        project.mkdir()
        self.enterContext(patch.object(watch, "ROOT", project))
        inside = project / self.folder.name
        with patch("sys.argv", ["watch.py", *self.command[:-1], str(inside), "--dry-run"]), \
                self.assertRaisesRegex(SystemExit, "outside the checkout"):
            watch.main()
        self.assertFalse(inside.exists())
        with patch("sys.argv", ["watch.py", *self.command, "--dry-run"]), patch.object(watch, "capture") as run, \
                patch.object(watch, "check_player") as player, redirect_stdout(io.StringIO()):
            watch.main()
        run.assert_not_called()
        player.assert_not_called()
        args = watch.parse_case(self.command)
        config = json.loads((self.folder / "case.json").read_text())
        with patch.dict(os.environ, CROSSING_WATCH_MOVEMENT="1", CROSSING_WATCH_EXPECTED_MOVEMENT="stale"):
            env = watch.player_environment(self.folder, config)
        self.assertNotIn("CROSSING_WATCH_MOVEMENT", env)
        self.assertNotIn("CROSSING_WATCH_EXPECTED_MOVEMENT", env)
        self.assertEqual(env["CROSSING_WATCH_WORKLOAD"], str(self.source.resolve()))
        self.assertEqual(env["CROSSING_WATCH_SOURCE_SHA256"], watch.digest(self.source))
        self.assertEqual(env["CROSSING_WATCH_CANONICAL_HASH"], self.ref["canonicalHash"])
        self.assertEqual(env["CROSSING_WATCH_EXPECTED_DAMAGE"], str(self.ref["damage"]))
        self.assertEqual(env["CROSSING_WATCH_EXPECTED_ACTIVITY"], "80,2,10,1,99,85,80,85,2,165")
        self.assertNotIn("CROSSING_WATCH_SEED", env)
        self.assertEqual(watch.bind_workload(args, self.folder), self.ref)
        for item in (self.source, self.manifest, self.folder / "workload.json"):
            original = item.read_bytes()
            item.write_bytes(original + b" ")
            with self.assertRaises(ValueError):
                watch.bind_workload(args, self.folder)
            item.write_bytes(original)

    def stage(self, view, *flags):
        args = watch.parse_case([*self.command, "--view", view, *flags])
        folder = self.folder
        watch.prepare_case(args, folder, None, "player")
        ref = self.ref
        pov = -1 if view == "all" else int(view)
        fields = {key: ref[key] for key in ("seed", "board", "survey", "rules", "rate", "seats", "paired", "draw",
                                           "active", "startTick", "firstApplied", "openingFingerprint", "sourceSha256")}
        fields.update(pov=pov, stamp=ref["surveyStamp"], lobby=False, speedTenths=10, warmupTicks=args.ticks)
        self.features = live_capture(folder, args, " ".join(f"{k}={v}" for k, v in fields.items()))
        if ref.get("kind") == "movement":
            with (folder / "unity.log").open("a") as log:
                log.write("Watch movement proof=400,20,50,400,400,400000\n")
                log.write(f"Watch validated hash={ref['sourceSha256']} canonical={ref['canonicalHash']} "
                          f"start={ref['openingFingerprint']} ticks=5000000 frequency=10000000\n")
                for cycle in range(args.cycles + 1):
                    log.write(f"Watch costs cycle={cycle} opening={ref['openingFingerprint']} "
                              "restoreAndSetup=2500000 live=40000000 verifyAndSave=1000000\n")
        states = ["cycle,tick,winner,seat,hash"]
        receipts = ["cycle,startTick,endTick,applied,winner,pov,speedTenths,staged,controller,decisions,controllers,"
                    "moved,events,damage,mobile,finalFingerprint,fullHash,canonicalHash,recordingSha256,"
                    "movement,combat,economy,directed,sensing,actors,minimum,maximum,steps,actorTicks,population"]
        memory = ["cycle,stage,tick,allocated,reserved,monoUsed,collections"]
        frames = ["cycle,pollFrame,tick,wallSeconds,rendered,stamp,cpuMs,mainMs,renderMs,gpuMs,collections,"
                  "stepMs,reportMs,updateMs,presentMs,submitMs,contacts,events,workerStepMs,workerReportMs,publishMs,workerQueueMs,readyToPollMs,reportAgeMs,completeStamp,firstSubmitStamp,gpuEvidence," + ",".join(watch.ALLOCATION_FIELDS)]
        end = ref["endTick"]
        for cycle in range(args.cycles + 1):
            path = folder / f"cycle-{cycle}.rcm"
            path.write_bytes(b"synthetic archive compressed by another runtime")
            states.extend(f"{cycle},{end},-1,{seat},{packet}" for seat, packet in enumerate(ref["seatsHash"]))
            if ref.get("kind") == "movement":
                counters, activity = "Human,0,0,0,0,0,100", "100,0,0,100,100,100,100,100,80,8000"
            else:
                counters = f"Computer,{args.seats},1,80,{args.seats},{ref['damage']},99"
                activity = f"80,2,10,1,99,85,80,85,{args.ticks},{80*args.ticks+5}"
            receipts.append(f"{cycle},1,{end},{ref['applied']},-1,{pov},10,True,{counters},"
                            f"{ref['finalFingerprint']},{ref['fullHash']},{ref['canonicalHash']},{watch.digest(path)},{activity},{watch.population_row(ref['population'])}")
            memory.extend(f"{cycle},{stage},{tick},100,200,20,0"
                          for stage, tick in (("open", 1), ("active", end), ("idle", 0)))
            for tick in range(1, end+1):
                frame = cycle * end + tick
                frames.append(f"{cycle},{frame},{tick},{frame/30},{frame},{frame},10,6,3,2,0,1,2,4,2,3,90,2,.4,.6,3,.2,1.8,2.5,{frame+2},{frame},Consistent,"
                              + ("-1,-1,-1,-1" if tick == 1 else "100,300,0,20"))
        for name, data in (("seats", states), ("workload", receipts), ("memory", memory), ("frames", frames)):
            (folder / (name + ".csv")).write_text("\n".join(data) + "\n")
        return args

    def test_movement_needs_exact_player_proof_and_both_replayed_cycles(self):
        self.movement_reference(self.maximum)
        args = self.stage(str(self.maximum-1))
        check = lambda: watch.live_result(self.folder, args, "player")
        result = check()
        self.assertEqual(result["workloadKind"], "movement")
        self.assertEqual(result["movement"], dict(players=400, legTicks=20, strideMm=50, arrivals=400,
                                                  departures=400, distanceMm=400000))
        self.assertEqual([row["moved"] for row in result["workload"]], ["0", "0"])
        self.assertEqual(result["activity"]["actorTicks"], 8000)
        self.assertEqual(result["workloadClock"]["status"], "measured")
        log = self.folder / "unity.log"
        original = log.read_text()
        proof = "Watch movement proof=400,20,50,400,400,400000\n"
        self.assertIn(proof, original)
        for bad in ("", proof*2, proof.replace("400000", "399999"), proof.replace("proof=", "proof=0"),
                    proof.replace("20,50", "50,20"), proof.rstrip()+" extra\n"):
            log.write_text(original.replace(proof, bad))
            with self.assertRaisesRegex(ValueError, "movement proof"):
                check()
        log.write_text(original.replace(proof, "") + proof)
        with self.assertRaisesRegex(ValueError, "movement proof"):
            check()
        log.write_text(original)
        path = self.folder / "workload.csv"
        lines = path.read_text().splitlines()
        for cycle in (0, 1):
            for before, after in (("Human", "Computer"), (",8000", ",7999"), ("400,-1", "399,-1")):
                modified = lines.copy()
                modified[cycle+1] = modified[cycle+1].replace(before, after)
                path.write_text("\n".join(modified))
                with self.assertRaisesRegex(ValueError, f"Cycle {cycle}"):
                    check()

    def test_short_workload_requires_exact_packets_and_controls_including_warmup(self):
        args = self.stage(str(self.maximum-1))
        check = lambda: watch.live_result(self.folder, args, "player")
        valid = check()
        self.assertTrue(valid["functional"])
        self.assertEqual(valid["workloadKind"], "active-roster")
        self.assertNotIn("movement", valid)
        log = self.folder / "unity.log"
        original = log.read_text()
        log.write_text(original + "Watch movement proof=400,20,50,400,400,400000\n")
        with self.assertRaisesRegex(ValueError, "Unexpected Watch movement"):
            check()
        log.write_text(original)
        self.assertEqual(valid["activity"], self.ref["activity"])
        self.assertNotIn("cycles", valid)
        self.assertEqual(valid["workload"][-1]["endTick"], str(1+args.ticks))
        self.assertEqual(len(valid["seats"]), (args.cycles+1)*self.maximum)
        self.assertEqual(valid["files"]["workload.json"], watch.digest(self.manifest))
        path = self.folder / "workload.csv"
        head, first, second = path.read_text().splitlines()
        for i, key in enumerate(head.split(",")):
            with self.subTest(wrong=key):
                fields = first.split(",")
                fields[i] = "X"
                path.write_text("\n".join([head, ",".join(fields), second]))
                with self.assertRaises(ValueError):
                    check()
        path.write_text("\n".join([head, first, second]))
        for item, before, after in (
            ("player.txt", "firstApplied=0", "firstApplied=1"),
            ("player.txt", "paired=False", "paired=True"),
            ("player.txt", f"pov={self.maximum-1}", "pov=-1"),
            ("seats.csv", self.ref["seatsHash"][-1], "E"*64),
            ("memory.csv", "0,active,3", "0,active,2"),
            ("frames.csv", "0,1,1,0.03333333333333333,1,", "0,1,1,0.03333333333333333,0,"),
            ("cycle-1.rcm", "archive", "replacement")):
            with self.subTest(file=item, before=before):
                path = self.folder / item
                original = path.read_text()
                self.assertIn(before, original)
                path.write_text(original.replace(before, after, 1))
                with self.assertRaises(ValueError):
                    check()
                path.write_text(original)

    def test_measured_workload_keeps_full_observation_window_at_absolute_end(self):
        self.reference(self.paired, watch.MIN_TIMING_TICKS)
        args = self.stage("all")
        result = watch.live_result(self.folder, args, "player")
        self.assertEqual(result["workload"][-1]["pov"], "-1")
        self.assertEqual(result["seats"][-1]["tick"], str(self.ref["endTick"]))
        self.assertEqual(len(result["cycles"]), args.cycles)
        self.assertNotIn("functional", result)
        frames = self.folder / "frames.csv"
        frames.write_text("\n".join(frames.read_text().splitlines()[:-1]))
        with self.assertRaisesRegex(ValueError, "full observation window"):
            watch.live_result(self.folder, args, "player")

    def test_staged_loop_binds_all_costs_to_the_recorded_start(self):
        # Synthetic Stopwatch frequency is deliberately unlike the GPU timer.
        # Skip a full-loop claim for absent logs. Fail a partial or foreign clock.
        self.reference(self.paired, watch.MIN_TIMING_TICKS)
        args = self.stage("all")
        result = lambda: watch.live_result(self.folder, args, "player")
        missing = result()
        self.assertFalse(any(n.startswith("Diagnostic Watch") for n in missing["notes"]))
        self.assertEqual(missing["workloadClock"], {"status": "missing"})
        self.assertEqual(missing["cycles"][0]["liveLoop"], {"status": "missing"})
        log = self.folder / "unity.log"
        original = log.read_text()
        r = self.ref
        stamp = (f"Watch validated hash={r['sourceSha256']} canonical={r['canonicalHash']} "
                 f"start={r['openingFingerprint']} ticks=5000000 frequency=10000000\n")
        costs = [f"Watch costs cycle={i} opening={r['openingFingerprint']} restoreAndSetup=2500000 "
                 f"live={seconds*10000000} verifyAndSave=1000000\n" for i, seconds in enumerate((6, 4))]
        complete = stamp + "".join(costs)
        log.write_text(original + complete)
        data = result()
        self.assertEqual(data["workloadClock"], dict(status="measured", frequency=10000000, validationSeconds=.5))
        cycle, = data["cycles"]
        self.assertEqual(cycle["simulationRateScope"], "post-transition")
        self.assertAlmostEqual(cycle["simulationTicksPerSecond"], 30)
        self.assertAlmostEqual(cycle["pollSpan"]["simulationTicksPerSecond"], 30)
        self.assertEqual(cycle["liveLoop"], dict(status="measured", ticks=args.ticks, seconds=4,
                                                simulationTicksPerSecond=args.ticks/4,
                                                restoreAndSetupSeconds=.25, verifyAndSaveSeconds=.1))
        for changed in (stamp, "".join(costs), stamp+costs[1]+costs[0], complete+costs[1], stamp+complete,
                        complete.replace("cycle=1", "cycle=0"), complete.replace(r["sourceSha256"], "0"*64),
                        complete.replace(r["canonicalHash"], "0"*64), complete.replace("opening=C", "opening=F"),
                        complete.replace("start=C", "start=F"), complete.replace("ticks=5", "ticks=-5"),
                        complete.replace("frequency=10000000", "frequency=1000"),
                        complete.replace("frequency=10000000", "frequency=0"),
                        complete.replace("live=40000000", "live=10000000"),
                        complete.replace("live=60000000", "live=0"), complete.replace("live=4", "live=true"),
                        complete.replace("verifyAndSave=1000000", f"verifyAndSave={2**63}")):
            with self.subTest(clock=changed), self.assertRaises(ValueError):
                log.write_text(original + changed)
                result()

    def test_cumulative_walkers_cannot_prove_cycle_activation(self):
        self.reference(self.paired, watch.MIN_TIMING_TICKS)
        args = self.stage("all")
        before = walker_snapshot(50, 2, busy=10)
        after = walker_snapshot(109, 35, busy=11)
        first = self.folder / "walkers-0.json"
        first.write_text(json.dumps(before))
        def read(snapshot):
            (self.folder / "walkers-1.json").write_text(json.dumps(snapshot))
            result = watch.live_result(self.folder, args, "player")
            saved = result["configurationComparison"]["executions"]["walkerSnapshots"]
            self.assertEqual(saved[1]["Dispatches"], snapshot["Dispatches"])
            return result["cycles"][0]["walkers"]
        valid = read(after)
        self.assertEqual(valid["status"], "active")
        self.assertEqual(valid["lastSubmission"], dict(Session=35, Sequence=109))
        # Production leaves verification-only cameras disabled. Preserve
        # the raw values and withhold camera completion from measured work.
        for key in ("MainRendered", "MirrorRendered"):
            self.assertEqual(after[key], 0)
            self.assertNotIn(key, valid["delta"])
            invalid = read(dict(after, **{key: 1}))
            self.assertEqual(invalid["status"], "unverified")
            self.assertNotIn("delta", invalid)
        for key in ("Frames", "Busy", "Fallbacks", "Dispatches", "Commands", "Enrolled", "BytesUploaded",
                    "NativeDirtyRows", "RetainedInputFrames", "RepeatedFallbacks", "RedrawFrames", "RedrawRows",
                    "PageMarkers", "TailMarkers", "LateInvalidations", "Readbacks", "Fences", "BytesRead"):
            self.assertEqual(valid["delta"][key], after[key]-before[key])
        for change in (before, dict(after, Session=2), dict(after, Sequence=108), dict(after, Busy=10),
                       dict(after, MainRendered=-1), dict(after, RepeatedFallbacks=2),
                       dict(after, Dispatches=0), dict(after, UnknownField=0)):
            with self.subTest(snapshot=change):
                sample = read(change)
                self.assertEqual(sample["status"], "unverified")
                self.assertNotIn("delta", sample)
        with self.assertRaisesRegex(ValueError, "backwards"):
            read(dict(after, BytesUploaded=0))
        # Flat counters can prove zero submissions only with empty views.
        frames = self.folder / "frames.csv"
        frames.write_text(frames.read_text().replace(",90,2,.4,", ",0,2,.4,"))
        empty = read(before)
        self.assertEqual(empty["status"], "no-contacts")
        self.assertEqual(empty["delta"]["Frames"], 0)
        self.assertIsNone(empty["lastSubmission"])
        self.assertTrue({"MainRendered", "MirrorRendered"}.isdisjoint(empty["delta"]))

    def test_clean_pair_rechecks_raw_logs_controls_and_scoped_outcomes(self):
        root = self.folder.parent
        def retain(label, configuration, width):
            self.folder = root / label
            self.command[-1] = str(self.folder)
            args = self.stage("all", "--configuration", configuration, "--resolution", str(width), "1024")
            result = watch.live_result(self.folder, args, "A"*64)
            watch.save_summary(self.folder, dict(result, features=self.features))
            return self.folder
        fixed = retain("fixed", "fixed", 1700)
        defaults = retain("defaults", "defaults", 1700)
        other = retain("other", "defaults", 1701)
        report = watch_defaults.compare(fixed, defaults)
        self.assertEqual(report["matchedPackets"], 2*self.maximum)
        self.assertEqual((report["presentation"], report["speakerOutput"]), ("untested", "untested"))
        self.assertEqual(report["fixed"]["device"]["combatAudio"]["status"], "disabled")
        self.assertTrue(report["defaults"]["device"]["combatAudio"]["overlap"])
        self.assertEqual(report["defaultsCoverage"]["reducedGenerations"], [])
        self.assertEqual(report["defaultsCoverage"]["sensors"]["gpu"], "sampled")
        self.assertEqual(report["defaultsCoverage"]["timing"], "functional-only")
        self.assertNotIn("cycles", report["defaults"])
        diff = report["configurationComparison"]
        self.assertEqual(set(diff["observed"]), {"audio", "adaptive", "memory"})
        self.assertEqual(set(diff["local"]), {"pacing", "workload"})
        control = report["fixed"]["configurationComparison"]
        self.assertEqual(control["declaredDifferences"]["graphicsSwitches"], ["-force-gfx-jobs", "native"])
        self.assertEqual(control["observed"]["architecture"], "arm64")
        self.assertEqual(control["observed"]["paths"]["plants"], "routed")
        self.assertEqual(control["executions"]["plantProbeRows"], 1)
        self.assertEqual(control["executions"]["plants"], 2)
        self.assertFalse(control["diagnostic"])
        self.assertIn("unforcedGraphics", control["unknown"])
        self.assertIn("fullFrameGpuDuration", control["unknown"])
        for pair in ((defaults, fixed), (fixed, other)):
            with self.assertRaises(ValueError):
                watch_defaults.compare(*pair)
        path = defaults / "unity.log"
        path.write_text(path.read_text().replace("peak=0.13", "peak=0.25"))
        with self.assertRaisesRegex(ValueError, "raw inputs"):
            watch_defaults.compare(fixed, defaults)

    def test_recomputed_defaults_cannot_hide_undeclared_catalogue_drift(self):
        fixed = self.folder
        for profile in ("fixed", "defaults"):
            if profile == "defaults":
                self.folder = fixed.parent / "changed"
                self.command[-1] = str(self.folder)
            args = self.stage("all", "--configuration", profile)
            if profile == "defaults":
                log = self.folder / "unity.log"
                log.write_text(log.read_text().replace("trimMs:250", "trimMs:251"))
            watch.save_summary(self.folder, watch.live_result(self.folder, args, "A"*64))
        with self.assertRaisesRegex(ValueError, "Uncontrolled local settings"):
            watch_defaults.compare(fixed, self.folder)

    def test_each_live_result_requires_the_game_profile_and_effective_path(self):
        args = self.stage("all")
        def check():
            return watch.live_result(self.folder, args, "player")
        path = self.folder / "unity.log"
        original = path.read_text()
        for before, after in (("Watch profile", "Stale profile"), ("trimMs:250 locked", "trimMs:251 locked"),
                              ("locked=none", "locked=hdr"), ("hdr=Auto", "hdr=Off"),
                              ("phase=start configuration=fixed", "phase=start configuration=defaults"),
                              ("scale=1 fps", "scale=0.9 fps"), ("target=60", "target=30"),
                              ("NativeGraphicsJobs", "SingleThreaded"), ("workers=1", "workers=2"),
                              ("shared RG16", "separate RGBA32 overlay"), ("trace mesh True", "trace mesh False"),
                              ("plant path routed", "plant path alternate"), ("indexed=0", "indexed=1")):
            with self.subTest(before=before), self.assertRaises(ValueError):
                self.assertIn(before, original)
                path.write_text(original.replace(before, after))
                check()
        path.write_text(original)
        walkers = self.folder / "walkers-0.json"
        raw = walkers.read_bytes()
        walkers.write_text(json.dumps(dict(watch_defaults.load(walkers), Mode="reference")))
        with self.assertRaisesRegex(ValueError, "submission path"):
            check()
        walkers.write_bytes(raw)
        launch = self.folder / "invocation.json"
        record = watch_defaults.load(launch)
        launch.write_text(json.dumps(dict(record, architecture="x86_64")))
        with self.assertRaisesRegex(ValueError, "invocation"):
            check()
        record["environment"]["CROSSING_CANDIDATE_SERIAL"] = "1"
        launch.write_text(json.dumps(record))
        self.assertTrue(check()["configurationComparison"]["diagnostic"])

    def test_native_activation_bound_to_live_request_and_observed_work(self):
        args = self.stage("all")
        path = self.folder/"unity.log"
        original = path.read_text()
        launch = self.folder/"invocation.json"
        run = watch_defaults.load(launch)
        def capture(text):
            path.write_text(original + text)
            launch.write_text(json.dumps(run))
            result = watch.live_result(self.folder, args, "player")
            return result["configurationComparison"]["executions"].get("native")

        # Synthetic producer labels. Mask values are intentionally unrelated
        # to production bit assignments. They do not identify any particular use.
        def lifetime(combat, reservations=True):
            labels = "Due|Spatial|Movement|Routing|Knowledge|Planning|Reservations|Impacts|Publication"
            lists = "Knowledge|Reservations" if reservations else "Knowledge"
            if combat:
                labels += "|Combat"
                lists += "|Combat"
            mask = lambda names: (1 << len(names.split("|"))) - 1
            return ("Watch native actors playback=False worlds=1 rows=91 positionWrites=33 vitalWrites=3 "
                    "allocations=5 releases=5 peakBytes=40 liveBytes=0 bitSets=3 nativeLists=4 appends=8 "
                    f"columns={mask(labels)} writtenLists={mask(lists)} phaseCopyBytes=0 "
                    f"attachedUses={labels} appendedUses={lists}\n")
        directed = lifetime(False)
        storage = lifetime(True)
        lens = "PROJECTION control=1 checked=7 primaryBurst=True mirror=True mirrorBurst=True\n"
        streams = "Watch projection streams partitions=4 merged=6 pending=False primary=2 reflection=2\n"
        ready = "Candidate processor Burst ready=True\n"
        targets = "candidate serial=False failed=False scalarWords=4 vectorWords=0 "
        sight = targets + "burstWords=2 combatWords=0 sightWords=6 burstCombatWords=0 burstSightWords=2\n"
        auto = targets + "burstWords=3 combatWords=3 sightWords=4 burstCombatWords=1 burstSightWords=2\n"
        self.assertIsNone(capture(directed*2 + streams))
        with self.assertRaisesRegex(ValueError, "Unrequested"):
            capture(ready+sight)
        run["environment"]["CROSSING_CANDIDATE_TRACE"] = "1"
        observed = capture(ready+sight+directed*2)
        with self.assertRaisesRegex(ValueError, "Missing native"):
            watch_defaults.require_activation(observed)
        run["environment"]["CROSSING_PROJECTION_CHECK"] = "1"
        observed = capture(ready+sight+directed*2+lens+streams)
        self.assertEqual([r["cycle"] for r in observed["actors"]], [0, 1])
        self.assertEqual(observed["candidates"]["burstCombatWords"], 0)
        watch_defaults.require_activation(observed)
        with self.assertRaisesRegex(ValueError, "crossfire list"):
            watch_defaults.require_activation(observed, crossfire=True)
        with self.assertRaisesRegex(ValueError, "auto-combat"):
            watch_defaults.require_activation(capture(ready+sight+storage*2+lens+streams), crossfire=True)

        valid = ready + auto + storage*2 + lens + streams
        watch_defaults.require_activation(capture(valid), crossfire=True)
        # Ordered movement proposals and AI seat work now append to native lists.
        expanded = valid.replace("writtenLists=7", "writtenLists=31").replace(
            "nativeLists=4", "nativeLists=7").replace("appendedUses=Knowledge", "appendedUses=Movement|Planning|Knowledge")
        current = capture(expanded)
        watch_defaults.require_activation(current, crossfire=True)
        self.assertEqual(current["actors"][0]["appendedUses"],
                         ["Movement", "Planning", "Knowledge", "Reservations", "Combat"])
        with self.assertRaisesRegex(ValueError, "Unknown or inconsistent"):
            capture(expanded.replace("appendedUses=Movement", "appendedUses=Other"))
        with self.assertRaisesRegex(ValueError, "without attached"):
            capture(expanded.replace("Due|Spatial|Movement", "Due|Spatial|Threats"))
        historical = "".join(line.split(" attachedUses=")[0] + "\n" for line in valid.splitlines())
        with self.assertRaisesRegex(ValueError, "Raw masks"):
            capture(historical)
        missing_warmup = valid.replace(storage, lifetime(True, reservations=False), 1)
        partial = capture(missing_warmup)
        with self.assertRaisesRegex(ValueError, "column or list"):
            watch_defaults.require_activation(partial)
        for before, after in ((storage, ""), ("allocations=5", "allocations=4"), ("liveBytes=0", "liveBytes=3"),
                              ("attachedUses=", "old="), ("Publication", "Unknown"), ("Due|Spatial", "Due|Due"),
                              ("appends=8", "appends=0"), ("pending=False", "pending=True"),
                              ("reflection=2", "reflection=1"), (streams, ""), (lens, ""),
                              ("primaryBurst=True", "primaryBurst=False"), ("mirrorBurst=True", "mirrorBurst=False"),
                              (ready, ""), (auto, auto*2), ("ready=True","ready=False"),
                              ("serial=False", "serial=True"), ("failed=False", "failed=True"),
                              ("burstWords=3", "burstWords=4"), ("scalarWords=4","scalarWords=2"),
                              ("combatWords=3 sightWords=4", "combatWords=0 sightWords=7")):
            with self.subTest(change=before), self.assertRaises(ValueError):
                capture(valid.replace(before,after,1))
        # Trace integrity and execution coverage have distinct failure modes.
        empty = targets + "burstWords=0 combatWords=4 sightWords=0 burstCombatWords=0 burstSightWords=0\n"
        no_views = "Watch projection streams partitions=0 merged=0 pending=False primary=0 reflection=0\n"
        for sample in (ready+empty+directed*2+lens+streams, ready+sight+directed*2+no_views,
                       valid.replace("vitalWrites=3", "vitalWrites=0", 1),
                       valid.replace("Publication", "Threats", 1)):
            partial = capture(sample)
            with self.assertRaises(ValueError):
                watch_defaults.require_activation(partial)
        run["environment"]["CROSSING_PROJECTION_CHECK"] = "managed"
        run["environment"]["CROSSING_CANDIDATE_SERIAL"] = "1"
        partial = capture(ready.replace("True","False")+empty.replace("serial=False","serial=True")+directed*2+
                          lens.replace("control=1","control=managed").replace("Burst=True","Burst=False")+no_views)
        with self.assertRaises(ValueError):
            watch_defaults.require_activation(partial)

    def test_metal_tag_request_requires_matching_complete_raw_pair(self):
        args = self.stage("all")
        def check():
            return watch.live_result(self.folder, args, "player")
        trace = self.folder / "metal.csv"
        info = self.folder / "gpu-info.json"
        trace.write_text("unrequested")
        with self.assertRaisesRegex(ValueError, "unexpected Metal trace"):
            check()
        invocation = self.folder / "invocation.json"
        request = json.loads(invocation.read_bytes())
        request["environment"]["CROSSING_GPU_TAGS"] = "1"
        request["environment"]["CROSSING_GPU_CONTROL"] = "triplet"
        invocation.write_text(json.dumps(request))
        with self.assertRaisesRegex(ValueError, "Missing .*gpu-info.json"):
            check()
        info.write_text("{}")
        with patch.object(watch.watch_graphics, "clock", return_value={"events": 4}) as verify:
            result = check()
            self.assertTrue(result["configurationComparison"]["diagnostic"])
            verify.assert_called_once_with(self.folder, result["player"], args.cycles)
            self.assertEqual(result["taggedBuffers"], {"events": 4})
            for path in (info, trace):
                self.assertEqual(result["files"][path.name], watch.digest(path))

        del request["environment"]["CROSSING_GPU_CONTROL"]
        invocation.write_text(json.dumps(request))
        with self.assertRaisesRegex(ValueError, "Missing .*frame-gpu.csv"):
            check()
        ledger = self.folder / "frame-gpu.csv"
        ledger.write_text("controlled")
        with patch.object(watch.watch_graphics, "clock",
                          return_value={"events": 4, "queueFrames": {"status": "inconclusive"}}):
            result = check()
            self.assertEqual(result["queueFrames"]["status"], "inconclusive")
            self.assertEqual(result["taggedBuffers"], {"events": 4})
            self.assertEqual(result["files"][ledger.name], watch.digest(ledger))

    def test_recorded_defaults_need_complete_matching_device_evidence(self):
        args = self.stage("all", "--configuration", "defaults")
        def observe():
            return watch.live_result(self.folder, args, "player")["device"]
        path = self.folder / "unity.log"
        raw = path.read_text()
        for request in ("0.97", "0.75"):
            path.write_text(raw.replace("requested=1 scale=1", f"requested={request} scale=1"))
            self.assertEqual(observe()["scenes"][0]["outcome"], "retained-native")
        changed = raw.replace("SFloat generation=1\n",
                              "SFloat generation=1\nWatch scene requested=0.75 scale=0.75 "
                              f"width={args.width*3//4} height={args.height*3//4} "
                              "format=R16G16B16A16_SFloat generation=2\n")
        path.write_text(changed)
        with self.assertRaisesRegex(ValueError, "Last device scale"):
            observe()
        first, last = changed.split("phase=end")
        path.write_text(first + "phase=end" + last.replace("scale=1", "scale=0.75"))
        self.assertEqual(observe()["scenes"][-1]["outcome"], "reduced")
        for before, after in (("phase=end", "phase=start"), ("profile=isolated", "profile=personal"),
                              ("high=True", "high=False"), ("aa=SubpixelMorphologicalAntiAliasing", "aa=FastApproximateAntialiasing"),
                              ("gpuConsistent=30", "gpuConsistent=29"), ("older=2", "older=4"),
                              ("gpu=80", "gpu=81"), ("Ridge timing", "No timing"),
                              ("fps=60", "fps=30"), ("vsync=0", "vsync=1"),
                              ("requested=1 scale=1", "requested=0.75 scale=0.8"),
                              ("requested=1 scale=1", "requested=0.75 scale=0.75"),
                              ("Watch camera", "bad camera"), ("cpu=90", "cpu=0"), ("polls=7", "polls=3"),
                              ("maxGpu=2", "maxGpu=4"), ("generation=1", "generation=2"),
                              ("memory=True", "memory=False"), ("input=none", "input=synthetic"),
                              ("pacing:0", "pacing:60"), ("workload:3", "workload:0")):
            with self.subTest(before=before):
                self.assertIn(before, raw)
                path.write_text(raw.replace(before, after))
                with self.assertRaises(ValueError):
                    observe()
        path.write_text(raw)
        launch = self.folder / "invocation.json"
        record = json.loads(launch.read_text())
        record["command"].append("-noaudio")
        launch.write_text(json.dumps(record))
        with self.assertRaisesRegex(ValueError, "invocation"):
            observe()


class LandscapeCaseManifest(unittest.TestCase):
    def test_manifest_changes_a_still_expectation_without_a_verifier_edit(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp).resolve()
            camera = root / "camera.json"
            camera.write_text('{"name":"overview","seed":68231,"pose":[20,0,50,80,45,0],"lift":0}\n')
            signature = watch.digest(camera)
            pose, admitted = watch.landscape_camera(camera.read_bytes(), 68231, False)
            self.assertEqual(admitted, signature)
            self.assertEqual(pose["pose"][0], 20)

            data = json.loads(watch.LANDSCAPE_CASES.read_bytes())
            data["stills"].append(dict(seed=68231, digest=signature))
            data["waterReflection"].append(signature)
            program = root / "watch.py"
            program.write_bytes(Path(watch.__file__).read_bytes())
            program.with_name(watch.LANDSCAPE_CASES.name).write_bytes(watch.stops.canonical(data))
            updated = runpy.run_path(str(program))
            self.assertEqual((updated["MOTION"], updated["CUT_INPUTS"], updated["LANDSCAPE_SURVEYS"]),
                             (watch.MOTION, watch.CUT_INPUTS, watch.LANDSCAPE_SURVEYS))
            verify = updated["landscape_receipt"]
            lines = []
            for frame in (1, 3):
                for slot, mirror in ((3, True), (0, False)):
                    lines.extend((f"PILOT CAMERA slot={slot} mirror={mirror} begin frame={frame}",
                                  f"PILOT CAMERA slot={slot} marker=sent frame={frame}"))
                lines.extend(f"PILOT CAMERA slot={slot} proven=True frame={frame+1}" for slot in (3, 0))
            log = "\n".join(lines)
            self.assertEqual(verify(log, True, signature), [(1, 2), (3, 4)])
            with self.assertRaisesRegex(ValueError, "expected water reflection"):
                verify(log, False, signature)
        for update in (dict(version=True), dict(regionalCuts=data["regionalCuts"][:2]),
                       dict(waterReflection=[*data["waterReflection"], signature]),
                       dict(stills=[*data["stills"], data["stills"][0]]),
                       dict(motion=dict(data["motion"], unknown=signature)),
                       dict(surveys=[dict(seed=1, compact=False, stamp="BAD")])):
            with self.subTest(change=list(update)), self.assertRaises(ValueError):
                watch.landscape_cases(watch.stops.canonical(dict(data, **update)))

    def test_new_camera_matches_the_requested_draw_and_compiled_geometry(self):
        new_seed = 181
        lens = dict(name="command", seed=new_seed, pose=[37, 0, 19, 90, 42, -18], lift=1.25)
        raw = watch.stops.canonical(lens)
        admitted, digest = watch.landscape_camera(raw, new_seed, True)
        self.assertNotIn(digest, watch.LANDSCAPE_STILLS)
        self.assertEqual(admitted, lens)
        intended = dict(version=34, width=3026, height=1442)
        watch.landscape_lens_extent(lens, intended)
        for bad in (dict(lens, seed=new_seed+1), dict(lens, lift=0), dict(lens, arc="reveal-east-37"),
                    dict(lens, pose=[37, 0, 19, 90, float("inf"), -18])):
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                watch.landscape_camera(json.dumps(bad).encode(), new_seed, True)
        with self.assertRaisesRegex(ValueError, "oversized"):
            watch.landscape_camera(raw + b" " * watch.LANDSCAPE_LENS_BYTES, new_seed, True)
        with self.assertRaisesRegex(ValueError, "survey extent"):
            watch.landscape_lens_extent(dict(lens, pose=[37, 0, 19, 10_000, 42, -18]), intended)
        stamp = "11223344AABBCCDD"
        row = dict(version=34, mapWidth=3026, mapHeight=1442, surveyStamp=stamp,
                   board=watch.survey_code(stamp))
        watch.landscape_identity(row, new_seed, True, digest, intended)
        for delta in (dict(mapWidth=3506), dict(mapWidth=0), dict(mapHeight=0), dict(version=33),
                      dict(board="FA11BACF"), dict(surveyStamp="0"*16, board="0"*8)):
            with self.subTest(delta=delta), self.assertRaisesRegex(ValueError, "generated landscape"):
                watch.landscape_identity(dict(row, **delta), new_seed, True, digest, intended)
        with self.assertRaisesRegex(ValueError, "historical survey"):
            watch.landscape_identity(row, 615, True, watch.CLIFF, intended)
        old_stamp = watch.LANDSCAPE_SURVEYS[615, True]
        watch.landscape_identity(dict(row, surveyStamp=old_stamp, board=watch.survey_code(old_stamp)),
                                 615, True, watch.CLIFF, intended)

    def test_static_admission_uses_the_normal_cli_and_preserves_the_guard(self):
        with tempfile.TemporaryDirectory() as temp:
            folder = Path(temp).resolve()
            camera = folder / "camera.json"
            camera.write_bytes(watch.stops.canonical(
                dict(name="overview", seed=833, pose=[21, 0, 19, 103, 42, -18], lift=0)))
            camera.chmod(0o600)
            request = ["--lobby", "--configuration", "defaults", "--resolution", "1920", "1080",
                       "--no-record", "--cycles", "1", "--seed", "833", "--compact",
                       "--landscape", str(camera), "--output", str(folder / "capture")]
            with patch.object(watch.isolation, "_player_budget_valid", return_value=True):
                parsed = watch.parse_case(request)
                self.assertEqual(parsed.landscape_sha256, watch.digest(camera))
                self.assertFalse(getattr(parsed, "landscape_plant_subject", False))
            with patch.object(watch.isolation, "_player_budget_valid", return_value=False), \
                    self.assertRaisesRegex(ValueError, "memory guard"):
                watch.parse_case(request)


class OfflineBatchPinTests(unittest.TestCase):
    def setUp(self):
        from test_watch_stops import StopTests
        fixture = StopTests()
        self.addCleanup(fixture.doCleanups)
        fixture.setUp()
        self.command = fixture.stored_batch()
        self.folder = fixture.out
        self.root = self.folder.parents[1]
        self.source = self.root / "game.rcm"
        self.plan = self.root / "batch.json"
        self.capture = self.folder.parent
        self.receipt = self.capture / "receipt.json"
        self.sidecar = self.capture / "receipt.sha256"
        request = self.root / "request.json"
        request.write_bytes((self.folder / "request.json").read_bytes())
        plan = json.loads(self.plan.read_bytes())
        plan["cases"][0]["sequence"] = request.name
        self.plan.write_bytes(watch.stops.canonical(plan))
        baseline = json.loads(self.receipt.read_bytes())
        identity = self.folder / "identity.json"
        identity.write_bytes(watch.stops.canonical(dict(json.loads(identity.read_bytes()), player=baseline["player"])))
        report = fixture.check()
        summary = watch.save_summary(self.folder, report)
        baseline["results"][0].update(identity=watch.digest(identity), summary=watch.digest(summary))
        baseline.update(batch=watch.digest(self.plan), harness=watch.harness())
        self.seal(baseline)
        self.expected = self.sidecar.read_text().strip()
        self.enterContext(redirect_stdout(io.StringIO()))
        self.enterContext(patch.object(watch, "capture", side_effect=AssertionError("offline check launched a player")))
        self.enterContext(patch.multiple(watch.isolation, _inherited=lambda: False, preflight=lambda _: None,
                                         owned=lambda *_: "light"))
        self.enterContext(patch.object(watch.isolation, "slot")).return_value.__enter__.return_value = {}
        self.enterContext(patch.object(watch.submissions, "width", return_value=1))

    def seal(self, receipt):
        self.receipt.write_bytes(watch.stops.canonical(receipt))
        self.sidecar.write_text(watch.digest(self.receipt) + "\n")

    def verify(self, name, *flags):
        argv = ["watch.py", *self.command, str(self.root / name), "--expect-receipt", self.expected, *flags]
        with patch("sys.argv", argv):
            return watch.main()

    def test_independent_pin_rejects_resealed_receipt_and_wrong_current_inputs(self):
        self.assertEqual(self.verify("valid"), 0)
        result = json.loads((self.root / "valid/receipt.json").read_bytes())
        self.assertEqual((result["verify"], result["failures"]), (self.expected, 0))
        baseline = json.loads(self.receipt.read_bytes())
        self.seal(dict(baseline, player="d" * 64))
        with self.assertRaisesRegex(ValueError, "independent pin"):
            self.verify("repinned")
        self.seal(baseline)
        self.assertEqual(watch.digest(self.receipt), self.expected)
        good_plan = self.plan.read_bytes()
        changed = json.loads(good_plan)
        changed["cases"][0]["gpu"] = True
        self.plan.write_bytes(watch.stops.canonical(changed))
        with self.assertRaisesRegex(ValueError, "different batch plan"):
            self.verify("wrong-route")
        self.plan.write_bytes(good_plan)
        with patch.object(watch, "harness", return_value={}), self.assertRaisesRegex(ValueError, "different harness"):
            self.verify("stale-harness")
        self.source.write_bytes(b"replacement")
        with self.assertRaisesRegex(ValueError, "cursor"):
            self.verify("stale-recording")
        with redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
            self.verify("dry", "--dry-run")

    def test_pinned_receipt_still_requires_actual_lifecycle_view_and_frames(self):
        for name, file, replacement, error in (
            ("missing-completion", "progress.jsonl", b"", "missing final acknowledgement"),
            ("wrong-view", "frames.jsonl", lambda raw: raw.replace(b'"pov": 0', b'"pov": 1'), "pov"),
            ("missing-frame", "west-absent.png", None, "unexpected frame"),
            ("unity-exception", "unity.log", lambda raw: raw + b"\nInvalidCastException: actor draw failed\n",
             "Unity reported a failure"),
        ):
            path = self.folder / file
            original = path.read_bytes()
            try:
                if replacement is None:
                    path.unlink()
                else:
                    path.write_bytes(replacement(original) if callable(replacement) else replacement)
                with self.subTest(case=name):
                    self.assertEqual(self.verify(name), 1)
                    failure = json.loads((self.root / name / "visibility/failure.json").read_bytes())
                    self.assertIn(error, failure["error"])
            finally:
                path.write_bytes(original)
        self.assertEqual(self.verify("restored"), 0)


def attached_sequence(case):
    """Exercise the real source and attachment path with a test-only backend."""
    from Atlas.inspection.test_harness import Overlay
    fixture = Overlay()
    case.addCleanup(fixture.doCleanups)
    fixture.setUp()
    fixture.prepare()
    fixture.attach()
    life = watch.isolation._lifecycle()
    case.enterContext(patch.object(life.ws, "ROOT", fixture.root))
    return fixture.root


class RetryTests(unittest.TestCase):
    """Exercise packing, replay admission and completion with a fabricated diagnostics player."""
    def setUp(self):
        self.root = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        self.enterContext(redirect_stdout(io.StringIO()))
        self.enterContext(patch.dict(os.environ, CROSSING_EXPERIMENT=""))
        project = attached_sequence(self)
        self.player = project / "game.app/Contents/MacOS/game"
        self.player.parent.mkdir(parents=True)
        self.player.write_bytes(b"fixture")
        self.player.chmod(0o700)
        managed = self.player.parents[1] / "Resources/Data/Managed"
        managed.mkdir(parents=True)
        for name in ("Assembly-CSharp.dll", "Crossing.Core.dll", "Crossing.Link.dll", "Crossing.PlantCommands.dll"):
            (managed / name).write_bytes(b"ReplaySequence CheckStopAudiences WatchMetal ScaleSession StopFingerprint PlantCommands")
        self.enterContext(patch.multiple(watch, ROOT=project, PLAYER=self.player,
                                         check_player=lambda _: None, capture=self.capture))
        self.enterContext(patch.multiple(watch.isolation, _inherited=lambda: False,
                                         preflight=lambda _: None, owned=lambda *_: "light"))
        self.enterContext(patch.object(watch.isolation, "slot")).return_value.__enter__.return_value = {}
        self.enterContext(patch.object(watch.submissions, "width", return_value=1))
        self.enterContext(patch.object(watch.stops, "verify", side_effect=self.summary))
        self.plan, self.run = self.root / "plan.json", self.root / "original"
        self.output = self.root / "planned"
        self.retry = self.output / "retry.json"
        self.calls = []
        self.observed = "mesh"
        keys = ["kept", "one", "signal"]
        cases = []
        for key in keys:
            replay, request = self.root / (key + ".rcm"), self.root / (key + ".json")
            replay.write_text(key)
            cursor = dict(tick=1, first=0, last=0, applied=0, inputs=0, pov=1, sourceSha256=watch.digest(replay))
            first = dict(name="before", action="seek", cursor=cursor, camera="home")
            step = dict(first, name="after", action="step", cursor=dict(cursor, tick=2))
            request.write_text(json.dumps(dict(version=1, shots=[first, step], expected=["before", "after"])))
            cases.append(dict(key=key, sequence=request.name, replay=replay.name, gpu=key == "signal"))
        self.plan.write_text(json.dumps(dict(version=1, cases=cases, expected=keys)))

    def capture(self, args, folder, config, plan, available, leases):
        self.calls.append((folder.name, [s["action"] for s in available()["shots"]], args.gpu))
        log = folder / "unity.log"
        log.write_text("captured\nRidge trace mesh True\n")
        if manifest := watch.experiment_input():
            (folder / "experiment.json").write_bytes(Path(os.environ["CROSSING_EXPERIMENT"]).read_bytes())
            (folder / "effective.json").write_text(json.dumps(dict(experiment=manifest, log=watch.digest(log),
                                                                    observed=dict(traces=self.observed))))
        if folder.parent == self.run and folder.name != "kept":
            if not watch.experiment_input():
                log.write_text("InvalidCastException: failed\n  at Retained.Lod (Actor a)\n")
            raise RuntimeError("failed " + folder.name)

    @staticmethod
    def summary(folder, source, plan):
        return dict(version=2, resolution=plan["resolution"], identity=watch.digest(folder / "identity.json"), source=source,
                    sequence=watch.digest(folder / "sequence.json"), frames=len(plan["shots"]), metadata="a"*64)

    def batch(self, plan, output, *extra):
        return watch.batch(watch.parse_case(["--batch", str(plan), "--output", str(output), *extra]))

    def prepare(self):
        self.assertEqual(self.batch(self.plan, self.run), 1)
        self.calls.clear()
        self.assertEqual(self.batch(self.plan, self.output, "--retry", str(self.run)), 0)
        self.assertFalse(self.calls)

    def test_only_whole_failed_sequences_replay_in_order_without_inheriting_passes(self):
        self.prepare()
        original = watch.digest(self.run / "receipt.json")
        data = watch.inventory(self.retry)
        self.assertEqual(data["expected"], ["one", "signal"])
        self.assertEqual(data["retry"]["groups"], [dict(cause="InvalidCastException: failed at Retained.Lod",
                                                       keys=["one", "signal"])])
        with self.assertRaises(FileExistsError):
            self.batch(self.plan, self.output, "--retry", str(self.run))
        with self.assertRaisesRegex(ValueError, "independent"):
            self.batch(self.plan, self.run / "new", "--retry", str(self.run))
        self.assertEqual(self.batch(self.retry, self.root / "again"), 0)
        self.assertEqual(self.calls, [("one", ["seek", "step"], False), ("signal", ["seek", "step"], True)])
        receipt = watch.stops.batch_receipt(self.root / "again")
        self.assertEqual((receipt["retryOf"], receipt["expected"], receipt["failures"]), (original, ["one", "signal"], 0))
        self.assertEqual(watch.digest(self.run / "receipt.json"), original)

    def test_retry_inherits_the_capture_resolution_before_launch(self):
        self.assertEqual(self.batch(self.plan, self.run, "--resolution", *map(str, NATIVE)), 1)
        self.calls.clear()
        self.assertEqual(self.batch(self.plan, self.output, "--retry", str(self.run)), 0)
        with self.assertRaisesRegex(ValueError, "resolution"):
            self.batch(self.retry, self.root / "wrong", "--resolution", *map(str, watch.stops.SIZE))
        self.assertFalse(self.calls)
        replay = self.root / "replay"
        self.assertEqual(self.batch(self.retry, replay), 0)
        self.assertEqual(watch.stops.batch_receipt(replay)["resolution"], list(NATIVE))
        for key, *_ in self.calls:
            self.assertEqual(watch.stops.requested_size(replay / key), NATIVE)

    def test_changed_parent_inputs_or_keys_refused_before_submission(self):
        self.prepare()
        for path in ("original/receipt.json", "original/kept/summary.json", "original/one/failure.json",
                     "original/signal/identity.json", "one.json", "kept.rcm", "original/one/sequence.json"):
            file = self.root / path
            original = file.read_bytes()
            file.write_bytes(original + b" ")
            with self.subTest(path=path), self.assertRaises(ValueError):
                self.batch(self.retry, self.root / "bad")
            file.write_bytes(original)
        with patch.object(watch, "harness", return_value={}), self.assertRaisesRegex(ValueError, "harness"):
            self.batch(self.retry, self.root / "bad")
        with patch.dict(os.environ, CROSSING_EXPERIMENT=str(self.plan)), self.assertRaisesRegex(ValueError, "experiment"):
            self.batch(self.retry, self.root / "bad")
        self.player.write_text("changed")
        with self.assertRaisesRegex(ValueError, "diagnostic player"):
            self.batch(self.retry, self.root / "bad")
        data = watch.inventory(self.retry)
        data["expected"].pop()
        data["cases"].pop()
        self.retry.write_text(json.dumps(data))
        with self.assertRaisesRegex(ValueError, "differs"):
            self.batch(self.retry, self.root / "bad")
        self.assertFalse(self.calls)

    def test_unsealed_or_inconsistent_results_never_select_a_subset(self):
        self.prepare()
        path = self.run / "receipt.json"
        good = json.loads(path.read_bytes())
        rows = good["results"]
        for update in (dict(complete=False), dict(compare="a"*64), dict(mode="verify"), dict(failures=0),
                       dict(results=rows[::-1]), dict(results=rows[:2]), dict(results=[*rows[:2], rows[1]]),
                       dict(results=[rows[0], dict(rows[1], status=True), rows[2]]),
                       dict(results=[rows[0], dict(rows[1], labels=["after"]), rows[2]])):
            path.write_text(json.dumps(dict(good, **update)))
            (self.run / "receipt.sha256").write_text(watch.digest(path))
            with self.subTest(update=list(update)), self.assertRaises(ValueError):
                self.batch(self.plan, self.root / "bad", "--retry", str(self.run))
        self.assertFalse((self.root / "bad").exists())

    def test_call_sites_stay_separate_and_unbound_experiments_are_refused(self):
        self.prepare()
        log = self.run / "signal/unity.log"
        log.write_text(log.read_text().replace("Retained.Lod", "Retained.Elsewhere"))
        results = watch.stops.batch_receipt(self.run)["results"]
        self.assertEqual([g["keys"] for g in watch.failure_groups(self.run, results)], [["one"], ["signal"]])
        with self.assertRaisesRegex(ValueError, "failure groups"):
            self.batch(self.retry, self.root / "bad")
        (self.run / "kept/experiment.json").write_text("{}")
        with self.assertRaisesRegex(ValueError, "Unbound"):
            self.batch(self.retry, self.root / "bad")
        self.assertFalse(self.calls)

    def test_experiment_must_match_original_and_take_effect(self):
        manifest = self.root / "settings.json"
        manifest.write_text(json.dumps(dict(version=1, traces="mesh")))
        os.environ["CROSSING_EXPERIMENT"] = str(manifest)
        self.prepare()
        for setting in ("", str(self.plan)):
            with patch.dict(os.environ, CROSSING_EXPERIMENT=setting), self.assertRaisesRegex(ValueError, "experiment"):
                self.batch(self.retry, self.root / "bad")
        self.assertFalse(self.calls)
        self.assertEqual(self.batch(self.retry, self.root / "matched"), 0)
        self.observed = "other"
        with self.assertRaisesRegex(ValueError, "effective"):
            self.batch(self.retry, self.root / "changed")
        (self.run / "kept/unity.log").write_text("changed")
        with self.assertRaisesRegex(ValueError, "experiment"):
            self.batch(self.retry, self.root / "bad")


class WatchTests(unittest.TestCase):
    def test_long_watch_needs_official_purpose_before_any_reservation(self):
        import scenario
        import sys
        from contextlib import nullcontext
        # Charge warmup and all cycles, including in a request with a
        # short per-cycle window. Intercept real dispatch before any player.
        base = ["watch.py", "--lobby", "--output", "/private/tmp/unused"]
        timing = ["--speed", "8", "--warmup-ticks", "300", "--cycles", "1", "--ticks", "27000"]
        with tempfile.TemporaryDirectory() as temp, \
                patch.object(scenario, "PROJECT", Path(temp) / "Crossing"), \
                patch.object(watch.isolation, "output_producer", return_value=nullcontext()) as entered, \
                patch.object(watch, "_single") as run:
            for flags in (timing, ["--cycles", "3", "--ticks", "4200"],
                          ["--purpose", "local", *timing], ["--purpose", "official", "--purpose", "local"]):
                with self.subTest(flags=flags), patch.object(sys, "argv", base + flags), \
                        self.assertRaisesRegex(ValueError, "purpose"):
                    watch.main()
            official = base + ["--purpose", "official"] + timing
            with patch.object(sys, "argv", official), self.assertRaisesRegex(ValueError, "sealed"):
                watch.main()
            entered.assert_not_called()
            run.assert_not_called()
            with patch.object(sys, "argv", base + ["--ticks", str(scenario.FOCUSED_TICKS//2), "--cycles", "1"]):
                watch.main()
            run.assert_called_once()
            with patch.object(sys, "argv", official), \
                    patch.object(scenario, "release_source", return_value=nullcontext("a"*64)) as source:
                watch.main()
                source.assert_called_once_with("official", after_import=True)
            self.assertEqual(run.call_count, 2)

    def test_watch_admission_tracks_live_work_and_replay_cursor_separately(self):
        with tempfile.TemporaryDirectory() as temp:
            folder = Path(temp).resolve()
            live = ["--lobby", "--output", str(folder / "live")]
            admitted = watch.parse_case([*live, "--cycles", "101", "--ticks", "60"])
            self.assertEqual((admitted.cycles, admitted.ticks, admitted.warmup_ticks), (101, 60, 60))
            with self.assertRaisesRegex(ValueError, "purpose official"):
                watch.parse_case([*live, "--cycles", "210", "--ticks", "60"])
            long = ["--purpose", "official", "--cycles", "1", "--warmup-ticks", "60",
                    "--ticks", "108001", "--speed", "8"]
            self.assertEqual(watch.parse_case([*live, *long]).ticks, 108001)
            with redirect_stderr(io.StringIO()) as stderr, self.assertRaises(SystemExit):
                watch.parse_case([*live, *long, "--timeout", "1"])
            self.assertIn("selected speed", stderr.getvalue())
            replay = folder / "saved.rcm"
            replay.write_bytes(b"synthetic admission only")
            stop = ["--replay", str(replay), "--output", str(folder / "stop")]
            saved = watch.parse_case([*stop, "--stop", "late", "200000"])
            self.assertEqual(saved.tick, 200000)
            self.assertEqual(saved.timeout, 600)
            with redirect_stderr(io.StringIO()) as stderr, self.assertRaises(SystemExit):
                watch.parse_case([*stop, "--stop", "overflow", str(2**31)])
            self.assertIn("Invalid tick", stderr.getvalue())

    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.folder = Path(temp.name)
        (self.folder / "memory.csv").write_text(
            "cycle,stage,tick,allocated,reserved,monoUsed,collections\n" +
            "".join(f"{c},{stage},{tick},{100+c},200,{50 if stage == 'active' else 10},0\n"
                    for c in range(4) for stage, tick in (("open", 1), ("active", 59), ("idle", 0))))
        self.frames = self.folder / "frames.csv"
        self.frames.write_text(
            "cycle,pollFrame,tick,wallSeconds,rendered,stamp,cpuMs,mainMs,renderMs,gpuMs,collections,"
            "stepMs,reportMs,updateMs,presentMs,submitMs,contacts,events,workerStepMs,workerReportMs,publishMs,workerQueueMs,readyToPollMs,reportAgeMs,completeStamp,firstSubmitStamp,gpuEvidence," + ",".join(watch.ALLOCATION_FIELDS) + "\n" +
            "".join(f"{c},{n},{n+1},{n/30},{n},{100*c+n},11,5,4,{7 if n == 12 else 0},0,1,2,4,2,3,90,2,.4,.6,3,.2,1.8,2.5,{100*c+n+7},{100*c+n},{'Consistent' if n == 12 else 'Missing'},"
                    + ("100,300,0,20" if n else "-1,-1,-1,-1") + "\n"
                    for c in range(4) for n in range(59)))

    def test_desk_interval_includes_holds_waits_and_final_readback(self):
        # Replay the diagnostic's explicit marker contract cheaply without a GPU.
        # Keep this with the reader while polls may span several player-loop frames.
        rows = [row for row in watch.values(self.frames) if row["cycle"]=="1"][:4]
        pairs = [(10,13),(13,17),(17,22),(22,25)]
        events = []
        for i,(row,(frame,done),tick) in enumerate(zip(rows,pairs,[1,1,29,60],strict=True)):
            row.update(rendered=i+1,pollFrame=frame,tick=tick,wallSeconds=i+.01)
            if i<2:
                row.update(dict.fromkeys(watch.ALLOCATION_FIELDS,-1))
                row.update(workerStepMs=0,workerReportMs=0,publishMs=0,workerQueueMs=0,readyToPollMs=0)
            events.append(f"HUD INTERVAL frame={frame} tick={tick} stamp={i+1} begin={i} "
                          f"submitted={i+.009} ready={i+1} resumed={done}")
        events.extend(["LIVE DESK cycle=1 frame=22 tick=60 pov=0 stamp=4 packet=fixture",
                       "LIVE WALKERS cycle=1 frame=25 pending=0"])
        log = "\n".join(events)
        result = watch.desk_clock(log,rows,pairs,30,10)
        self.assertEqual((result["seconds"],result["measuredViews"],result["waitFrames"]),(4,4,11))
        self.assertEqual((result["completedViewsPerSecond"],result["simulationTicksPerSecond"]),(1,59/4))
        self.assertEqual((result["repeatedViews"],result["pollSpan"]["multiStepPublications"]),(1,2))
        self.assertEqual(result["endpointIncludingReadbackMs"],1000)
        steady = result["betweenFirstAndPenultimate"]
        self.assertEqual((steady["seconds"],steady["measuredViews"],steady["simulationTicksPerSecond"]),(2,2,14))
        for bad in (log.replace(events[1],""), log+"\n"+events[0], log.replace("stamp=2","stamp=1"),
                    log.replace("tick=29","tick=30"),log.replace("ready=4","ready=nan"),
                    log.replace("resumed=17","resumed=16"),log.replace("resumed=17","resumed=18"),
                    log.replace("submitted=0.009","submitted=0.001"),log.replace("ready=4","ready=3"),
                    log.replace("frame=25 pending","frame=26 pending"),log.replace("stamp=4 packet","stamp=5 packet")):
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                watch.desk_clock(bad,rows,pairs,30,10)

    def test_live_summary_retains_every_seat_and_validates_warmup(self):
        args = watch.parse_case(["--output", str(self.folder), "--no-record"])
        args.warmup_ticks = args.ticks = 59  # The synthetic observation window above.
        _, count = watch.stops.participant_limits()
        live_capture(self.folder, args,
            f"board=1234ABCD stamp=000000001234ABCD pov=-1 west=FarShore starts=0 rules=fixture seats={count} paired=False draw={count+1}\n"
            "lobby=False speedTenths=10 rate=30 warmupTicks=59 seed=68231 compact=0\n")
        table = self.folder / "seats.csv"
        rows = [f"{cycle},59,-1,{seat},{seat:064X}\n" for cycle in range(args.cycles+1) for seat in range(count)]
        header = "cycle,tick,winner,seat,hash\n"
        table.write_text(header + "".join(rows))
        result = watch.live_result(self.folder, args, "player")
        self.assertTrue(any(n.startswith("Diagnostic Watch") for n in result["notes"]))
        self.assertNotIn("workloadClock", result)
        self.assertNotIn("liveLoop", result["cycles"][0])
        self.assertEqual([cycle["walkers"]["status"] for cycle in result["cycles"]], ["active"]*args.cycles)
        self.assertEqual(len(result["seats"]), (args.cycles+1)*count)
        self.assertEqual(result["seats"][-1]["seat"], str(count-1))
        self.assertEqual(result["files"]["seats.csv"], watch.digest(table))
        for change in (rows[1:], rows[1::-1]+rows[2:], rows[:1]+rows, rows[:-1],
                       rows[:-1]+[rows[-1].replace(f",{count-1},", f",{count},")]):
            table.write_text(header + "".join(change))
            with self.assertRaises(ValueError):
                watch.live_result(self.folder, args, "player")

    def test_recorded_lobby_checks_inputs_cursor_full_and_every_packet(self):
        args = watch.parse_case(["--output", str(self.folder), "--lobby", "--seed", "76039", "--starts", "7",
                                 "--west", "Custodians", "--view", "east", "--speed", "1.1",
                                 "--warmup-ticks", "60", "--ticks", "75"])
        count, limit = watch.stops.participant_limits()
        live_capture(self.folder, args,
            f"board=1234ABCD stamp=000000001234ABCD pov=1 rules=5678CDEF seats={count} paired=True draw={limit+1}\n"
            "lobby=True speedTenths=11 rate=30 warmupTicks=60 survey=13 west=Custodians requested=7 starts=3 seed=76039 compact=0")
        # Reuse the observation windows with distinct warmup and measured endpoints.
        memory = self.folder / "memory.csv"
        memory.write_text(memory.read_text().replace("0,active,59,", "0,active,60,").replace(",active,59,", ",active,75,"))
        self.frames.write_text(self.frames.read_text().replace("0,58,59,", "0,58,60,").replace(",58,59,", ",58,75,"))
        columns = ("cycle,startTick,endTick,applied,winner,pov,speedTenths,staged,controller,decisions,controllers,seed,"
                   "rolledSeed,requested,starts,west,board,surveyStamp,survey,rules,finalFingerprint,fullHash,seatHashes,recordingSha256,population")
        rows, seats = [], ["cycle,tick,winner,seat,hash"]
        for cycle in range(args.cycles+1):
            tick = args.ticks if cycle else args.warmup_ticks
            archive = self.folder / f"cycle-{cycle}.rcm"
            archive.write_text(f"synthetic recording to tick {tick}")
            packets = [f"{seat + tick:064X}" for seat in range(count)]
            seats.extend(f"{cycle},{tick},-1,{seat},{packet}" for seat, packet in enumerate(packets))
            rows.append(f"{cycle},0,{tick},12,-1,1,11,False,Watch,4,8,76039,76040,7,3,Custodians,"
                        f"1234ABCD,000000001234ABCD,13,5678CDEF,{'A'*64},{'B'*64},{'|'.join(packets)},{watch.digest(archive)},"
                        f"{watch.population_row(population_fixture(count, tick))}")
        (self.folder / "seats.csv").write_text("\n".join(seats))
        table = self.folder / "ordinary.csv"
        def check(values):
            table.write_text("\n".join([columns, *values]))
            return watch.live_result(self.folder, args, "player")
        result = check(rows)
        self.assertEqual(result["ordinary"][0]["endTick"], "60")
        self.assertEqual(result["ordinary"][-1]["endTick"], "75")
        self.assertEqual(result["ordinary"][-1]["population"]["live"], 100+count)
        seeds = result["configurationComparison"]["inputs"]
        self.assertEqual((seeds["seed"], seeds["rolledSeed"], seeds["requested"], seeds["starts"]), (76039, 76040, 7, 3))
        self.assertEqual(result["files"]["ordinary.csv"], watch.digest(table))
        path = self.folder / "unity.log"
        log = path.read_text()
        path.write_text(log.replace(f"pairedDraws={TEST_DRAWS}", f"pairedDraws={TEST_DRAWS-1}"))
        with self.assertRaisesRegex(ValueError, "deployment count"):
            check(rows)
        path.write_text(log.replace("assigned=3", "assigned=7"))
        with self.assertRaisesRegex(ValueError, "deployment count"):
            check(rows)
        path.write_text(log)
        for altered in (rows[1:], rows[1::-1]+rows[2:], rows+[rows[-1]]):
            with self.assertRaises(ValueError):
                check(altered)
        for index, name in enumerate(columns.split(",")):
            with self.subTest(column=name):
                parts = rows[-1].split(",")
                parts[index] = {"fullHash":"C"*64, "finalFingerprint":"D"*64, "rolledSeed":"76041",
                                "board":"1234ABCE", "surveyStamp":"100000000234ABCD", "requested":"6", "starts":"6", "applied":"11"}.get(name, "wrong")
                with self.assertRaises(ValueError):
                    check(rows[:-1]+[",".join(parts)])
        with self.assertRaises(ValueError):
            check([rows[0].replace(",12,-1,", ",13,-1,"), *rows[1:]])
        (self.folder / "cycle-0.rcm").write_text("replaced opening")
        with self.assertRaises(ValueError):
            check(rows)

    def test_same_opening_live_result_enforces_worker_assigned_draw_and_count(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary).resolve()
            worker = root / "worker"
            worker.mkdir(mode=0o700)
            origins = root / "probe" / "openings"
            origins.mkdir(parents=True, mode=0o700)
            raw = b"synthetic live worker origin"
            key = watch.stops.sha(raw).upper()
            state = "C"*64
            case = dict(seed=76039, compact=False, lobby=True, pairedDraws=TEST_DRAWS, requested=7, starts=3,
                        west="Custodians", scenario="live", fault="none", initialState=state, ticks=75)
            for name, data in (("case", case), ("opening", {"key": key}),
                               ("manifest", {"opening": key}), ("result", {"status": "passed"})):
                path = worker / (name + ".json")
                path.write_text(json.dumps(data))
                path.chmod(0o600)
            origin = origins / key
            origin.write_bytes(raw)
            origin.chmod(0o600)
            with patch.dict(os.environ, CROSSING_RECORD_DIR=str(root)):
                args = watch.parse_case(["--output", str(self.folder), "--lobby", "--seed", "76039", "--starts", "7",
                                         "--west", "Custodians", "--view", "east", "--speed", "1.1",
                                         "--warmup-ticks", "60", "--ticks", "75", "--same-opening", str(worker)])
                watch.bind_opening(args, self.folder)
            count, limit = watch.stops.participant_limits()
            memory = self.folder / "memory.csv"
            memory.write_text(memory.read_text().replace("0,active,59,", "0,active,60,").replace(",active,59,", ",active,75,"))
            self.frames.write_text(self.frames.read_text().replace("0,58,59,", "0,58,60,").replace(",58,59,", ",58,75,"))
            columns = ("cycle,startTick,endTick,applied,winner,pov,speedTenths,staged,controller,decisions,controllers,seed,"
                       "rolledSeed,requested,starts,west,board,surveyStamp,survey,rules,finalFingerprint,fullHash,seatHashes,recordingSha256,population")
            live_capture(self.folder, args,
                f"board=1234ABCD stamp=000000001234ABCD pov=1 rules=5678CDEF seats={count} paired=True draw={limit+1} "
                f"privateOpening={key} initialState={state}\n"
                f"lobby=True speedTenths=11 rate=30 warmupTicks=60 survey=13 west=Custodians requested=7 starts=3 seed=76039 compact=0")
            base_player = (self.folder / "player.txt").read_text()
            base_log = (self.folder / "unity.log").read_text()

            def arm(assigned, draws, origin_bytes=raw):
                (self.folder / "player.txt").write_text(
                    base_player.replace("starts=3", f"starts={assigned}").replace(f"pairedDraws={TEST_DRAWS}", f"pairedDraws={draws}"))
                (self.folder / "unity.log").write_text(
                    base_log.replace("assigned=3", f"assigned={assigned}").replace(f"pairedDraws={TEST_DRAWS}", f"pairedDraws={draws}"))
                rows, seats = [], ["cycle,tick,winner,seat,hash"]
                for cycle in range(args.cycles + 1):
                    tick = args.ticks if cycle else args.warmup_ticks
                    archive = self.folder / f"cycle-{cycle}.rcm"
                    archive.write_text(f"synthetic recording to tick {tick}")
                    packets = [f"{seat + tick:064X}" for seat in range(count)]
                    seats.extend(f"{cycle},{tick},-1,{seat},{packet}" for seat, packet in enumerate(packets))
                    rows.append(f"{cycle},0,{tick},12,-1,1,11,False,Watch,4,8,76039,76040,7,{assigned},Custodians,"
                                f"1234ABCD,000000001234ABCD,13,5678CDEF,{'A'*64},{'B'*64},{'|'.join(packets)},{watch.digest(archive)},"
                                f"{watch.population_row(population_fixture(count, tick))}")
                (self.folder / "seats.csv").write_text("\n".join(seats))
                (self.folder / "ordinary.csv").write_text("\n".join([columns, *rows]))
                (self.folder / "origin.bin").write_bytes(origin_bytes)
                return watch.live_result(self.folder, args, "player")

            result = arm(3, TEST_DRAWS)
            self.assertEqual(result["files"]["origin.bin"], watch.digest(self.folder / "origin.bin"))
            self.assertEqual((result["configurationComparison"]["inputs"]["requested"],
                              result["configurationComparison"]["inputs"]["starts"]), (7, 3))
            # Valid-looking substitutions of assigned draw, pairedDraws count or origin.bin bytes must reject.
            for assigned, draws, blob in ((5, TEST_DRAWS, raw), (3, TEST_DRAWS + 1, raw), (3, TEST_DRAWS, raw + b"other")):
                with self.subTest(assigned=assigned, draws=draws, same_blob=blob == raw), \
                        self.assertRaisesRegex(ValueError, "worker opening"):
                    arm(assigned, draws, blob)
            # Missing or bool-typed bound opening metadata on args must reject even when artifacts match.
            arm(3, TEST_DRAWS)
            for attr, bad in (("same_opening_starts", True), ("same_opening_paired_draws", True),
                              ("same_opening_starts", None), ("same_opening_paired_draws", None)):
                saved = getattr(args, attr)
                if bad is None:
                    delattr(args, attr)
                else:
                    setattr(args, attr, bad)
                try:
                    with self.subTest(attr=attr, bad=bad), self.assertRaisesRegex(ValueError, "worker opening|Watch invocation"):
                        watch.live_result(self.folder, args, "player")
                finally:
                    setattr(args, attr, saved)

    def test_field_pressure_live_result_and_host_binding(self):
        """Real live_result + _single host binding: unstaged uses Host/RidgeMatches, staged uses PressureHost/PressureFixture."""
        import managed
        count, limit = watch.stops.participant_limits()
        opening, single_id, group_id, stress_open, stress_id = "a"*32, "b"*32, "e"*32, "d"*32, "f"*32

        def write_private(path, data):
            path.parent.mkdir(mode=0o700, parents=True, exist_ok=True)
            path.parent.chmod(0o700)
            path.write_bytes(data)
            path.chmod(0o600)

        def run_case(staged, *, trial_flags=(False, False, None), wrong_host=False,
                     move_staged_to_ridge=False, fixture_modes=(0o700, 0o600), drop_pressure_sha=False):
            with tempfile.TemporaryDirectory() as temporary:
                root = Path(temporary).resolve()
                root.chmod(0o700)
                ordinary_host, pressure_host = root / "Host/CrossingServer", root / "PressureHost/CrossingServer"
                write_private(ordinary_host, b"synthetic ordinary host")
                write_private(pressure_host, b"synthetic pressure host")
                source = root / "pressure.rcm"
                write_private(source, watch.PRESSURE_FIXTURE.read_bytes() if staged else b"synthetic private solo pressure")
                pressure_sha = watch.digest(source)
                folder = root / "run"
                argv = ["--output", str(folder), "--lobby", "--cycles", "1", "--warmup-ticks", "60",
                        "--ticks", "60", "--verify-field-orders", "--field-pressure", str(source)]
                if staged:
                    argv.append("--field-pressure-staged")
                args = watch.parse_case(argv)
                watch.prepare_case(args, folder, None, None)
                live_capture(folder, args,
                    f"board=1234ABCD stamp=000000001234ABCD pov=-1 rules=5678CDEF seats={count} paired=True draw={limit+1}\n"
                    "lobby=True speedTenths=10 rate=30 warmupTicks=60 survey=13 west=FarShore requested=0 starts=0 seed=68231 compact=0")
                (folder / "memory.csv").write_text(
                    "cycle,stage,tick,allocated,reserved,monoUsed,collections\n" +
                    "".join(f"{c},{stage},{tick},{100+c},200,{50 if stage == 'active' else 10},0\n"
                            for c in range(2) for stage, tick in (("open", 1), ("active", 60), ("idle", 0))))
                frame, rendered, events = 100, 0, []

                def emit(gap=1):
                    nonlocal frame, rendered
                    begin = frame
                    events.extend(("LANDSCAPE STATIC cube=False views=1 meshes=1",
                                   f"PILOT CAMERA slot=0 mirror=False begin frame={begin}",
                                   f"PILOT CAMERA slot=0 marker=sent frame={begin}",
                                   f"PILOT CAMERA slot=0 proven=True frame={begin + 1}"))
                    frame, rendered = begin + 1 + gap, rendered + 1
                    return begin, rendered

                emit_run = lambda n: [emit()[0] for _ in range(n)]
                emit_run(5)
                for index, (viewer, test, key) in enumerate(((-1, False, "1"*32), (0, False, "2"*32),
                                                             (1, False, "3"*32), (1, True, "4"*32))):
                    if index:
                        emit_run(3)
                    match_bytes = f"issue-{key}".encode()
                    issue_dir = folder / "live-issues/RidgeIssues" / key
                    write_private(issue_dir / "match.rcm", match_bytes)
                    write_private(issue_dir / "issue.json", json.dumps(dict(
                        tick=5, applied=5, viewer=viewer, replay=True,
                        flight=[dict(liveWatch=True, requestedX=1.0, achievedX=1.0 if viewer == -1 else 0.0)],
                        sourceSha256=watch.stops.sha(match_bytes))).encode())
                    if test:
                        write_private(issue_dir / "steps.json", b"{}")
                    events.append(f"Live issue panel verified tick=5 applied=5 viewer={viewer} test={test} frames=1 id={key}")
                emit_run(2)
                events.extend(("Live history verified held=6 rewind=5 live=7 viewer=0",
                               f"Private solo save verified id={opening} tick=1",
                               "Watch drill verified tick=2 checkpoints=2"))
                single_frames = emit_run(2)
                logged_host = ordinary_host if (staged == wrong_host) else pressure_host
                events.append(
                    f"Watch input verified host={watch.digest(logged_host)} id={single_id} board=1234ABCD "
                    f"stamp=000000001234ABCD unit=42 x=49000 y=3000 accepted=18 moved=19 end=20 "
                    f"queueMs=16 acceptedMs=7 movedMs=16 fingerprint={'D'*64}")
                group_frames = emit_run(11)
                pressure_frames = emit_run(11)
                _, _, _, ctrl, _, crew, stress = field_trial_fixture(
                    opening=opening, single_id=single_id, group_id=group_id, stress_open=stress_open,
                    stress_id=stress_id, digest=pressure_sha, single_frames=single_frames,
                    crew_frames=group_frames, pressure_frames=pressure_frames)
                # Insert each Watch field verified line right after its own camera run.
                insert_at = [next(i for i, s in enumerate(events) if s.startswith("Watch input verified ")) + 1]
                insert_at.append(insert_at[0] + 44)
                insert_at.append(len(events))
                third_flag = staged if trial_flags[2] is None else trial_flags[2]
                for offset, (pos, row, flag) in enumerate(zip(insert_at, (ctrl, crew, stress), (*trial_flags[:2], third_flag))):
                    item = dict(row)
                    if flag == "MISSING":
                        item.pop("pressureStaged", None)
                    else:
                        item["pressureStaged"] = flag
                    events.insert(pos + offset, "Watch field verified " + json.dumps(item))
                split = len(events)
                frame_rows = []
                for c in range(2):
                    for n in range(59):
                        begin, ordinal = emit(gap=2 if n == 58 else 0)
                        frame_rows.append(
                            f"{c},{begin},{60 if n == 58 else n + 1},{n/30},{ordinal},{100*c+n},11,5,4,0,0,1,2,4,2,3,"
                            f"90,2,.4,.6,3,.2,1.8,2.5,{100*c+n+7},{100*c+n},Missing,"
                            + ("100,300,0,20" if n else "-1,-1,-1,-1"))
                    for _ in range(watch.LOBBY_SUBMISSIONS):
                        emit(gap=0)
                header = ("cycle,pollFrame,tick,wallSeconds,rendered,stamp,cpuMs,mainMs,renderMs,gpuMs,collections,"
                          "stepMs,reportMs,updateMs,presentMs,submitMs,contacts,events,workerStepMs,workerReportMs,"
                          "publishMs,workerQueueMs,readyToPollMs,reportAgeMs,completeStamp,firstSubmitStamp,gpuEvidence,"
                          + ",".join(watch.ALLOCATION_FIELDS))
                (folder / "frames.csv").write_text("\n".join([header, *frame_rows]) + "\n")
                openings = f"Watch openings pairedDraws={TEST_DRAWS} requested=0 assigned=0 stamp=000000001234ABCD\n"
                unity_log = (folder / "unity.log").read_text().replace(" input=none ", " input=synthetic ")
                (folder / "unity.log").write_text(
                    unity_log.replace(openings, "\n".join(events[:split]) + "\n" + openings + "\n".join(events[split:]) + "\n", 1))
                columns = ("cycle,startTick,endTick,applied,winner,pov,speedTenths,staged,controller,decisions,controllers,seed,"
                           "rolledSeed,requested,starts,west,board,surveyStamp,survey,rules,finalFingerprint,fullHash,seatHashes,recordingSha256,population")
                rows, seats = [], ["cycle,tick,winner,seat,hash"]
                for cycle in range(2):
                    archive = folder / f"cycle-{cycle}.rcm"
                    archive.write_text("synthetic recording to tick 60")
                    packets = [f"{seat + 60:064X}" for seat in range(count)]
                    seats.extend(f"{cycle},60,-1,{seat},{packet}" for seat, packet in enumerate(packets))
                    rows.append(f"{cycle},0,60,12,-1,-1,10,False,Watch,4,8,68231,68232,0,0,FarShore,"
                                f"1234ABCD,000000001234ABCD,13,5678CDEF,{'A'*64},{'B'*64},{'|'.join(packets)},{watch.digest(archive)},"
                                f"{watch.population_row(population_fixture(count, 60))}")
                (folder / "seats.csv").write_text("\n".join(seats))
                (folder / "ordinary.csv").write_text("\n".join([columns, *rows]))
                for key in (opening, single_id, group_id):
                    write_private(folder / "live-issues/RidgeMatches" / f"{key}.crossing-match", f"save-{key}".encode())
                pressure_dir = "RidgeMatches" if (not staged or move_staged_to_ridge) else "PressureFixture"
                for key in (stress_open, stress_id):
                    save_path = folder / "live-issues" / pressure_dir / f"{key}.crossing-match"
                    write_private(save_path, f"save-{key}".encode())
                    if pressure_dir == "PressureFixture":
                        save_path.chmod(fixture_modes[1])
                        save_path.parent.chmod(fixture_modes[0])
                if drop_pressure_sha:
                    delattr(args, "field_pressure_sha256")
                with patch.object(watch, "HOST", ordinary_host), patch.object(watch, "PRESSURE_HOST", pressure_host):
                    return watch.live_result(folder, args, "player")

        unstaged = run_case(False)
        self.assertIs(unstaged["fieldOrders"]["pressureStaged"], False)
        self.assertIsNone(unstaged["fieldOrders"]["stagedPressure"])
        self.assertIs(unstaged["fieldOrders"]["pressure"]["pressureStaged"], False)
        for key in (opening, single_id, group_id, stress_open, stress_id):
            self.assertIn(f"live-issues/RidgeMatches/{key}.crossing-match", unstaged["files"])
        self.assertFalse(any(k.startswith("live-issues/PressureFixture/") for k in unstaged["files"]))

        staged_res = run_case(True)
        self.assertIs(staged_res["fieldOrders"]["pressureStaged"], True)
        self.assertIsNone(staged_res["fieldOrders"]["pressure"])
        self.assertIs(staged_res["fieldOrders"]["stagedPressure"]["pressureStaged"], True)
        self.assertEqual(len(staged_res["fieldOrders"]["notes"]), len(unstaged["fieldOrders"]["notes"]) + 1)
        for key in (opening, single_id, group_id):
            self.assertIn(f"live-issues/RidgeMatches/{key}.crossing-match", staged_res["files"])
        for key in (stress_open, stress_id):
            self.assertIn(f"live-issues/PressureFixture/{key}.crossing-match", staged_res["files"])
            self.assertNotIn(f"live-issues/RidgeMatches/{key}.crossing-match", staged_res["files"])

        for staged_flag in (False, True):
            with self.subTest(wrong_host_for_staged=staged_flag), self.assertRaisesRegex(ValueError, "field input receipt"):
                run_case(staged_flag, wrong_host=True)
        with self.assertRaises(FileNotFoundError):
            run_case(True, move_staged_to_ridge=True)
        for staged_flag, bad_flags in (
                (False, (False, False, True)), (False, (False, False, 0)), (False, (False, False, "MISSING")),
                (True, (False, False, False)), (True, (False, False, 1)), (True, (False, False, "MISSING")),
                (True, (True, False, True)), (True, (False, True, True))):
            with self.subTest(staged=staged_flag, bad_flags=bad_flags), self.assertRaises(ValueError):
                run_case(staged_flag, trial_flags=bad_flags)
        for modes in ((0o700, 0o644), (0o750, 0o600)):
            with self.subTest(fixture_modes=modes), self.assertRaisesRegex(ValueError, "owner-only"):
                run_case(True, fixture_modes=modes)
        with self.assertRaisesRegex(ValueError, "--field-pressure"):
            run_case(True, drop_pressure_sha=True)

        # _single must call managed.require_host(ROOT/"Crossing", field_pressure=staged) and bind the selected binary across capture.
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary).resolve()
            root.chmod(0o700)
            player = root / "player"
            write_private(player, b"synthetic player")
            player.chmod(0o700)
            ordinary_host, pressure_host = root / "Host/CrossingServer", root / "PressureHost/CrossingServer"
            write_private(ordinary_host, b"ordinary host v1")
            write_private(pressure_host, b"pressure host v1")
            source = root / "pressure.rcm"
            for mode, mutate_target in (("plain", None), ("unstaged", None), ("staged", None),
                                        ("unstaged", ordinary_host), ("staged", pressure_host)):
                staged_flag = mode == "staged"
                write_private(source, watch.PRESSURE_FIXTURE.read_bytes() if staged_flag else b"synthetic solo pressure")
                out = root / f"single-{mode}-{mutate_target.parent.name if mutate_target else 'clean'}"
                argv = ["--output", str(out), "--lobby", "--cycles", "1", "--warmup-ticks", "60", "--ticks", "60"]
                argv.extend(["--verify-live-issues"] if mode == "plain" else
                            ["--verify-field-orders", "--field-pressure", str(source)] +
                            (["--field-pressure-staged"] if staged_flag else []))
                args = watch.parse_case(argv)
                def fake_capture(_args, _folder, _config, _plan, available):
                    available()
                    if mutate_target is not None:
                        mutate_target.write_bytes(b"replaced during capture")
                    return {"ok": True}
                with patch.object(watch, "PLAYER", player), patch.object(watch, "HOST", ordinary_host), \
                        patch.object(watch, "PRESSURE_HOST", pressure_host), \
                        patch.object(watch, "check_player", return_value="arm64"), \
                        patch.object(watch, "player_stamp", return_value="stamp"), \
                        patch.object(watch.toolchain, "scratch"), \
                        patch.object(managed, "require_host") as req_host, \
                        patch.object(watch, "capture", side_effect=fake_capture), \
                        patch.object(watch, "live_result", return_value={"features": {"ok": True}}), \
                        patch.object(watch, "save_summary", return_value=out / "summary.json"), \
                        redirect_stdout(io.StringIO()):
                    if mutate_target is None:
                        watch._single(args)
                    else:
                        with self.assertRaisesRegex(ValueError, "Input host changed during capture"):
                            watch._single(args)
                        mutate_target.write_bytes(b"ordinary host v1" if not staged_flag else b"pressure host v1")
                    req_host.assert_called_once_with(watch.ROOT / "Crossing", field_pressure=staged_flag)

    def test_staged_host_symbol_never_reaches_the_ordinary_host(self):
        """Watch trusts managed.require_host to tell the two hosts apart. Exercise the real
        variant admission on synthetic evaluated inputs, without an SDK or a build."""
        import managed
        root = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        (root / "Tools").mkdir()
        for name in ("managed.py", "host.sh", "toolchain.py"):
            (root / "Tools" / name).write_bytes(b"synthetic tool")
        symbols, requests = {}, []

        def evaluated(project, spec, profile, tools, *, artifacts, restore, properties):
            selected = [p for p in properties if p.startswith("-p:CrossingFieldPressure=")]
            requests.append(selected)
            return dict(profile=dict(DefineConstants=symbols[selected[0]], TargetPath=str(artifacts / "CrossingServer")),
                        files={})
        ordinary, staged = "-p:CrossingFieldPressure=false", "-p:CrossingFieldPressure=true"
        good = {ordinary: "TRACE;RELEASE", staged: "TRACE;RELEASE;CROSSING_FIELD_FIXTURE"}
        self.enterContext(patch.object(managed.toolchain, "resolve",
                                       return_value=dict(paths=dict(macos_sdk="sdk"), versions={})))
        self.enterContext(patch.object(managed, "inputs", side_effect=evaluated))
        # An inherited value cannot replace the explicit global property.
        self.enterContext(patch.dict(os.environ, {"CrossingFieldPressure": "true"}))

        layouts = [managed.host_layout(root, field_pressure=flag) for flag in (False, True)]
        self.assertFalse(set(layouts[0]) & set(layouts[1]))
        symbols.update(good)
        records = []
        for flag, (output, receipt, _, _) in zip((False, True), layouts):
            source = managed.host_inputs(root, field_pressure=flag)[0]
            self.assertEqual(requests[-1], [staged if flag else ordinary])
            self.assertEqual(source.get("variant"), "field-pressure-staged" if flag else None)
            binary = output / "CrossingServer"
            binary.parent.mkdir(parents=True)
            receipt.parent.mkdir(parents=True, exist_ok=True)
            binary.write_bytes(b"staged host" if flag else b"ordinary host")
            binary.chmod(0o700)
            receipt.write_text(json.dumps(dict(source=source, binary=watch.digest(binary))))
            records.append((binary, receipt, binary.read_bytes(), receipt.read_bytes()))
            managed.require_host(root, field_pressure=flag)
        managed.require_host(root)  # The default is the ordinary host.

        # Either host installed in the other's place, even with its own valid
        # receipt, is stale. So is a changed binary under a matching receipt.
        for flag in (False, True):
            binary, receipt, data, proof = records[flag]
            other = records[not flag]
            for label, body, record in (("other host and receipt", other[2], other[3]), ("other host", other[2], proof)):
                binary.write_bytes(body)
                receipt.write_bytes(record)
                with self.subTest(staged=flag, label=label), self.assertRaisesRegex(ValueError, "stale native host"):
                    managed.require_host(root, field_pressure=flag)
            binary.write_bytes(data)
            receipt.write_bytes(proof)
            managed.require_host(root, field_pressure=flag)

        # A project that always defines the symbol, or never does, is refused
        # at evaluation, before any receipt can be consulted or published.
        for flag, key, wrong in ((False, ordinary, good[staged]), (True, staged, good[ordinary])):
            symbols.update(good)
            symbols[key] = wrong
            with self.subTest(staged=flag, symbols=wrong), self.assertRaisesRegex(ValueError, "do not match the requested variant"):
                managed.require_host(root, field_pressure=flag)
        for bad in (0, 1, None, "true"):
            with self.subTest(bad_variant=bad), self.assertRaisesRegex(ValueError, "explicit host variant"):
                managed.host_layout(root, field_pressure=bad)

    def test_incomplete_gpu_coverage_and_transient_memory(self):
        result = watch.analyze(self.folder, 3, 59, rate=30, speed=10, frequency=1000)
        self.assertTrue(result["memory"]["allocated"]["persistentRise"])
        self.assertFalse(result["memory"]["monoUsed"]["persistentRise"])
        self.assertEqual(3, len(result["cycles"]))
        for cycle in result["cycles"]:
            self.assertEqual(11, cycle["native"]["cpuMs"]["timing"]["median"])
            self.assertEqual(1, cycle["native"]["gpuMs"]["valid"])
            self.assertIsNone(cycle["native"]["gpuMs"]["timing"])
            self.assertAlmostEqual(30, cycle["simulationTicksPerSecond"])

    def test_poll_span_includes_transition_and_splits_repeats_from_batches(self):
        # A repeated initial view can predate the first completed worker batch.
        rows = [dict(tick=str(tick), wallSeconds=str(wall), contacts="2", reportAgeMs=str(age),
                     readyToPollMs="0")
                for tick, wall, age in [(1, 1, -1), (1, 1.5, -1), (4, 2, 1), (4, 3, 17), (5, 5, 3)]]
        sample = watch.poll_span(rows)
        self.assertEqual(sample["ticks"], 4)
        self.assertEqual(sample["seconds"], 4)
        self.assertEqual(sample["intervals"], 4)
        self.assertEqual(sample["publications"], 2)
        self.assertEqual(sample["multiStepPublications"], 1)
        self.assertEqual(sample["lastBatchSteps"], 1)
        self.assertEqual(sample["publishedAge"]["measured"], 2)
        self.assertEqual(sample["publishedAge"]["ms"]["max"], 3)
        self.assertEqual(sample["repeatedAge"]["measured"], 1)
        self.assertEqual(sample["repeatedAge"]["eligiblePolls"], 2)
        self.assertEqual(sample["repeatedAge"]["ms"]["max"], 17)
        self.assertIsNone(watch.poll_span(rows[:2])["repeatedAge"]["ms"])
        for change in (dict(wallSeconds="1"), dict(wallSeconds="nan"), dict(reportAgeMs="-1"), dict(tick="0")):
            with self.subTest(change=change), self.assertRaises(ValueError):
                watch.poll_span([*rows[:2], dict(rows[2], **change), *rows[3:]])
        # Slow only the first poll interval. Preserve the independent steady sample.
        raw = self.frames.read_text().splitlines()
        for i, line in enumerate(raw):
            fields = line.split(",")
            if fields[0] == "1" and fields[1] != "0":
                fields[3] = str(float(fields[3])+1)
                raw[i] = ",".join(fields)
        self.frames.write_text("\n".join(raw))
        sample = watch.analyze(self.folder, 3, 59, rate=30, speed=10, frequency=1000)["cycles"][0]
        self.assertAlmostEqual(sample["simulationTicksPerSecond"], 30)
        self.assertAlmostEqual(sample["pollSpan"]["simulationTicksPerSecond"], 58/(1+58/30))

    def test_gpu_clock_bounds_and_old_unseen_stamp(self):
        raw = self.frames.read_text()
        # Poll 12 originally has a 7 ms duration and a seven-tick completion.
        for clocks, expected in (("0,112", "Unbounded"), ("119,120", "Contradictory"),
                                 ("0,111", "Contradictory"), ("119,111", "Contradictory"),
                                 ("117,112", "Contradictory"), ("118,112", "Consistent")):
            self.frames.write_text(raw.replace("119,112,Consistent", clocks + "," + expected))
            gpu = watch.analyze(self.folder, 3, 59, rate=30, speed=10, frequency=1000)["cycles"][0]["native"]["gpuMs"]
            self.assertEqual(gpu["valid"], int(expected == "Consistent"))
            self.assertEqual(gpu["evidence"][expected], 1)
            self.assertEqual(gpu["unboundedReadings"] is not None, expected == "Unbounded")
        self.frames.write_text(raw.replace("119,112,Consistent", "0,112,Consistent"))
        with self.assertRaisesRegex(ValueError, "source clocks"):
            watch.analyze(self.folder, 3, 59, rate=30, speed=10, frequency=1000)
        self.frames.write_text(raw)
        stats = self.samples({112: (99, 11)})[0]["native"]
        self.assertEqual(stats["cpuMs"]["valid"], 50)
        self.assertEqual(stats["gpuMs"]["valid"], 0)
        self.assertEqual(stats["gpuMs"]["evidence"]["Stale"], 1)

    def test_slow_window_is_visible_despite_fast_opening(self):
        rows = watch.values(self.frames)[:15]
        for i, row in enumerate(rows):
            # One game minute per 60 ticks in this deliberately slow test clock.
            row["tick"] = str(1 + 10 * i)
            row["wallSeconds"] = str(i / 60 + max(0, i - 12) * .5)
        windows = watch.live_windows(rows, rate=1, speed=80)
        self.assertEqual([w["minute"] for w in windows], [2, 3])
        self.assertGreater(windows[0]["pollsPerSecond"], 59)
        slow = windows[1]
        self.assertLess(slow["pollsPerSecond"], 2)
        self.assertEqual((slow["fromTick"], slow["throughTick"]), (121, 141))
        self.assertEqual(slow["over100ms"], 2)
        self.assertEqual(slow["ticksPerPoll"]["max"], 10)
        self.assertAlmostEqual(slow["stepMs"]["mean"], 1)
        self.assertEqual(slow["publications"], 2)
        self.assertEqual(slow["workerQueueMs"]["mean"], .2)
        self.assertEqual(slow["readyToPollMs"]["mean"], 1.8)
        self.assertEqual(slow["reportAgeMs"]["median"], 2.5)
        self.assertAlmostEqual(slow["workerStepMs"]["mean"], .4)
        self.assertEqual(slow["allocations"]["attributedBytes"], 840)
        self.assertEqual(slow["allocations"]["totals"]["nestedStepBytes"], 0)
        missing = dict(rows[-1], nestedReportBytes="-1")
        partial = watch.live_windows(rows[:-1] + [missing], rate=1, speed=80)[-1]["allocations"]
        self.assertEqual(partial["valid"]["nestedReportBytes"], 1)
        self.assertEqual(partial["totals"]["producerReportBytes"], 600)
        self.assertIsNone(partial["totals"]["nestedReportBytes"])
        self.assertIsNone(partial["attributedBytes"])
        absent = watch.allocation_coverage([dict(rows[-1], **dict.fromkeys(watch.ALLOCATION_FIELDS, "-1"))])
        self.assertTrue(all(v is None for v in absent["totals"].values()))
        self.assertEqual(sum(absent["valid"].values()), 0)
        del missing["nestedReportBytes"]
        with self.assertRaisesRegex(ValueError, "nestedReportBytes"):
            watch.live_windows(rows[:-1] + [missing], rate=1, speed=80)
        repeat = dict(rows[-1], tick=rows[-2]["tick"])
        with self.assertRaisesRegex(ValueError, "Repeated Watch report"):
            watch.live_windows(rows[:-1] + [repeat], rate=1, speed=80)
        repeat.update(workerStepMs=0, workerReportMs=0, publishMs=0, workerQueueMs=0, readyToPollMs=0)
        with self.assertRaisesRegex(ValueError, "Repeated Watch report counted allocations"):
            watch.live_windows(rows[:-1] + [repeat], rate=1, speed=80)
        repeat.update(dict.fromkeys(watch.ALLOCATION_FIELDS, -1))
        held = watch.live_windows(rows[:-1] + [repeat], rate=1, speed=80)[-1]
        self.assertEqual(held["allocations"]["attributedBytes"], 420)
        self.assertEqual(held["publications"], 1)
        self.assertAlmostEqual(held["workerReportMs"]["mean"], .6)
        self.assertAlmostEqual(held["publicationsPerSecond"], held["pollsPerSecond"] / 2)
        # Keep the preceding minute's final publication through a repeated report.
        pause = dict(repeat, tick=rows[-3]["tick"], wallSeconds=rows[-2]["wallSeconds"])
        gap = watch.live_windows(rows[:-2] + [pause, rows[-1]], rate=1, speed=80)[-1]
        self.assertEqual(gap["publications"], 1)
        self.assertAlmostEqual(gap["publicationIntervalMs"]["max"], 1000 * gap["seconds"], places=3)
        silent = watch.live_windows(rows[:-2] + [pause, dict(pause, wallSeconds=rows[-1]["wallSeconds"])],
                                    rate=1, speed=80)[-1]
        self.assertEqual(silent["publicationsPerSecond"], 0)
        self.assertIsNone(silent["publicationIntervalMs"])
        self.assertIsNone(silent["workerStepMs"])
        self.assertIsNone(silent["allocations"]["attributedBytes"])
        for field, value in (("tick", "0"), ("wallSeconds", "nan"), ("wallSeconds", "0"),
                             ("stepMs", "-1"), ("reportMs", "inf"), ("workerStepMs", "nan"),
                             ("workerReportMs", "-.2"), ("publishMs", ".9"), ("reportAgeMs", "1.5"),
                             ("readyToPollMs", "inf"), ("workerQueueMs", ".4"),
                             ("nestedStepBytes", "-2"), ("producerReportBytes", "1.2"),
                             ("producerStepBytes", str(2**63))):
            with self.subTest(field=field), self.assertRaises(ValueError):
                watch.live_windows(rows[:-1] + [dict(rows[-1], **{field: value})], rate=1, speed=80)

    def test_cpu_hitches_and_missing_samples(self):
        summary = watch.hitches([(1, 12), (2, 47), (3, 0), (4, 59), (5, 38)])
        self.assertEqual(summary, dict(over33ms=3, longestRun=2, peak=dict(stamp=4, cpuMs=59)))

    def test_transition_is_reported_separately(self):
        self.frames.write_text(self.frames.read_text().replace(",104,11,5,", ",104,233,5,"))
        cycle = watch.analyze(self.folder, 3, 59, rate=30, speed=10, frequency=1000)["cycles"][0]
        self.assertEqual(cycle["transitionCpuHitches"]["peak"]["cpuMs"], 233)
        self.assertEqual(cycle["cpuHitches"]["over33ms"], 0)

    def samples(self, changes):
        data = self.frames.read_text()
        for original, (stamp, ms) in changes.items():
            data = data.replace(f",{original},11,5,", f",{stamp},{ms},5,")
        self.frames.write_text(data)
        return watch.analyze(self.folder, 3, 59, rate=30, speed=10, frequency=1000)["cycles"]

    def test_transition_owns_delayed_sample(self):
        cycles = self.samples({107: (107, 85), 108: (107, 85), 200: (107, 85)})
        first = cycles[0]
        self.assertEqual(first["transitionCpuHitches"]["over33ms"], 1)
        self.assertEqual(first["cpuHitches"]["over33ms"], 0)
        for metric in ("cpuMs", "mainMs", "renderMs"):
            self.assertEqual(first["native"][metric]["valid"], 50)
        self.assertIsNone(cycles[1]["transitionCpuHitches"])

    def test_transition_gaps_are_not_consecutive(self):
        for invalid in ((0, 55), (102, 55), (103, 0), (103, "inf"), (58, 55)):
            with self.subTest(invalid=invalid):
                original = self.frames.read_text()
                cycle = self.samples({102: (102, 55), 103: invalid, 104: (104, 56)})[0]
                self.frames.write_text(original)
                self.assertIsNone(cycle["transitionCpuHitches"])
                self.assertEqual(cycle["transitionCpuCoverage"], dict(valid=7, eligiblePolls=8))

    def test_steady_duplicates_break_streaks(self):
        cycle = self.samples({110: (110, 35), 111: (110, 35), 112: (112, 46)})[0]
        self.assertEqual(cycle["cpuHitches"]["over33ms"], 2)
        self.assertEqual(cycle["cpuHitches"]["longestRun"], 1)
        self.assertEqual(cycle["cpuHitches"]["peak"]["stamp"], 112)

    def test_pinned_allocation_is_exclusive_and_cannot_be_timing(self):
        # The ordinary viewer may spend several Unity frames awaiting one
        # readback. Keep the same player inputs and the same guarded lease.
        base = ["--lobby", "--configuration", "defaults", "--cycles", "1", "--ticks", "60",
                "--output", str(self.folder)]
        pin = ["--seed", "23891", "--starts", "2"]
        with patch.dict(os.environ, {}, clear=True):
            normal = watch.parse_case(base + pin)
            check = watch.parse_case(base + pin + ["--allocation-only"])
            self.assertEqual(watch.resource_for(check), "measure")
            self.assertEqual(watch_defaults.controls(vars(normal)), watch_defaults.controls(vars(check)))
            self.assertFalse(watch_defaults.diagnostic_run(normal, "IL2CPP", {}))
            self.assertTrue(watch_defaults.diagnostic_run(check, "IL2CPP", {}))
            for flags in ([], pin[:2], pin[2:], *(pin + option.split() for option in
                          ("--timing", "--gpu", "--no-record", "--view west", "--speed 2",
                           "--ticks 61", "--verify-live-issues", "--cycles 2", "--configuration fixed"))):
                with self.subTest(flags=flags), redirect_stderr(io.StringIO()), self.assertRaises((ValueError, SystemExit)):
                    watch.parse_case(base + ["--allocation-only"] + flags)
            with patch.dict(os.environ, CROSSING_GPU_TAGS="1"), self.assertRaises(ValueError):
                watch.parse_case(base + pin + ["--allocation-only"])

    def test_allocation_waits_require_first_free_frame_and_actual_completion(self):
        # Derive only blocked intervals from camera markers. Never fabricate
        # wall-clock samples for them, including when completion is immediate.
        pairs = [(1, 7), (7, 7), (8, 10)]
        self.assertEqual(watch.live_viewer_waits("", pairs, True), 6)
        for frame in (6, 8):
            with self.subTest(frame=frame), self.assertRaises(ValueError):
                watch.live_viewer_waits("", [(1, 7), (frame, 9)], True)
        with self.assertRaises(ValueError):
            watch.analyze(self.folder, 3, 59, rate=30, speed=10, frequency=1000, allocation=("", ""))
        self.frames.write_text(self.frames.read_text().replace("\n1,11,", "\n1,10,"))
        with self.assertRaisesRegex(ValueError, "Missing or reordered poll"):
            watch.analyze(self.folder, 3, 59, rate=30, speed=10, frequency=1000)

    def waited(self, late=None):
        """Replay CheckedWatch holds in producer order: plan, mirror then main camera, then proofs.
        Each cycle ends with unlogged walker frames and its lobby pairs."""
        header = self.frames.read_text().splitlines()[0].split(",")
        rows = watch.values(self.frames)
        schedule = []
        for c in range(4):
            schedule += [r for r in rows if r["cycle"] == str(c)] + [None] * watch.LOBBY_SUBMISSIONS
        events, blocks, frame, waits = [], [], 340, dict.fromkeys(range(4), 0)
        for k, row in enumerate(schedule):
            begin, delay, mirror = frame, (16, 11, 1, 0)[k % 4], k % 3 != 0
            blocks.append(len(events))
            events.append(f"LANDSCAPE STATIC cube=False views={1 + mirror} meshes=1")
            for slot in ((3, 0) if mirror else (0,)):
                events += [f"PILOT CAMERA slot={slot} mirror={slot == 3} begin frame={begin}",
                           f"PILOT CAMERA slot={slot} marker=sent frame={begin}"]
            if mirror:
                events.append(f"PILOT CAMERA slot=3 proven=True frame={begin + delay // 2}")
            events.append(f"PILOT CAMERA slot=0 proven=True frame={begin + delay}")
            frame = max(begin + 1, begin + delay)
            if row is not None:
                row.update(pollFrame=begin, rendered=k + 1)
                if schedule[k + 1] is not None:
                    waits[int(row["cycle"])] += max(0, delay - 1)
                else:
                    frame += 3
            frame += k == late
        self.frames.write_text("\n".join([",".join(header)] + [",".join(str(r[h]) for h in header) for r in rows]) + "\n")
        (self.folder / "unity.log").write_text("\n".join(events) + "\n")
        return events, blocks, waits

    def test_ordinary_viewer_waits_are_proven_and_never_timed_as_frames(self):
        events, blocks, waits = self.waited()
        rows = watch.values(self.frames)
        self.assertEqual([(int(r["pollFrame"]), int(r["rendered"])) for r in rows[:3]], [(340, 1), (356, 2), (367, 3)])
        self.assertEqual(int(rows[59]["rendered"]), 59 + watch.LOBBY_SUBMISSIONS + 1)
        result = watch.analyze(self.folder, 3, 59, rate=30, speed=10, frequency=1000)
        self.assertTrue(result["notes"][0].startswith("Cycles with viewerWaits"))
        for cycle in result["cycles"]:
            self.assertGreater(waits[cycle["cycle"]], 0)
            self.assertEqual(cycle["viewerWaits"], dict(waitFrames=waits[cycle["cycle"]], polls=59,
                                                        nativeContinuity="unavailable"))
            self.assertIsNone(cycle["cpuHitches"])
            self.assertIsNone(cycle["transitionCpuHitches"])
            self.assertAlmostEqual(cycle["simulationTicksPerSecond"], 30)
            self.assertEqual(cycle["pollSpan"]["intervals"], 58)
        raw = self.frames.read_text().splitlines()
        log = self.folder / "unity.log"

        def rejected(lines=raw, text=events):
            self.frames.write_text("\n".join(lines) + "\n")
            log.write_text("\n".join(text) + "\n")
            with self.assertRaisesRegex(ValueError, "Missing or reordered poll"):
                watch.analyze(self.folder, 3, 59, rate=30, speed=10, frequency=1000)

        def field(line, index, change):
            parts = line.split(",")
            parts[index] = str(change(int(parts[index])))
            return ",".join(parts)

        poll = 1 + 59 + 5  # Cycle one, sixth poll. Its pair has a mirror and a one-frame proof.
        k = int(raw[poll].split(",")[4]) - 1
        m = blocks[k]
        self.assertEqual(events[m], "LANDSCAPE STATIC cube=False views=2 meshes=1")
        lobby = blocks[59 + 10]
        cases = dict(
            missing=(raw[:poll] + raw[poll+1:], events),
            duplicated=(raw[:poll+1] + raw[poll:], events),
            reordered=(raw[:poll] + [raw[poll+1], raw[poll]] + raw[poll+2:], events),
            mismatched=(raw[:poll] + [field(raw[poll], 1, lambda v: v + 1)] + raw[poll+1:], events),
            lobbyOrdinal=(raw[:60] + [field(line, 4, lambda v: v - 1) for line in raw[60:]], events),
            unproven=(raw, events[:m+6] + events[m+7:]),
            duplicatedMarker=(raw, events[:m+4] + [events[m+4]] + events[m+4:]),
            invalidSlot=(raw, events[:m+3] + [events[m+3].replace("slot=0", "slot=1")] + events[m+4:]),
            unplanned=(raw, events[:m] + events[m+1:]),
            wrongPlan=(raw, events[:m] + [events[m].replace("views=2", "views=1")] + events[m+1:]),
            lateProof=(raw, events[:m+6] + [events[m+6].rsplit("=", 1)[0] + "=9999"] + events[m+7:]),
            missingLobby=(raw, events[:lobby] + events[blocks[59 + 11]:]),
            gapAlone=(raw, [e for e in events if not e.startswith("PILOT CAMERA")]))
        for name, (lines, text) in cases.items():
            with self.subTest(case=name):
                rejected(lines, text)
        with self.subTest(case="noLog"):
            self.frames.write_text("\n".join(raw) + "\n")
            log.unlink()
            with self.assertRaisesRegex(ValueError, "Missing or reordered poll"):
                watch.analyze(self.folder, 3, 59, rate=30, speed=10, frequency=1000)
        with self.subTest(case="lateUnexplained"):
            self.frames.write_text("\n".join(raw) + "\n")
            self.waited(late=k)
            with self.assertRaisesRegex(ValueError, "Unexplained viewer gap"):
                watch.analyze(self.folder, 3, 59, rate=30, speed=10, frequency=1000)

    def test_viewer_waits_binds_live_issue_prelude_variants_and_rejects_drift(self):
        # Match real producer cadence: live panels (+3 each), history/solo/drill, single input,
        # optional group & pressure field trials, Watch openings, then cycles + 30 lobby pairs each.
        def build(prelude, *, cycle_sizes=(7, 15)):
            events, blocks, frames = [], [], []
            frame = 100
            rendered = 0
            def emit(delay, mirror, gap=0):
                nonlocal frame, rendered
                begin = frame
                blocks.append(len(events))
                events.append(f"LANDSCAPE STATIC cube=False views={1 + mirror} meshes=1")
                for slot in ((3, 0) if mirror else (0,)):
                    events.extend((f"PILOT CAMERA slot={slot} mirror={slot == 3} begin frame={begin}",
                                   f"PILOT CAMERA slot={slot} marker=sent frame={begin}"))
                if mirror:
                    events.append(f"PILOT CAMERA slot=3 proven=True frame={begin + delay // 2}")
                events.append(f"PILOT CAMERA slot=0 proven=True frame={begin + delay}")
                frame = max(begin + 1, begin + delay) + gap
                rendered += 1
                return begin, rendered

            def emit_run(count, gap=1):
                begins = []
                for j in range(count):
                    b, _ = emit((4, 1, 0, 2)[j % 4], j % 2 == 0, gap=gap)
                    begins.append(b)
                return begins

            def field_line(crew, begins):
                names = ("yard", "sweeping", "survey", "click", "down", "up",
                         "target", "delayed", "motion", "overview", "home") if crew else ("target", "motion")
                assert len(begins) >= len(names)
                chosen = begins[:len(names) - 1] + [begins[-1]]
                return "Watch field verified " + json.dumps({name: dict(frame=f) for name, f in zip(names, chosen)})

            if prelude is not None:
                # 25 + 3 + 3 + 3 + 15 = 49 cameras at solo/drill; +5 = 54 at input; +49 = 103 at group.
                emit_run(25)
                events.append("Live issue panel verified tick=4 applied=4 viewer=-1 test=False frames=0 id=" + "a"*32)
                for viewer, test in ((0, False), (1, False), (1, True)):
                    emit_run(3)
                    events.append(f"Live issue panel verified tick=5 applied=5 viewer={viewer} test={test} frames=0 id=" + "a"*32)
                emit_run(15)
                events.append("Live history verified held=6 rewind=5 live=7 viewer=0")
                events.append("Private solo save verified id=" + "b"*32 + " tick=1")
                events.append("Watch drill verified tick=2 checkpoints=2")
                single_begins = emit_run(5)
                events.append("Watch input verified host=" + "c"*64 + " id=" + "d"*32)
                if prelude >= 2:
                    events.append(field_line(False, single_begins))
                    group_begins = emit_run(49)
                    events.append(field_line(True, group_begins))
                if prelude == 3:
                    pressure_begins = emit_run(20)
                    events.append(field_line(True, pressure_begins))
            events.append("Watch openings pairedDraws=240 requested=0 assigned=165 stamp=C707320596B5D5A0")
            prelude_end = rendered
            frame += 5
            waits = dict.fromkeys(range(len(cycle_sizes)), 0)
            for cycle, count in enumerate(cycle_sizes):
                for j in range(count):
                    delay = (9, 10, 0, 11)[j % 4]
                    begin, ordinal = emit(delay, j % 3 != 0, gap=3 if j == count - 1 else 0)
                    frames.append(dict(cycle=str(cycle), pollFrame=str(begin), rendered=str(ordinal)))
                    if j + 1 < count:
                        waits[cycle] += max(0, delay - 1)
                for j in range(watch.LOBBY_SUBMISSIONS):
                    emit((1, 0, 2)[j % 3], j % 2 == 0)
            return events, blocks, frames, waits, prelude_end

        # Verify exact real raw counts (49 solo, 54 input, 103 group + 7 + 30 + 15 + 30 = 185).
        events, blocks, frames, waits, prelude_end = build(2)
        self.assertEqual((prelude_end, int(frames[0]["rendered"]), int(frames[7]["rendered"]), len(blocks)),
                         (103, 104, 141, 185))
        self.assertEqual(watch.viewer_waits("\n".join(events), frames, 1, prelude=2), waits)

        # Verify input-only (prelude=0) and field+pressure (prelude=3) variants.
        for mode, expected_prelude in ((0, 54), (3, 123)):
            ev, bl, fr, wt, pe = build(mode)
            self.assertEqual((pe, int(fr[0]["rendered"]), len(bl)),
                             (expected_prelude, expected_prelude + 1, expected_prelude + 7 + 30 + 15 + 30))
            self.assertEqual(watch.viewer_waits("\n".join(ev), fr, 1, prelude=mode), wt)

        # Ordinary non-live run (prelude=None) must reject prelude markers, pre-openings cameras,
        # and shifted ordinals (never guessing an offset from frames[0]["rendered"]).
        plain_events, _, plain_frames, plain_waits, plain_end = build(None)
        self.assertEqual((plain_end, int(plain_frames[0]["rendered"])), (0, 1))
        self.assertEqual(watch.viewer_waits("\n".join(plain_events), plain_frames, 1, prelude=None), plain_waits)
        with self.assertRaisesRegex(ValueError, "Unexpected live issue prelude"):
            watch.viewer_waits("\n".join(events), frames, 1, prelude=None)
        with self.assertRaisesRegex(ValueError, "Unbound renderer ordinal"):
            watch.viewer_waits("\n".join(plain_events), [dict(r, rendered=str(int(r["rendered"]) + 103)) for r in plain_frames], 1, prelude=None)
        pre_cam = [
            "LANDSCAPE STATIC cube=False views=1 meshes=1",
            "PILOT CAMERA slot=0 mirror=False begin frame=1",
            "PILOT CAMERA slot=0 marker=sent frame=1",
            "PILOT CAMERA slot=0 proven=True frame=1",
        ]
        with self.assertRaisesRegex(ValueError, "before Watch openings"):
            watch.viewer_waits("\n".join(pre_cam + plain_events), plain_frames, 1, prelude=None)
        for wrong_mode in (0, 3):
            with self.subTest(wrong_mode=wrong_mode), self.assertRaisesRegex(ValueError, "prelude markers"):
                watch.viewer_waits("\n".join(events), frames, 1, prelude=wrong_mode)

        # Extra camera between last Watch field verified and Watch openings must reject.
        openings_at = next(i for i, line in enumerate(events) if line.startswith("Watch openings "))
        extra_cam = [
            "LANDSCAPE STATIC cube=False views=1 meshes=1",
            "PILOT CAMERA slot=0 mirror=False begin frame=999",
            "PILOT CAMERA slot=0 marker=sent frame=999",
            "PILOT CAMERA slot=0 proven=True frame=999",
        ]
        with self.assertRaisesRegex(ValueError, "between prelude and Watch openings"):
            watch.viewer_waits("\n".join(events[:openings_at] + extra_cam + events[openings_at:]), frames, 1, prelude=2)

        # Missing/reordered/forged prelude markers, cut frame mismatch, dropped prelude plan/proof,
        # and shifted measured ordinal must all reject.
        solo_at = next(i for i, line in enumerate(events) if line.startswith("Private solo save verified "))
        drill_at = next(i for i, line in enumerate(events) if line.startswith("Watch drill verified "))
        field_lines = [i for i, line in enumerate(events) if line.startswith("Watch field verified ")]
        m = blocks[10]  # Prelude camera pair with mirror.
        bad_cases = dict(
            missingOpenings=(events[:openings_at] + events[openings_at+1:], frames),
            missingDrill=(events[:drill_at] + events[drill_at+1:], frames),
            reorderedSoloDrill=(events[:solo_at] + [events[drill_at], events[solo_at]] + events[drill_at+1:], frames),
            droppedPreludePlan=(events[:m] + events[m+1:], frames),
            droppedPreludeProof=(events[:m+6] + events[m+7:], frames),
            wrongPreludeMirror=(events[:m] + [events[m].replace("views=2", "views=1")] + events[m+1:], frames),
            forgedCutFrame=(events[:field_lines[1]] +
                            [events[field_lines[1]].replace('"yard": {"frame": ', '"yard": {"frame": 99999, "x": ')] +
                            events[field_lines[1]+1:], frames),
            boolCutFrame=(events[:field_lines[0]] +
                          ['Watch field verified {"target": {"frame": true}, "motion": {"frame": 1}}'] +
                          events[field_lines[0]+1:], frames),
            shiftedOrdinal=(events, [dict(frames[0], rendered="105"), *frames[1:]]),
        )
        for name, (bad_events, bad_frames) in bad_cases.items():
            with self.subTest(case=name), self.assertRaises(ValueError):
                watch.viewer_waits("\n".join(bad_events), bad_frames, 1, prelude=2)

    def fresh_desk(self, proofs):
        """Fresh menu order: audience to tick 17, seat zero at 18, seat one panning to 87, then 30 lobby pairs.
        Ground proofs precede the listed submissions. Plant lines reuse the routed fixture."""
        selection, route, packed = (next(line for line in ROUTED_PLANTS.splitlines() if line.startswith(prefix))
                                    for prefix in ("PILOT PLANTS sites=", "PILOT PLANT ROUTING ", "PILOT PLANTS PACKED "))
        board, stamp, lobby = "1234ABCD", "000000001234ABCD", ("ABCD1234", "00000000ABCD1234")
        active, total = 87, 117
        rows = [dict(cycle="0", pollFrame=str(101+j), rendered=str(j+1), tick=str(j+1 if j < 16 else 60))
                for j in range(active)]
        begins = [101+j for j in range(total)]
        probes = [*range(7), *range(active, active+7)]
        log = ["LANDSCAPE SOURCE dry=3 bank=6 inland=3 pages=1 dryVertices=4 bankVertices=4 stride=44 "
               "dryWidth=2 bankWidth=2 uploadBytes=370 limit=1000"]
        for j, frame in enumerate(begins):
            if j in proofs:
                log.append("Public ground proved=2 scratch=released")
            log += [selection, route, packed.replace("plan=direct", "plan=lobby" if j >= active else "plan=direct"),
                    "BLADE VIEW cells=1", "LANDSCAPE STATIC cube=False views=2 meshes=1 source=3 bank=2 inland=1 color=3"]
            for slot in (3, 0):
                log += [f"PILOT CAMERA slot={slot} mirror={slot == 3} begin frame={frame}",
                        f"PILOT CAMERA slot={slot} marker=sent frame={frame}"]
            pov = {16: -1, 17: 0, active-1: 1}.get(j)
            if pov is not None:
                log += [f"LIVE DESK cycle=0 frame={frame} tick=60 pov={pov} stamp={j}",
                        f"PUBLIC BIND status=bound cubes=7/7 cycle=0 pov={pov} survey={board} stamp={stamp} lobby=False"]
            log += [f"PILOT CAMERA slot={slot} proven=True frame={frame+1}" for slot in (3, 0)]
            if j == active-1:
                log.append(f"LIVE WALKERS cycle=0 frame={frame+1} pending=0")
            if j-1 in probes:
                log.append(f"PUBLIC RETIRED frame={frame} slot={probes.index(j-1) % 7} mip=complete")
            if j in probes:
                slot, scene = probes.index(j) % 7, (board, stamp) if j < active else lobby
                log += [f"PUBLIC ACQUIRE frame={frame} slot={slot} edge={128 if slot else 256} survey={scene[0]} stamp={scene[1]}",
                        f"PUBLIC BOUNDS frame={frame} rows=1 batches=1 indices=3 casters=0 faces=3,0,0,0,0,0",
                        f"PUBLIC CUBE faces=6 mask=63 frame={frame} pending=False"]
        log += [f"PUBLIC BIND status=bound cubes=7/7 cycle=-1 pov=-1 survey={lobby[0]} stamp={lobby[1]} lobby=True",
                f"Ridge plant submissions indexed=0 direct={2*total} probes={len(probes)}"]
        return "\n".join(log) + "\n", board, stamp, rows

    def test_fresh_desk_ground_proof_follows_each_audience_switch(self):
        switches = {0, 17, 18, 87}  # Before submissions 1, 18, 19 and the first lobby pair 88.
        receipt = watch.live_desk_receipt(*self.fresh_desk(switches), fresh=True)
        self.assertEqual((receipt["pairs"], receipt["livePairs"], receipt["lobbyPairs"]), (117, 87, 30))
        self.assertEqual(receipt["publicSets"], ["1234ABCD", "ABCD1234"])
        for name, proofs in (("omitted", switches - {17}), ("omittedLobby", switches - {87}),
                             ("misplaced", switches - {18} | {19}), ("extra", switches | {20}),
                             ("extraInAudience", switches | {5})):
            with self.subTest(case=name), self.assertRaisesRegex(ValueError, "Missing or misplaced live event"):
                watch.live_desk_receipt(*self.fresh_desk(proofs), fresh=True)

    def test_dropped_poll_cannot_bridge_hitches(self):
        rows = self.frames.read_text().splitlines()
        self.frames.write_text("\n".join(row for row in rows if not row.startswith("1,11,")))
        with self.assertRaisesRegex(ValueError, "Missing or reordered poll"):
            watch.analyze(self.folder, 3, 59, rate=30, speed=10, frequency=1000)

    def test_no_camera(self):
        rows = self.frames.read_text().splitlines()
        self.frames.write_text(rows[0] + "\n" + "".join(
            ",".join(row.split(",")[:4] + ["0"] + row.split(",")[5:]) + "\n" for row in rows[1:]))
        with self.assertRaisesRegex(ValueError, "Offscreen camera missing"):
            watch.analyze(self.folder, 3, 59, rate=30, speed=10, frequency=1000)

    def test_missing_cycle(self):
        with self.assertRaisesRegex(ValueError, "Incomplete match lifecycle"):
            watch.analyze(self.folder, 4, 59, rate=30, speed=10, frequency=1000)


if __name__ == "__main__":
    unittest.main()
