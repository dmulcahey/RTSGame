---
name: crossing-coordinator
description: Reconcile The Crossing’s private request archive, decisions, owner handoffs, dependency-ordered burndown and next coordinator prompt. Use when auditing scope, consolidating parallel work or resuming the game after a handoff.
---

# Coordinate a Crossing checkpoint

Work from the private project root. A source-only checkout has no authoritative conversation, studio guide or complete work register. Check what is actually present. Never invent missing instructions or approvals.

For Atlas production, start with the [compact handoff](references/production.md) after project intake.

1. Read `design/DECISIONS.md`, `ORIGINAL-BRIEF.txt`, `design/interviews/README.md` and the relevant dated questions with their replies. Compare the latest live request with the archive. Mark withdrawn, superseded, proposed and accepted items separately. Pin the current revision and the requested stopping point.
2. Before assigning work, name the next playable result in `design/builder/field.md`. Check existing research, implementations and engine support. Give each writer disjoint paths at one source commit. Agree on public signatures before splitting shared files. Run editors, game tests, captures and measurements sequentially in the designated slot. Keep independent read-only review separate. Apply the project cadence while work is active. At a merge, inspect the actual files, conflicts and evidence, including ignored handoffs. Record what is still missing.
3. Use the [archive and register procedure](references/register.md) for a history audit or changed requirement. Record new issues without growing a consolidation task into a new production pass. Keep scene acceptance independent from passing source or release checks. Surface conflicts and material gaps.
4. Hand off only a verified claim. State the active game location, matching Git commit, recovery, open blockers, next decisive check, owner and scope limits. Give paths relative to the shared workspace and verify them. Include a paste-ready prompt when requested. Keep the private archive out of the reader and source publication.
