---
name: crossing-atlas-edition
description: Audit a selected edition of The Crossing Atlas against the private manifest and staged reader. Use for reader maintenance or publication checks. Start game-asset evaluation with crossing-atlas-mesh.
---

# Maintain the reader edition

**Default to read-only.** Edition-only work can start here. For a game-asset lookup or visual judgment, [start with mesh intake](../crossing-atlas-mesh/SKILL.md#choose-the-task) and open the approved original. Keep selection, geometry acceptance and publication authority separate. A mesh edit alone leaves the selected illustration and reader intact.

The studio owns the private guide. The reader has a separate repository and audience. Preserve the original illustrations. [Ignore static people](../crossing-atlas-mesh/references/production-contract.md#decorative-people) in field measurements, required matches and mesh acceptance. Omit their entries from the active model comparison.

## Recheck existing selections

Establish the reader commit, edition, selected IDs, review holds and exact originals. Compare the requested change with the last published selection. Exclude failed alternatives and missing files even when IDs have gaps. Never collect an edition by directory glob. Reuse evidence only while selection, files, conversion inputs and reader output still match.

For a new or changed audit, first run the [read-only check](scripts/check_edition.py) on the original private edition, conversion receipt and staged reader. The coastal supplement uses this command from the private project root.

```sh
Crossing/Tools/python.sh -B .agents/skills/crossing-atlas-edition/scripts/check_edition.py \
  studio/factions/guide-r1/coast \
  design/review/ridge-foundry/atlas-coast-images.json sites/crossing-reader/dist
```

For the field supplement use `finish` and `atlas-images.json`. The read-only check verifies selected originals, conversions, captions and held IDs, then compares every staged `dist` path and file digest with the reviewed edition and checks the included chapters’ approvals. It does not run site JavaScript. Check filters and visual quality separately. For a read-only audit stop here. [Verify the final outgoing archive](#check-export-contents), hosting configuration and delivered bytes separately under the applicable authorization.

For the automated fixture checks, use the ordinary runner in an owned workspace. Set `run` to a fresh absolute output path. These checks require no private edition.

```sh
Crossing/Tools/check.sh targeted .agents/skills/crossing-atlas-edition/scripts/test_edition.py --out "$run"
```

## Check export contents

Compare the actual staged reader and outgoing archive against the approved public paths and digests. Inspect bytes and metadata, including nested files and unexpected links. Block originals, receipts, reusable conversions, source paths and extractable equivalents, including restricted assets cleared for game use. A selection pass covers only its named files. In isolation, prove a clean reader passes and that adding a renamed raw asset or private sidecar fails. Hold the export if coverage is missing. Keep this check separate from game packaging and publication permission.

## Recheck field measurements

If game dimensions or their sources changed, flag dependent captions. For a commissioned update, regenerate the affected measurements from the [compiled catalogue](../../../Crossing/Tools/Scale.md#fit-inputs-and-game-authority) using the private `studio/factions/guide-r1/scale/README.md` and [scheduled project commands](../../../Crossing/Tools/Scheduling.md). Run strict generation first with `ATLAS_FIELD_REFERENCE` unset. A changed socket, stale caption or changed pose source holds the affected page pending fresh evidence. Rebuild from the owning fit and regenerate captions. The opt-in reference comparison checks migration against previously verified poses only. A receipt with `priorFit` true and `currentGeometry` false preserves the current hold. Keep the historical reader and original measurements intact.

Check a tower height, a local gun offset and a shared entrance width independently. Verify that a stale projection and an altered caption each fail. Restore the exact source and recheck links, illustrations, excluded figures and offline layouts without publishing. A changed reader package needs the reader checks above. A separate game package needs [release verification](../crossing-release/SKILL.md).

## Authorized reader changes

Only for a commissioned update with exact approved inputs, preserve the original selection, site and receipts. Isolate and verify **both resolved outputs** under a separate root. Changing directory or `--cache` leaves both destinations unchanged. Follow [isolated reconstruction](references/reader-maintenance.md#reconstruct-an-authorized-supplement) before writing.

For an authorized release, [check the actual release files and reader](references/reader-maintenance.md#check-a-reader-release). Publication requires explicit authorization and approval of the changed content. Missing clearance stops publication even after a technical pass.
