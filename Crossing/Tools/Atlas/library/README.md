# Find reusable Atlas components

Run from the repository root. Searches are case insensitive. Every word must match the same example.

```sh
Crossing/Tools/python.sh --atlas Crossing/Tools/Atlas/library/components.py "gun mount" --asset CU-N14
Crossing/Tools/python.sh --atlas Crossing/Tools/Atlas/library/components.py hydraulic --asset FS-N12
Crossing/Tools/python.sh --atlas Crossing/Tools/Atlas/library/components.py "cobalt panel"
Crossing/Tools/python.sh --atlas Crossing/Tools/Atlas/library/test_components.py
```

Start with the returned plate, approved preview and review limits. Open the existing Blender master or the named construction source. Reuse the Unity prefab where present. Confirm scale, physical clearance, joint attributes and material consumers on the destination before authoring. A visual pass belongs to the reviewed example. Each adaptation still needs its own review.

The private [example list](../../../../design/review/atlas-pilots/complete/increments/library/examples.json) and adjacent digest file bind each example to its evidence and inputs. To extend it, collect an independent decision, approved frame and native counters for the new example. Add the entry following the private recorder, verify the underlying asset bytes against the reviewed transfer inventory and pin the new record with its source, resource, material, capture and evidence hashes. Preserve earlier inventories. Never repin changed files merely to clear an error.

This reader supports the project's three-level, single-submesh Unity YAML kits. It reports local rest dimensions in XYZ metres from the submesh bounds. Apply the documented instance scale and measure actual movement separately. Whole-scene counters are observations for the stated views. They cannot establish incremental resource cost. A missing or invalid private inventory, stale selected input or broken binding returns an unverified error with exit code 2. A valid inventory with no match returns an empty list.
