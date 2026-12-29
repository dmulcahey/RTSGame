# Certify a detector or add a game system

Use the [scorecard workflow](discovery.md) on a fresh worker. Check the affected detector with a legal case and an injected fault. Treat a detector certificate as specific to a build, scenario, target and tested constraints. Keep the [complete diagnostics matrix](cases.md#run-the-verification-suite) for explicitly commissioned official release work.

## Decide whether a check passed

1. Require a quiet matched opening and a legal wait. In the wait, confirm the independently observed denied interval for the specific job. A busy queue cannot establish denial.
2. Check the real symptom first. Then compare the receipt, including trigger, entity, job, seat, node, phase or exception site as appropriate. Missing exercise, a different target and a preexisting alert must fail. Any extra alert invalidates the single-fault demonstration. A controlled exit and a thrown exception test different paths.
3. Inspect the boundary case. For a delayed signal end just before eligibility. For an immediate fault stop before injection. For the opening obstruction check the unaffected bank. A loop alert is advisory and occurs before the next step.
4. Inspect each negative check. The grader withholds observations, substitutes an unrelated signal, changes individual target fields and moves the reported alert before the trigger. These are grading tests on copies. They do not alter the game or substitute for a live fault.
5. Confirm detection latency and replay. Use ticks for game checks. The first powered sample is one tick after staging, so the stall is due after `rate + 1` ticks. The fourth refusal is due after `3 × thinkTicks`. Verify those inputs in case.json. Require fresh evidence if an older case lacks them. Use seconds since last observed progress for watchdog cases, allowing polling uncertainty. A freeze must reach the recorded timeout on both runs. A process exit can be observed in the same poll as its last tick. A repeated miss fails. A case may reproduce even when a detector fails certification.
6. Report the case directory, build fingerprint, outcome, target, latency, replay and remaining blind spots. Stop at the first failed gate and preserve the evidence.

The overall pass also requires `discoveryPassed`. Review the [discovery proof](trends.md) separately. It distinguishes live bounded worker faults from counterfactual data checks. The automated scorecard covers its listed fixtures only. Other opening failures, carrier advisories, event loss, timing, memory and system coverage have separate checks or remain exploratory. A carrier fixture or synthetic timing sample alone cannot prove every natural incident. No score establishes absence of defects, leak freedom or human balance.

## Extend coverage

- Check existing Core, Unity, host and test signals. In `Crossing/Diagnostics/registry.json` record the system, signal, unit, exercise scenario, detector and regression. Leave missing capabilities explicit. Verify first occurrence and event counts against independent evidence.
- Add a passive observation at the authoritative source. Keep it out of bot inputs, release builds and the gameplay digest. Give each distinct condition a stable code and preserve simultaneous findings. Group across runs by meaningful context rather than transient actor IDs.
- Add a bounded fixture in `Injection.cs`. Record its actual target separately. Keep receipt data out of the detector. Update the expected conditions and target fields in `scorecard.py`, including independent eligibility evidence, boundary checks, latency and limitations. Require a matched healthy run, legal edge, intentional failure, suppression, incorrect target, unrelated symptom and exact replay.
- Add a regression that fails on the old code and passes with the fix and a nearby valid case. [Plan and run the Diagnostics and Watch checks](../../../../Crossing/Diagnostics/README.md#independent-controls) together outside timing runs. Check a bounded ordinary case separately. Verify equal-tick parity and no injected cases in the natural batch. Keep checks without complete proof advisory.
