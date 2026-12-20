---
name: crossing-atlas-edition
description: Check an explicitly selected The Crossing Atlas edition against the private review manifest, the separate reader site and publication evidence. Use for Atlas reader updates or audits, not game model creation.
---

# Maintain the reader edition

Use this for an edition decision, reader maintenance or publication check. For an ordinary plate lookup start with [mesh discovery](../crossing-atlas-mesh/SKILL.md) and open the approved original. Reuse the existing selection evidence while selection, files, conversion inputs and reader output remain unchanged. A mesh edit alone requires no edition rebuild. If game dimensions or their measurement sources change, [regenerate the affected measurements](#recheck-field-measurements) and any dependent captions.

Apply the [decorative people exclusion](../crossing-atlas-mesh/references/production-contract.md#decorative-people). Keep the original illustrations intact. Ignore static human figures in field measurements, required matches and mesh acceptance. Omit their entries from the active model comparison.

For a new or changed selection audit run the [read-only selection check](#recheck-existing-selections) first. It needs the original private edition, conversion receipt and staged reader. A match verifies the local selection and bytes. Recover a missing input or reconcile a held or changed ID against the reviewed manifest before proceeding. Keep publication and current geometry approval independent.

The studio owns the private guide. The reader has its own repository and audience. A model revision by itself does not change the selected illustration.

1. Establish the existing reader commit, edition, selected IDs, review holds, and exact original artwork. Compare the requested change to the last published selection. Keep a failed alternative or missing file out even if the ID sequence has gaps. Never collect an edition by directory glob.
2. Use the project’s reviewed plate and assembly tools. The private `design/review/ridge-foundry/reader.py` supports the recorded field and coast editions. Check the pinned base, selection hashes and capacity. From the private root, `Crossing/Tools/python.sh -B design/review/ridge-foundry/reader.py --review` checks field metadata. Add `--coast` for coastal metadata. **Before running the writer**, isolate both destinations. It writes `sites/crossing-reader/dist` and replaces `atlas-images.json` or `atlas-coast-images.json` beside the script. Both paths follow the resolved script location. Changing directory or `--cache` leaves them unchanged. Preserve the approved bytes and original receipts. For a commissioned update reproduce the layout under a separate root with the private script and receipts, `studio/factions/guide/manifest.json`, required `studio/factions/guide-r1` inputs and reader checkout with pinned history. Start the isolated reader at the pinned base for that supplement or supply its exact art inventory. The current 598-file reader includes 64 later coastal files, so the field writer refuses it even with the base commit available. Leave the original reader untouched. Verify both resolved destinations stay inside that root. Run the copied writer there with `--selection "$approved_sha256" --cache "$private_cache"` and `--coast` for the coastal edition. Supply the reviewed selection digest. Keep the cache outside the site. Check the resulting media for private metadata and unexpected files.
3. Only reader-facing imagery and story belong in the public output. Exclude decision notes, personal names from discussions, prompts, logs, credits of approval, source paths and task labels. Inspect copy in context. When dialogue is present preserve the speaker before each spoken line. Inspect keyboard navigation, full image, reader text, narrow and wide layouts, filters and links. Review the actual release file list and prior edition diff.
4. Validate the selection, the conversion receipt and the staged reader together. Use a separately established base list for older plates and verify site-wide counts. Test that a held ID or altered image fails. A technical match never accepts a different drawing or grants publication authority.
5. Publish only when already authorized and the changed content is approved. Use the established reader destination. Verify the live commit or deployment receipt, retained and new media, metadata, navigation and image loading. If the result is uncertain, inspect before retrying. Keep the verified publication identity and retire owned temporary copies after verification. Record the outcome privately.

## Recheck field measurements

Use the [compiled catalogue](../../../Crossing/Tools/Scale.md#fit-inputs-and-game-authority) and the private `studio/factions/guide-r1/scale/README.md` from the project root. Use the [scheduled project commands](../../../Crossing/Tools/Scheduling.md) in the private source checkout. Run strict generation first with `ATLAS_FIELD_REFERENCE` unset. A changed socket, stale caption or changed pose source holds the affected page until new evidence is available. Rebuild from the owning fit and regenerate captions instead of editing generated text. The opt-in reference comparison in that guide checks migration against previously verified poses only. A receipt with `priorFit` true and `currentGeometry` false preserves the current hold. Keep the historical reader and original measurements intact.

Check a tower height, a local gun offset and a shared entrance width independently. Verify that a stale projection and an altered caption each fail. Restore the exact source and recheck links, illustrations, excluded figures and the offline layouts without publishing. A new package still needs [release verification](../crossing-release/SKILL.md).

## Recheck existing selections

From the private project root, use the tool below for a field or coastal supplement in the current reader layout. It reads files and never executes site JavaScript or writes the reader.

```sh
Crossing/Tools/python.sh -B .agents/skills/crossing-atlas-edition/scripts/check_edition.py \
  studio/factions/guide-r1/coast \
  design/review/ridge-foundry/atlas-coast-images.json sites/crossing-reader/dist
```

For the field supplement use `finish` and `atlas-images.json`. The historical 64 and 281 rows refer to those two supplements. Other approved art is checked separately. A pass can miss an empty `collectionIds` topic map. Exercise filters separately in the staged reader, including earlier plates that depend on that map. Check visual quality, live hosting, private metadata and unlisted editions separately.
