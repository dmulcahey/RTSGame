# Reader maintenance

## Reconstruct an authorized supplement

Start with the [read-only selection check](../SKILL.md#recheck-existing-selections). Use the private project’s reviewed plate and assembly tools. To inspect metadata and coverage without conversion, run `Crossing/Tools/python.sh -B design/review/ridge-foundry/reader.py --review` from the private root. Add `--coast` for coastal metadata. Verify the pinned reader history, selection hashes and remaining site capacity. Metadata review alone cannot verify the image bytes.

For the recorded editions, the field writer starts with 253 older images and adds 281. The coastal writer starts with those 534 and adds 64. A 598-file art inventory contains later coastal files and fails the field writer even with the pinned commit available. Use the exact base and inventory for the requested supplement. Check counts against its approved inputs.

Under a separate private root reproduce the original layout with the copied `design/review/ridge-foundry/reader.py`, conversion receipts, `studio/factions/guide/manifest.json`, required `studio/factions/guide-r1` inputs and a dedicated `sites/crossing-reader` checkout with pinned history. Start at the pinned base or supply its exact art inventory. Leave the original checkout untouched. Confirm the reviewed encoder is available. Use the approved PNG originals and a private conversion cache outside the site, matched to the encoder and settings.

Keep `isolated` and `private_cache` absolute. Set `approved_sha256` from the reviewed selection. **Before writing**, verify the copied script and both actual resolved output locations stay under the isolated root, free of links to the originals. The writer derives `sites/crossing-reader/dist` from the script location and replaces `atlas-images.json` or `atlas-coast-images.json` beside the script. Neither the working directory nor `--cache` redirects those writes.

From the private project root use the following for the commissioned field supplement. For a coastal update append `--coast` to the same command with its own approved digest and matching inputs. Run only the requested edition.

```sh
Crossing/Tools/python.sh -B "${isolated:?}/design/review/ridge-foundry/reader.py" \
  --selection "${approved_sha256:?}" --cache "${private_cache:?}"
```

Recheck the copied selection, new conversion receipt and isolated reader together. Inspect media for private metadata and unexpected files. After interruption inspect both outputs before any retry. Keep the approved originals and receipts intact.

## Check a reader release

- Check [actual export contents](../SKILL.md#check-export-contents) and the prior edition diff. Verify retained art against an independent base list, count all site images and check capacity. Validate each selected supplement with its [conversion receipt](../SKILL.md#recheck-existing-selections). In an isolated test copy verify a held ID and an altered image each fail.
- Keep only reader-facing imagery and story. Exclude decision notes, discussion names, prompts, logs, approval credits, source paths and task labels. Inspect copy in context. Preserve the speaker before each spoken line.
- Check keyboard navigation, full images, reader text, narrow and wide layouts, links and filters. Exercise a known older plate that depends on `collectionIds` and a new plate. Verify private metadata is absent. A technical match never accepts a different drawing or grants publication authority.
- Publish only with explicit authorization and approved content to the established reader destination. Verify the live commit or deployment receipt, retained and new media, metadata, navigation and image loading. Inspect uncertain outcomes before retrying. Record the verified publication identity privately and retire only owned temporary copies after verification.
