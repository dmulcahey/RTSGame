# Rendering studies

## Ridge source variants

These are historical controls for the [geometry studies](../../KitTransfer/README.md#in-progress-designs). Each applies to [the scale revision](https://github.com/dmulcahey/RTSGame/commit/f208e05bb1d127199274bbb6d5c6aee8e33949fc). Apply one at a time to that revision in a disposable source copy. For current river work start with [ValleyRiver](../../../Assets/Valley/Resources/Valley/ValleyRiver.shader), which already includes the steep-face refraction correction.

| Patch | Change |
|---|---|
| [Shroud edge](shroud-edge.patch) | Accumulate the public cloud and depth-clipped memory separately at the visibility boundary. |
| [Hall glazing](hall-glazing.patch) | Composite the current owner's Hall panes over the veil. The two client files and two shaders form one prototype. Visibility and GPU cost still need review. |
| [River refraction](river-refraction.patch) | Use the submerged face angle when estimating the light path near a steep bank. Preserve the current water event capacity and depth sampling. |

The Hall and edge studies both change the final shroud composite. Use separate copies to compare them. Start at the current trusted checkout root and save the absolute patch path before entering the disposable copy. The scale revision lacks all three Ridge patches.

```sh
set -euo pipefail
study="$PWD/Crossing/Tools/Atlas/studies/shroud-edge.patch"
trial="$(mktemp -d /private/tmp/CrossingStudy.XXXXXXXX)"
git archive f208e05bb1d127199274bbb6d5c6aee8e33949fc Crossing benchmark | tar -xf - -C "$trial"
cd "$trial"
git apply --check "$study"
git apply "$study"
```

## Coastal inspection fixture

The [patch](coastal-trial.patch) preserves the CU-N01 landing, CU-N11 ferry, FS-N02 Beachcomb and FS-N10 Patrol trial together with their staged geometry sources, native meshes, shared shaders and QA driver. It includes camera, input, visibility and scenario overrides. Keep it out of the normal player, release builds and performance comparisons.

Start at the current checkout root on macOS. Replay the historical trial on its [original source snapshot](https://github.com/dmulcahey/RTSGame/commit/4e0565f7e19a8a7bb7211f4c822e1f20ffce53d0) in a new disposable folder. The patch includes entire native assets and assumes their earlier versions. For the current playable models use the ordinary build without applying the fixture.

```sh
set -euo pipefail
trial=$(mktemp -d /private/tmp/CrossingStudy.XXXXXXXX)
git archive 4e0565f7e19a8a7bb7211f4c822e1f20ffce53d0 Crossing benchmark | tar -xf - -C "$trial"
cd "$trial"
fixture=Crossing/Tools/Atlas/studies/coastal-trial.patch
git apply --check --whitespace=nowarn "$fixture"
git apply --whitespace=nowarn "$fixture"
Crossing/Tools/pointer.sh
Crossing/Tools/editor.sh build
```

The patch already includes the inspection overlays. Do not stage them twice. In this copy the evaluated geometry is under `Assets/Valley` and transfer steps are under `Assets/Editor`. The staged Watch constructor coexists with the simulation probes. The project’s original KitTransfer masters remain untouched. Keep Unity's serialized bytes intact, including whitespace in empty fields.

Use the [inspection procedure](../inspection/README.md) for capture requirements. A successful build establishes that the fixture can be reconstructed. Reuse in the game requires separate changes to the shared masters, a clean player without the driver, and [assembled review](../../../../.agents/skills/crossing-atlas-mesh/references/assembly.md).
