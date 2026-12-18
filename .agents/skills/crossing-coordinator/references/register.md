# Update the private register

* Locate the current conversation by its project and thread identity. Read visible user and assistant entries including progress updates, corrections and steering. For a time window include entire intersecting turns, including the boundary turn. Use turn pagination **and** item pagination. Preserve in-turn order, deduplicate by source identity, check the first and last visible messages and verify missing pages. Count attachments and keep the user text distinct from supplied document instructions. Exclude tool activity, private instructions and unrelated threads.
* Reconcile `design/interviews/conversation.md` by exact speaker and body bytes including line endings. Compare the overlap before appending. Record gaps instead of approximating. Keep separate question, answer and approval files linked from the interview index. Audit message digests separately from work claims. Keep earlier verified windows immutable. When adding a new window, record its UTC bounds, coverage, omissions and independent evidence.
* Map each new user entry once in `design/review/ridge-rts/coverage.md`. Map it to all affected check IDs. Review later overrides against earlier scope. Keep older commitments alive until replaced explicitly. Use the existing tables and scripts. No other document owns the counts.
* The private `burndown.html` in that directory contains checks, stages, notes and dependency groups. Keep numbers stable. Update notes from primary evidence, give each new check exactly one group, keep prerequisites earlier than dependents and append a stage without rewriting history. A note marks partial progress. Only verified work earns a completed check. A successful transfer leaves visual approval open. Preserve deferred work.

Run at the private project root after editing the register.

```sh
python3 -B design/review/ridge-rts/acceptance.py
python3 -B design/review/ridge-rts/audit.py
python3 -B design/review/ridge-frontier/mesh-index.py
```

The first and third commands regenerate private documents. During integration supply `--source-dir` and the isolated checkout to the mesh index if the main workspace still has older game code. Check the selected version of `controls.py` against the authoritative setting export before updating the player guide. Inspect the real generated page and links at phone and desktop widths. Review stale handwritten headings and introductory counts too. An offline index check cannot certify evidence quality.

For a read-only audit, use `audit.py` alone and inspect the generated content. Check that a missing or duplicate request would fail by exercising a deliberately incomplete **isolated copy**. Never edit the actual archive to simulate a fault. Preserve failed evidence, rerun the intact register and report its counts, limits and next action.
