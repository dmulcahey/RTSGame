# Running work together on a development Mac

Start in the Git root with the [pinned tools](dependencies/README.md). The project uses uv and Homebrew Python. Isolate mutable projects, Editor libraries, caches and outputs. Inspect a workspace before the first import. Independent readers can share immutable inputs. Retain useful run outputs; track required game recordings and companions as [test inputs](../Tests/SCENARIOS.md#track-test-inputs).

## Choose the operation

Choose the [purpose](../README.md#project-checks) before queuing. Local builds and authorized installations use bounded checks and never launch or wait for official jobs. Full regression, long benchmarks, whole-match certification and sustained scale runs require an explicit official release commission and sealed inputs. Never queue these in the background for local delivery. The launcher reserves capacity only during the relevant phase. Preparation, verification of a previous receipt and report analysis can run separately.

Use the current commission to select bounded diagnosis, admission/backoff checks or measured optimization. Joined functional acceptance remains the prerequisite for commissioned game performance experiments, engine worker tuning and population ramps. Then address measured ordinary costs before scaling. Stop the affected work for regressions, repair and repeat invalidated checks.

| Work | Entry point |
| --- | --- |
| Lightweight checks | `check.sh targeted` with explicit bounded selectors |
| [Signed Stage](../../.agents/skills/crossing-release/SKILL.md#build-stage) | `build.sh --purpose local` in a sealed copy, including offscreen lifecycle and fresh Watch. The build holds the workspace lock and an exclusive [Stage lock](stage_guard.py) through the Editor build, signing and both smoke checks. Independent Stage readers share that same lock. A lock identity mismatch fails verification. |
| Managed compilation | `check.sh preflight` or `host.sh` |
| Short menu replay | A bounded opening replay holds one managed reservation and its build lock through preparation and plain `verify`. The launcher rechecks the digest, full host counters and pressure before playback. Other scenario runs keep their native reservation. |
| Headless simulation | `scenario.sh` or the native suite |
| Unity Editor | `editor.sh` in a disposable project |
| Functional player | `run-comparison.sh --watch --replay` or a [staged workload](Watch.md#live-cycles) shorter than 60 ticks without timing or GPU clock tracing |
| [Fresh menu capture](Watch.md#live-cycles) | The supervised `--fresh-menu --live-desk` check reserves the full GPU and a guarded player. Only independent CPU work may share the host. |
| Blender CPU | `KitTransfer/transfer.py` or `--mesh SLOT run` |
| Graphics-intensive replay | Add `--gpu` to the functional replay |
| Exclusive window | Other live Watch including the pinned desk, staged workloads from 60 ticks, live GPU clock traces, `--timing`, scorecard, `--crossing` or `--mesh SLOT measure` |

Lightweight tests share a host-wide ceiling of three slots per logical CPU across `light`, `managed` and `native`. A machine with 18 logical CPUs can admit at most 54 of these jobs in total. Each new start charges its expected CPU use against the latest reading until a fresh sample measures the load. The scheduler keeps each job’s memory reservation throughout its run. A calibrated profile can restrict the class further. Editor, player, Blender and GPU jobs retain their separate worker and resource limits.

Read the host ceiling and each class’s worker count, feasible maximum and configured limit from [the scheduler](../../benchmark/isolation.py). The figures are upper bounds. Competing reservations and measured contention can reduce actual concurrency.

```sh
Crossing/Tools/python.sh -B - <<'PYTHON'
import sys
sys.path.insert(0, 'benchmark')
import isolation
profile = isolation.load_profile()
host = profile['hardware']
print('Host test slots', isolation.host_slot_ceiling(host))
for kind in isolation.COST:
    row = profile['resources'].get(kind, {})
    workers = row.get('workers', isolation.WORKERS.get(kind, 1))
    ceiling = isolation.capacity(host, isolation._cost(kind, workers))
    print(kind, workers, ceiling, isolation.resource_limit(kind, host, row))
PYTHON
```

Measurements are exclusive. The functional limits apply individually. Combined work also has to fit the machine's CPU, memory and graphics budgets. Supported operations share one user queue across checkouts and disposable homes. Older launchers retain their exclusive lock. A waiting measurement drains earlier work, admits no later work and checks for other engines. Unrelated applications can still affect the host. Do not stop them. Reserve idle windows for measurements.

Leave Epic Games Launcher open for functional checks. The scheduler accepts the launcher and EpicWebHelper under a verified functional reservation. Unrelated engine processes such as UnrealEditor still block engine checks. Measurements and calibration still reject both Epic processes. The Atlas routing test runs as a lightweight fixture with a private queue and simulated process and idle readings. The scorecard uses the real measurement queue.

Batch and pipeline runs check for remaining Editor processes before releasing the slot, including after a failed command. On functional Editor exit or Watch startup the launcher briefly rechecks Unity helpers. A persistent blocker fails the check. Measurements and calibration retain their isolation checks.

The scheduler samples CPU activity, free memory, compression, swap growth, disk activity and GPU load on demand. A busy host or a sustained decline in completed work reduces new admissions while active jobs finish. It restores capacity after recovery. Missing GPU telemetry limits sharing. Keep the Editor licence and offline package cache available.

Use the normal worker profile for [diagnostic builds](Watch.md#build-the-diagnostic-player). For a commissioned worker trial, `Crossing/Tools/editor.sh diagnostics 6` requests six Editor job workers for that build only. A trial requires a fresh admission and charges the requested CPUs against the shared budget. Verify `workers` and `editor_workers_active` in the `MERIDIAN_JOB` receipt. Compare equivalent load, shader variants compiled and reused, queue time, execution and other jobs delayed through the first useful view. Editor worker count alone cannot establish compiler concurrency or a speedup. Keep measurements isolated.

### Player memory safety

Launch the bundle executable directly through `isolation.process` or `isolation.command` in the current tools. For a game process on the 48 GiB host the stop is exactly 16,000,000,000 bytes for either Darwin footprint or resident size. The scheduler rounds each player or GPU reservation up to 15,259 MiB. Live AI, menus, Watch, signed games, previews and isolated measurements use the same whole-process ceiling. Supervised runs require at least three times that ceiling in physical RAM. At admission and again before launch, current host use plus the full player reservation may occupy up to 85% of physical RAM, rounded down to whole MiB. On a 48 GiB Mac, host use can reach 26,520 MiB before launch. The separate 75% limit on combined scheduler reservations still applies. On a smaller host ordinary players retain the quarter-RAM limit. Separate non-game probes can request less. Check before launch and sample every 100 ms. Stop on elevated pressure, available memory at 12% or below, or failed monitoring. Leave user sessions alone.

Keep the `MERIDIAN_PLAYER_MEMORY` stderr receipt with the job. Its `high_water` rows give elapsed seconds, footprint bytes and resident bytes at first sample and new sixteenths of the limit. These are sampled readings. A single graphics submission can exceed them before the next check. Before increasing world scale, bound work per view, simultaneous submissions and the lifetime of every resource through completion. Check the first frame, transitions and cancellation with CPU controls, including an oversized request that must fail before submission. The live monitor is a second line of defense. After a memory stop, preserve the failure and investigate with CPU-only controls before retrying. Never bypass the stop with a historical launcher.

Use a launcher authorized to read the process tree and host counters. From the Git root, `Crossing/Tools/python.sh benchmark/isolation.py preflight native` checks that access without reserving a slot. A light or managed check can run alone with partial telemetry. Concurrent work requires full counters. If a sandbox hides swap or pressure, the scheduler reports `incomplete host counters` and releases the request. Check `pressure.unavailable` and retry from an authorized launcher. A reported `memory pressure` pause means the scheduler observed a low-memory condition.

The scheduler compares scenario completion rates only when each command and its arguments occur the same number of times, regardless of completion order. A long match following short replay queries can change the rate on a healthy Mac. The scheduler stores a digest per command. Functional checks identify their provider independently of submission order. Anonymous completions contribute to throughput but cannot establish comparable work for a slowdown decision. Use the sealed batch receipt to check input bytes and results. Pressure limits and exclusive measurements apply to every mix.

Within a functional class the first eligible project has priority. A preflight blocked by its own queued or active Editor leaves workers available to independent projects. Its budget stays reserved and its original place takes effect as soon as the project is available. Keep a single project’s import, preflight and tests in dependency order. Prefer the existing launchers, which stage those operations automatically.

## Run and diagnose

Use `--wait SECONDS` on a `check.sh` profile, `check.sh preflight` or `scenario.sh batch` to set the limit for **each queue request**. For example, `Tools/check.sh targeted BOARD_LIBRARY --wait 2700` from `Crossing` allows up to 45 minutes per request when a measurement is ahead. Choose 0 for immediate admission or failure. The maximum is 86400 seconds. The default is 600 seconds for functional work and 1800 for measurements.

The limit covers build preparation, preflight targets, dispatched checks and suite cases, including build verification with `--no-build`. Profiles and batches use `--timeout` for each command. A command that launches its own work still has that outer wall limit. The complete scorecard requires explicit official purpose before its measurement wait starts. Documented scenario examples keep their own queue settings.

Use the engine launchers without an enclosing job. The build orchestrator, checks and two-master transfers already split their work by phase. For a custom single operation specify the resource, canonical project and bounded waits. A nested launcher can reuse the same class or a genuine measurement reservation. It cannot upgrade a functional reservation. Leave the scheduler's ownership and worker environment variables alone.

```sh
Crossing/Tools/python.sh benchmark/isolation.py --resource light --project "$PWD" --wait 120 --timeout 60 \
  "$PWD/Crossing/Tools/python.sh" "$PWD/Crossing/Tools/scale.py" check --json
benchmark/run-comparison.sh --calibrate --help
```

When another reservation temporarily prevents the workspace from growing, eligible functional jobs wait without holding the scheduler lock. The blocked interval counts toward the same queue deadline. `workspace.py create` also accepts `--wait SECONDS` for its own storage request, with the same 600 second default. It waits outside the registry lock for verified live reservations and reports `storage_wait_s` in its receipt. A zero wait reports the conflict immediately. An unverified owner, a critical free-space shortfall or a conflict that would persist after the other reservation ends requires intervention.

The [dispatcher](checks.py) runs selected checks from `ADMISSION` first. These cover compilation, schema, capacity, scratch storage and ownership. Both phases share the frozen Checks build. The default scorecard worker is verified again before measurement. Inspect `summary.json` and the failing job log before retrying. A partial batch may include a receipt without a completion seal.

If a managed suite needs to run and you omitted `ROSTER_SCHEMA`, the dispatcher verifies the match schema once before starting the batch. This prerequisite shares the managed preparation slot and adds no suite result. On failure, read `blocker` in `summary.json`. Select `ROSTER_SCHEMA` explicitly for its own log and result.

For managed suites, `--reuse` reevaluates the SDK build inputs even in the same sealed workspace. An unchanged build can reuse results without recompiling. Changed compiler settings or runtime outputs require fresh suite results. A rejected build configuration blocks reuse.

On ordinary failure block dependents, stop new submissions for that run and drain safe work already running. On unsafe conditions or monitor loss halt unsafe work immediately. Keep leases until the final reader exits. Reconcile due cases, results, cancellations and cleanup before retrying invalidated or unfinished work. For a partial profile read `blocker` and `missing` in the private `summary.json`. Check `dispatch.log` for the worker traceback when available.

Each outer reservation prints one `MERIDIAN_JOB` JSON record on stderr. Keep it with the run log. `queue_s` is admission time, `run_s` is execution time, and `per_min` counts that workload's recent successful completions. The record also identifies the limit, thread budget, pressure observation and result. A queue expiry reports the last blocking reason. The process-group timeout starts after admission. Retry a failed stage in its own fresh output directory. A cancelled or dead owner releases capacity. Never delete a live lock or another job's files.

### Account for the whole run

Run independent checks within and across selected suites. Share one frozen build across compatible cases. Keep stateful connections, rematches and replays ordered. Reserve room for short compiles and avoid memory-intensive preparation during Editor imports. Preserve measurement isolation. Reuse evidence only with matched source, dependencies, toolchain, configuration, workload, audience and verification method.

For eligible functional gameplay aim for at least 8× (240 ticks per wall second) while preserving every 30 Hz step, decision and observation. Verify histories, seat reports and failure detection against 1× controls. Keep real clocks for networking deadlines, races, pacing, input, audiovisual, thermal and performance claims. Freeze due cases before dispatch. Report unique cases achieving the rate over eligible and over all due, with exclusions, failures, misses and verified reuse separate. Count no retry or partition twice. Claim most only above half of all due gameplay cases.

Measure elapsed time from the request to usable improvement and to independently verified correct outcome. Include preparation, waits, rework, approvals and delivery. Count overlapping intervals once. Record eligible caches and actual reuse separately for warm, cold and mixed runs. Preserve user caches. Report preflight, signature, signed checks and any authorized installation through parity separately.

Aim for decisive preflight within two minutes on ready inputs. From a sealed candidate aim for a checked signed local copy within 10 minutes warm or 20 cold. For commissioned incremental qualification with reusable evidence aim for 30 minutes warm or 60 cold. Report the actual total and any misses. A timing miss waives no check, vetoes no otherwise correct result and never triggers official work.

Read `timing.elapsed_s` in `summary.json` for time from dispatcher entry through dispatch completion. It includes preparation, handoffs and dispatch. Shell startup, final reporting and cleanup are outside that interval. `timing.inventory` and `timing.admission` distinguish managed discovery and the frozen runtime check. `timing.leases` includes these reservations and any recorded child jobs for self-scheduled providers. Top-level `queue_s` and `run_s` still sum timed selectors alone. Reused results add no new execution. Check `unobserved` and `unplaced` for missing evidence.

For a longer run, keep each stage's complete stderr. Include preflight, checks, host builds, history verification, Editor and packaging as applicable. Supply one unique name per log. The timeline requires the same recorded boot identity for every reservation. Logs with unavailable or older missing boot identity still support individual job durations. Include the separate diagnostic build and scenario example logs when they own reservations. This example reads private evidence without running jobs or installing a profile.

```sh
benchmark/run-comparison.sh --calibrate --timeline preflight="$run/preflight.log" checks="$run/check.log" host="$run/host.log"
```

Use `span_s` for the interval from the earliest inferred queue entry to the last observed completion. `queue_wall_s` and `run_wall_s` each count concurrent time once. Subtract `overlap_s` from their sum for `occupied_s`. Queue placement immediately before execution is an estimate. `unobserved_s` can include useful work. Retain a separate start-to-finish clock for setup, retries and cleanup. Check failures and missing stages before comparing results. An empty log, malformed receipt or repeated interval fails the report.

When present, `blocked_s` in a raw reservation attributes deliberate pauses to the last observed refusal. Other admission costs include locks and sensor reads. On macOS the first eligible functional waiter can wake early when a same-class slot opens. It rechecks pressure, capacity and queue order under the original deadline.

A `project in use` pause can mean either an active reservation or an earlier queued request. The scheduler checks both before pressure. For those pauses and `earlier request for this class`, `reservation_s` breaks down the same seconds by the first matching reservation. Each entry records its state, resource class and relationship to the requesting project (`same`, `ancestor`, `descendant`, or `class` for class order). The suffix describes the requesting job’s pressure check from the same sample. For example, `queued light ancestor / memory pressure` means an earlier light request covered the parent tree while memory pressure would also have blocked this job. The peer’s reason can differ. Count these seconds once in `blocked_s`. Older receipts may lack this detail.

Scope each job to the project it uses. A checkout-wide reservation also covers nested capture directories. Independent private scratch operations can use their own directories when they have no shared mutable inputs or outputs.

## Compare a complete runner

Keep the comparison and profile calibration below for commissioned tuning. Scoped admission checks can verify the calculations without installing a profile. Reading existing receipts for diagnosis requires no trial.

[Scenario batches](../Tests/SCENARIOS.md#run-a-verified-batch), [check profiles](../README.md#project-checks), multi-target preflight, [Watch](Watch.md) and [Atlas](Atlas/README.md) submit independent work in separate processes. Use `--jobs 1` for a serial control. The dispatcher caps submissions at the same host ceiling, with lower limits for the selected classes, available resources and inherited job count. Each child still needs admission and its own mutable state. Run one command from a fresh shell, outside any existing reservation.

Choose [workspace retention](dependencies/README.md#use-a-disposable-workspace) before submitting work. Save required evidence outside the copy. Use the disposable default for one workload. Request `--retention held` only when a named later command needs the same workspace. Release it after the final consumer finishes.

Reviewed batch runners inherit the dispatcher's `CROSSING_MAX_JOBS` limit. Documentation never supplies executable code. A child can request fewer submissions. Inherited functional and measurement reservations run one operation at a time. Calibration windows still admit each child separately. Multiple `workspace.py verify` readers can inspect the same sealed copy while writers, Editor sessions and cleanup retain exclusive access.

For a controlled comparison use the existing calibration entry point. Give it absolute paths, a fresh report directory under `/private/tmp` and the runner's ordinary arguments after `--exercise`. The example uses two small managed suites. Use a prepared project, retain the same executable and alternate the order for a repeat.

```sh
run=$(mktemp -d /private/tmp/crossing-window.XXXXXXXX)
benchmark/run-comparison.sh --calibrate --wait 900 --timeout 600 --out "$run/one" \
  --exercise scenario batch --jobs 1 --out "$run/serial" BOARD_LIBRARY ROSTER_SCHEMA
benchmark/run-comparison.sh --calibrate --wait 900 --timeout 600 --out "$run/together" \
  --exercise scenario batch --compare "$run/serial/receipt.json" --out "$run/parallel" BOARD_LIBRARY ROSTER_SCHEMA
```

The window excludes outside jobs. Its own functional jobs retain class, project and pressure checks. Timing steps within the window wait for all siblings. The alternatives to `scenario` are `check`, `watch` and `atlas`. For example, use `check preflight --target checks --target diagnostics --output "$run/assemblies"` to compile into independent target folders. Each compiler gets a private SDK home and a processor budget. A project import still waits for those compilers.

Each report contains `observation.json` and the two process logs. Compare the exact requested inventories, assertions, simulation fingerprints or frames with the runner's normal verifier before reporting speed. Include setup and retries, separate the outer queue wait from workload wall time and inspect host pressure and wakeup delay. A successful observation never installs a hardware profile. Preserve interrupted evidence and use fresh paths for the retry.

## Calibrate this machine

Use a clean working copy with the same code and tools as the trial workspaces. Use a quiet period. Run one class at a time. The packaged [workload adapter](calibration_workload.py) looks under a fresh, private `CROSSING_TRIAL_ROOT` directly or indirectly under `/private/tmp`. The report directory is a separate new path. The driver accepts only trusted local Python adapters and executes their code.

```sh
export CROSSING_TRIAL_ROOT="$(mktemp -d /private/tmp/crossing-trials.XXXXXXXX)"
report="$CROSSING_TRIAL_ROOT/light"
adapter="$PWD/Crossing/Tools/calibration_workload.py"
benchmark/run-comparison.sh --calibrate --adapter "$adapter" --resource light \
  --levels 1,2,4 --jobs 8 --repeats 3 --workers 1 --wait 600 --timeout 120 --out "$report"
```

| Workload | Other inputs under the private root |
| --- | --- |
| `light` | None. Check the catalogue and all projected measurements. |
| `native` | A matching `command.rcm` and the contents of the compiled Checks output directory, including `checks/Checks.dll`, runtime dependencies and configuration. |
| `managed` | A matching `command.rcm` and a project per simultaneous build. Each run compiles Checks and verifies the recording. |
| `blender` | A project per job with both Heavy and Cutwater masters. The test splits a seam and checks restoration. |
| `editor` | Each project needs the Watch inspection overlay and a first successful diagnostics build to warm imports. Each trial builds again and compares managed player assemblies. |
| `player`, `gpu` | A working diagnostic player per job, its staged overlays and a [recording and sequence](Watch.md#compare-a-sequence-of-settled-stops) named after the class, for example `player.rcm` and `player.json`. Compare all decoded frame hashes and authority. |

Use the default worker setting for light, managed and headless work. For the Editor, player, GPU and Blender, pass an explicit engine thread count with `--workers` and use the same budget in serial and concurrent runs.

For project workloads make [sealed projects](workspace.py) named `p0`, `p1` and so on through the highest requested level minus one. Use the same source, settings, seed and workload for every index. Keep each dedicated Editor project and its writable files separate. Run a serial warm-up before recording warm-build data. Confirm actual worker counts in the engine logs. Keep setup and retries in the end-to-end cost.

Each measured batch is exclusive. Only one calibration request at a time can stop new functional jobs from starting. Other calibration requests wait in arrival order outside that queue. Between batches, functional jobs can continue during a short grace period and while the original owners finish, up to half the trial's wait budget. Later arrivals cannot extend this deadline. Active jobs always finish. For elapsed cost include the full `lease_queue_s` in each run, including this wait.

Long builds can share the Mac with unrelated functional work. An inherited job must match a live registry entry, its process tree, project and ticket. File contents alone never authorize a job. Functional work shares a lock and timing operations claim exclusive access. A waiting measurement drains earlier work before newer jobs enter.

Start `--levels` at one and increase. During calibration, `--jobs` sets the number of jobs per repeat and must be at least the highest requested level. The driver rejects a level above the shared host ceiling or the simultaneous capacity calculated from this host’s CPU equivalents, memory and GPU reservations at the requested worker count. Live pressure, headroom and exclusivity checks still apply to each admission. Each repeat uses equal work, distinct roots, the same thread budget and independent outputs. The driver checks semantic output equality, actual overlap, timing scatter, failure and timeout rates, memory and swap growth, CPU, disk and GPU activity and a wakeup latency proxy. Read the full `report.json`, including stops and failed levels. A local improvement applies only to the tested hardware and workload.

Review a qualified candidate first. Run the second command only when authorized to change the scheduler profile. These commands reject missing, changed or insufficient evidence. Promotion merges one class into the private host profile. An unsuccessful trial leaves the active profile unchanged.

```sh
benchmark/run-comparison.sh --calibrate --adapter "$adapter" --review "$report"
benchmark/run-comparison.sh --calibrate --adapter "$adapter" --promote "$report"
```

The queue and profile live under the per-user system temporary directory. Keep accepted receipts separately. Let all current jobs and calibration windows finish before switching to an incompatible scheduler. With an absent, invalid or hardware-mismatched profile, tests use adaptive admission and engines use their default limits. To restore those defaults intentionally, run the following when no other calibration is being installed. It leaves live owners, other workspaces, recordings and the installed app alone.

```sh
Crossing/Tools/python.sh -B - <<'PY'
import sys
sys.path.insert(0, 'benchmark')
import isolation
isolation.install_profile(dict(version=1, hardware=isolation.hardware(), resources={}))
PY
```
