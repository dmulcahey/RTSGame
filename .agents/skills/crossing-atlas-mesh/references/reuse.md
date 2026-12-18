# When to turn another method into a project skill

Start from a recurring decision or failure. If the project already has a useful tool, keep it and document how to call it. Prefer a short improvement to the existing instructions over another competing workflow.

1. Compare the best known working path with the candidate on the same real task. Use the original brief or reference, at least one difficult case, and the same acceptance standard. Record active effort, wall time, rework and resource costs separately where measurable. Do not infer savings from unrelated benchmarks.
2. Identify the measurable benefit. A reproducible quality gain that avoids a real rejected result can justify a method even when timing is inconclusive. Speed without fidelity, safe recovery and required evidence is inadequate.
3. Apply the method to a different asset or case. Separate invariant rules from the example-specific paths, measurements and thresholds. Introduce a known bad input and confirm the method catches it. A fresh reviewer should be able to repeat the work from the checked-in guide.
4. If it holds, version only the small stable core under `.agents/skills/` in this repository. Include a precise name, trigger and exclusions, scripts only for repeatable checks, a known-good example, negative control, and rollback. Keep credentials, raw conversations and private assets out. Check discovery from both repository root and a working subdirectory. Avoid duplicating an existing skill.
5. Record the evidence, owner and limits in the project register. Re-test on material tool, contract or reference changes. Update or retire instructions when a better supported method wins. A local skill provides no authority to upload, install third-party tools or waive project restrictions.
