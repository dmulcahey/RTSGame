# Coastal inspection fixture

The [patch](coastal-trial.patch) preserves the CU-N01 landing, CU-N11 ferry, FS-N02 Beachcomb and FS-N10 Patrol trial together with their staged geometry sources, native meshes, shared shaders and QA driver. It includes camera, input, visibility and scenario overrides. Keep it out of the normal player, release builds and performance comparisons.

Use a fresh disposable copy under `/private/tmp` on macOS. From the Git root containing this version of the fixture, run

```sh
set -eu
trial=$(mktemp -d /private/tmp/CrossingStudy.XXXXXXXX)
git archive HEAD Crossing benchmark | tar -xf - -C "$trial"
cd "$trial"
fixture=Crossing/Tools/Atlas/studies/coastal-trial.patch
git apply --check --whitespace=nowarn "$fixture"
git apply --whitespace=nowarn "$fixture"
Crossing/Tools/pointer.sh
Crossing/Tools/editor.sh build
```

The patch already includes the inspection overlays. Do not stage them twice. In this copy the evaluated geometry is under `Assets/Valley` and transfer steps are under `Assets/Editor`. The staged Watch constructor coexists with the simulation probes. The project’s original KitTransfer masters remain untouched. Keep Unity's serialized bytes intact, including whitespace in empty fields.

Use the [inspection procedure](../inspection/README.md) for capture requirements. A successful build establishes that the fixture can be reconstructed. Reuse in the game requires separate changes to the shared masters, a clean player without the driver, and [assembled review](../../../../.agents/skills/crossing-atlas-mesh/references/assembly.md).
