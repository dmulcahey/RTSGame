# The Crossing

Follow the [Mac build instructions](../README.md) and run `./Crossing/Tools/playtest.sh stage` from the repository root. The app includes its own local server. The exercise starts offline and needs no account.

## Bring everyone home

Select **Beacon** with **1**, then click **East Relay** or press **G**. Press **R** to send the reserves. Watch the bridge while the walkers are still crossing. To win, shelter all twelve in Beacon and bring every reserve to the east bank.

Open the veteran feed with **F**. **Tab** swaps it with the command view and swaps back again. While the feed is open, select a different squad and right-click the ground to redirect it. **X** moves down to the river and returns to command view. **F8** hides or restores the interface.

The stencil on a walker shows the last three digits of its number. For the full ID, select the walker and press **I** to open its field log. In larger armies, numbers such as 17 and 1017 share the suffix 017.

| Task | Control |
| --- | --- |
| Select squads | Click, drag, Shift-click or press 1–4 |
| Inspect a member | Press I and choose a member |
| Stop or change standing orders | H stops the selection. T switches between holding and seeking a known safe route |
| Move the camera | WASD or arrow keys, scroll to zoom, Q or E to rotate, C to return, V for the whole army |
| Pause and advance | Space, then period for a single tick |
| Adjust sound or display | M toggles game audio. F11 switches full screen. The Help panel also has a display button |
| Get help or change the exercise | F1 for Help, F2 for Admin |

## Reproduce a route failure

Open **Admin**, set **North detour** to **Safe** and choose **Replay collapse**. Repeat with **Closed** or **Uncharted** to see who waits for a route. A squad can scout the north approach to discover an uncharted detour. A fresh order replaces the previous one.

Walkers already across continue. The prototype retrieves those still on the bridge to the nearer bank. A tie goes to the bank they came from. Damage rises toward the center. The default setting allows recovery. High impact values can cause losses.

**Replay collapse** starts a fresh crossing with the current exercise settings. It does not replay a recording of mouse events. Changing army size or switching between **Offline** and **Local dedicated** also starts over. The panel shows server checks, moving and held counts. You can adjust spacing, speed, maximum health and impact there. Health changes preserve the surviving members’ percentage, rounded to the nearest hit point.

## Project checks

From the RTSGame folder, run `./Crossing/Tools/host.sh` after changing the simulation or server. Then `./Crossing/Tools/check.sh` runs the simulation, local host, measurement and spelling checks. `./Crossing/Tools/build.sh` includes both steps and packages and signs the Stage player. The released copy stays separate. Numeric defaults live in [field-rules.json](Assets/StreamingAssets/field-rules.json).

Use [the sequential comparison runner](../benchmark/run-comparison.sh) with `--crossing` for timings. Keep the player closed during another test or build. To see available options, run `./benchmark/run-comparison.sh --crossing --help`.
