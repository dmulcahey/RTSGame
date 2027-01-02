# The Crossing

For a local Mac build, follow [the build instructions](../README.md#build-on-macos) in the original Git checkout. Use [project checks](#project-checks) for unattended verification. [Interactive playtesting](../README.md#interactive-playtest) opens a game window and requires foreground permission. The app includes a local server. No account is required.

## Ridge · Battle for the banks

Choose a faction, then **Skirmish vs AI**. Far Shore starts with Lintel. The Custodians start with April. The figure on the menu previews your faction.

**Win by destroying the last completed enemy HQ, depot or tower.** Protect your own last land building. A dock, ship, unfinished foundation or northern works cannot keep a faction in play on its own.

### Keep a map

Open **Map**, choose a size, then review the terrain, cover and resources. Use **Save new copy**, give the map a local name and choose **Terrain only** or **Terrain + ore**. Press Enter to save. A new copy keeps older revisions, even if you reuse a title. Reopening starts a fresh match. Player positions and personal preferences stay private.

### Your first delivery

1. **Pick a home.** Choose **Deploy** for the suggested start or **HQ and crew** to move it. Place the free HQ on supported ground, choose **Use site**, then use the left and right arrows to position individual units. Moving the HQ resets its crew to suggested positions. The ore marks are advice. If both players pick overlapping starts, both can revise their placements privately.
2. **Put workers on alloy.** Select workers and right-click the nearby alloy deposit. A load only pays when it reaches a completed HQ or depot. Watch the carrier as it returns. If the board has northern works, press **V** and check your opening choice.
3. **Start the works.** Far Shore can **Anchor here** for free at a suitable location. Until the foundry is anchored, workers can gather but cannot finish refining. **Move foundry** lets you choose a different location before committing. Check the displayed ore reserve and leave room for the full ring. The completed anchor is permanent. Custodians can **Connect civic** for free, with a continuing power demand, or use an empty worker and **Place plant** when they can afford independent works.
4. **Scout and expand.** Press **B** to select your HQ. Train a scout and right-click open ground to set a rally. Press **G** for scouts. Look for rare ore, a shorter route for your carriers and a way across the river. Use a depot to receive loads closer to the source.
5. **Defend the return.** Use **O** to assign a guard to an exposed worker. Right-click a visible enemy with armed units to focus fire. Select a completed depot and open **Tech** to see the costs, deliveries and prerequisites for improvements.

### Build on the ground you choose

Select an empty worker and choose a building. Move the outline to the site and left-click to send the worker. Use comma and period to turn by 15°. Hold Shift for 1° or Alt for 0.1°. **Z** copies a nearby friendly building’s heading and **R** resets it. For a precise order press **N**, enter X and Y in millimetres and optionally a clockwise angle in degrees. Enter pins the preview. Enter again confirms it. Backspace releases it.

Build on supported ground with room for the foundation. A dock also needs a suitable shoreline. **F6** shows possible work positions, **F7** gun range and **F8** sight where available. A range circle cannot tell you whether a shot will clear a building. A site last seen in fog may have changed. The crew checks it on arrival.

You can wall off a road, block a factory exit or strand a delivery. An accepted order may wait until you open access. Move blocking units, create another route or cancel the order if it is still eligible. If work has begun, an available worker can resume it by right-clicking the unfinished foundation.

The [source profile](Rules/RidgeScale.json) starts with 2,000 mobile places per side. [Match settings](Assets/Core/RidgeConfig.cs) start with 64 ground sites. Buildings, foundations and paid placements share the site allowance. Passengers and paid recruits count toward the mobile allowance. Inspect **Admin → Forces → Units per side** in the build you are playing. Its available range depends on the active capacity profile, crew, site allowance and player count. These are admission limits. Sustained activity at a given population needs separate verification. Lowering a limit preserves existing commitments. Select a producer and right-click land or a deposit for a rally. A dock uses open water. Use **J** to inspect a paid job and its exit or to cancel while eligible.

### Field operations

Select a worker, producer or specialist and press **L** for **Operations**. A worker shows building sites. A producer lists its crews, prices and requirements. Pick an action, then click an eligible target or choose one from the list. Right-click to back out of targeting.

| Select | Custodians | Far Shore |
| --- | --- | --- |
| Empty worker | Build a transit hall, clinic or substation. | Build a satellite workshop, radiator yard or freight crane. |
| HQ or depot | Train a Sluice at a depot to bring ore back in bulk. | Train a Thimble at either site. It can survey, haul ore and restart a disabled kiln. |
| Transit hall or workshop | Train a Cradle for rescues, a Ward for treatment or a Bailiff to clear a blocked exit. Refit a Cradle beside a hall for bridge work. | Train a Sifter, Parasol, Shuttle or Eccentric at a workshop or depot. The Eccentric needs a workshop and a radiator yard. |
| Service site | Choose **Staff clinic** and select an idle, empty worker. Keep the clinic powered to field a Ward. Automatic treatment respects your alloy reserve. | Use **Patch vehicle** at a workshop. Refit a folded Parasol beside a radiator yard for cover or cooling. |

Order a Sifter to gather at a seam. Select the loaded Sifter and choose **Dispatch Thimble** to transfer the ore to an idle, empty hauler. Check the hauler at the receiver to see the credit. A scout can **Report from here** while stationary. Guards and heavies can deploy and pack up again.

Select a completed depot and open **Tech**. Each depot can study one subject at a time. Other depots can run different studies in parallel. Your first choice of doctrine is permanent. Custodians choose **Mutual aid** for shared power and quicker repairs or **Local reserve** for battery backup and faster guard training. Far Shore chooses **Light frames** for quicker workers and packing or **Deep footings** for stronger defence and longer kiln runs. Siege works unlocks heavies. Choose between Optics and Tools as needs change. The Care or Watch link needs two complete depots. Rebuild a lost depot to restore the link.

* **Procession**. Power a clinic, choose a doctrine and complete two substations. Order one Procession from a substation. Use **Start service** and keep the home works, power and compute available. If support fails, the Procession parks. Check passengers in **U** while recovering support.
* **House mover**. Choose a doctrine, complete a radiator yard and build two cranes. Order the mover from a crane. Use **Lift site** on a nearby workshop or radiator yard, then **Deliver to crane** to select the receiving crane. Choose a drop within reach. The packed site stops producing. Once lifted, the old plot can be reused. Keep it clear if you want to return there.

Both projects need room for the full machine. In **Operations**, choose a position and heading within reach of the producer or use the suggested bay. Paid work can wait for access. Once assembly begins the parts occupy the ground. Move traffic clear so the completed machine can leave. Click a fitted part to select its producer.

An opponent must see both the producer and its bay to see the assembly. Scouting reveals the parts in place at each quarter of the build. The order, payment and exact countdown stay private.

### Open a route

* **Woodlots** · Select an empty worker and right-click a visible woodlot. You can also use **T → Next woodlot → Clear woodlot**. Armed units can attack a blocking grove from **T**. Removing tree cover from a rocky screen leaves the underlying rock in place.
* **Crossings** · Select an unloaded worker and press **K**. Choose a permit, **View banks** and **Choose site**. Pick one point on each bank. To enter exact positions press **N** and enter the west and east Y coordinates in millimetres. Check the deck angle and both landings, then press Enter. Esc cancels the preview.
* **Permits** · The crossings panel lists built and planned spans and the next available site. Standard settings allow up to 27 outer permits. The actual number of usable crossings depends on the banks and occupied ground. A lower match limit preserves paid commitments and existing footings.
* **Repairs and demolition** · Dispatch reserves the alloy. Stopping before work begins returns it. After work begins, that alloy is spent. A completed deck fixes its location, even after a breach. Use **K** to repair a broken crossing or direct armed units to breach one in sight. Move everyone off the failing section when warned. Scout the far landing before sending your carriers.

### Work the coast

Open **Map** and choose **Random each game** for a fresh coast at each start. To preview a map first, choose **Roll new map**. Choose **Compact** or **Standard** and check the displayed dimensions. To use a specific layout again, open a current saved map.

Scout the shoreline for landing sites, rare ore and shoals. Look for a sea route around the headland to the far shore. Ridges and trees affect what scouts can see and where crews can pass. Bring an empty worker to clear a path through woods, or go around them.

Choose a worker, select **Dock** and position it with clear dry access and room for a vessel to leave. Check the berth before ordering. Once construction finishes, select the dock to launch a vessel. A blocked exit can hold a paid job. Move the obstruction and check the queue in **J**.

| Role | Far Shore | Custodians | Order |
| --- | --- | --- | --- |
| Skimmer | Beachcomb | Rill | Right-click a visible shoal. A loaded skimmer needs an accessible friendly dock to deliver alloy. |
| Cutter | Sundog | Cutwater | Right-click open water to sail or a visible enemy to attack. |
| Ferry | Pilgrim | Blueway | Select **Choose landing**, then a clear shore. Wait until the ferry is at shore. Select land units and right-click the ferry to board. |

Wait for boarding to finish before moving a ferry. Check the passenger list and available spaces. Use **Choose landing** again at the destination. If the exit is blocked, passengers remain aboard. Clear the beach and use **Unload here**, or choose another landing. With a mixed selection, land orders move ground units and water orders move vessels.

### Command panels

Press **F1** to change shortcuts, text size or camera speed. Choose **Restore defaults** to return to the keys listed here. Press **F3** to review recent orders, why an order was refused and what happened to paid jobs.

For keyboard play, press **F4** to browse the controls on screen. Move between them with Tab or the arrows, press Enter to activate one and Esc to leave. On the field, press **C** for the keyboard pointer. Use the movement keys to aim or the semicolon key to cycle through visible contacts. Press **Y** to select and **Enter** to issue an order. **F9** toggles adding to the selection or queue. **F10** arms an exact move.

| Key | Panel | What to do |
| --- | --- | --- |
| **O** | Standing orders | Assign an area, escort or fire policy. Set production targets and reserves. Check the reason when a route is on hold. |
| **J** | Jobs and crews | Inspect paid work, blocked exits, crew identity, casualties and service history. |
| **U** | Shelter and grid | Choose a site to shelter a unit, manage exits, set power priorities or recover an eligible wreck. |
| **K** | Crossings | Survey, build, restore or breach a route. |
| **T** | Tactics | Check cover, clearing, heavy ammunition, facing and scout signals. |
| **V** | Works | Inspect supply, site access and power, then operate or restore the facility. |
| **L** | Operations | Choose specialist sites, production and field actions. Select the actor first. |
| **P** | Pause and plan | In Solo, queue orders while paused. A group order takes one row. Use **Previous** and **Next** to review plans longer than eight rows. Choose **Cancel** to remove a row. Resume to submit the plan for validation. |
| **F2** | Admin | Review shared settings. Solo play also allows inspection, stepping and live edits. |

**Direct** lets you send a unit into known danger. Choose **Cautious** for route checks. Choose **Formation** to spread arrivals or **Same point** to give everyone the same destination. A **Pinned** rally waits for the chosen point or source. **Automatic** can select an alternative. A cut route can resume when access returns. Use **Stop** to clear the route and queue.

### Selection and camera

| Action | Input |
| --- | --- |
| Select, add or remove, select a group | Click, Shift-click, drag a box |
| Move, gather, attack, repair or rally | Right-click the destination or target |
| Append an eligible order | Shift and right-click |
| Move to an exact point, attack while moving | Alt and right-click, X and right-click |
| Select the carriers of a saved group | Alt plus the group number |
| Select idle workers, HQ, army, scouts or all | I, B, F, G, Command-A or Ctrl-A |
| Save a formation and recall it | Command or Ctrl plus 1–9, then the digit |
| Detach the selected members from a saved group | Command or Ctrl plus Shift and its digit |
| Pan, orbit, zoom toward pointer | WASD with Shift for faster pan, Q/E or middle drag, wheel or trackpad |
| Adjust tilt | Up and down arrows |
| Follow selection, switch lead view, return to overview | Space, Tab, Home |
| Inspect the two banks | Left and right brackets. Pan or scroll to leave. Play continues |
| Hide controls, toggle sound, change window mode | H, M, F11 |

You can select an ally’s visible units while you have command of them. Changes to shared command clear your selection and all saved groups. Your own crews keep their group when they take shelter or board a carrier. Use Alt plus the group number to select their carriers.

Open **Match** on the faction emblem for faction details and **Surrender**. On a narrow display the emblem may show **…**. Choose **Keep playing** to return or confirm **Surrender** to concede.

**Esc** closes a panel or cancels placement first. In normal play it opens the surrender prompt. A result stays on screen until you return to the lobby.

### Choose a map and opponent

Use **Map** in the lobby to roll a board, choose Compact or Standard, adjust the crossing position and set the number of possible starts. **Save new copy** keeps the terrain locally. Use **Load latest**, **Previous** or **Next** to reopen it. Choose **Random each game** for fresh geography. Both players start with an eligible home area. Saving the public terrain does not fix an opponent’s location or save an ongoing battle.

For solo play, choose a strategy and a raid memory interval in **Admin → Solo opponent**. **Home patrol reaction** sets how often free patrols can respond to visible raiders on their bank. Zero follows the planning interval under **Opening**. Changing this setting leaves automatic fire and the Watch playback speed alone. Each new battle starts with fresh AI memory.

Guard rounds travel through the world. Terrain tilts each Guard’s hull and positions the Far Shore Guard’s deployed braces. To change launch speed for the next solo game, open **Admin → Solo Guard speed**, choose **Custom** and adjust the speed. Choose **Standard** to restore the default.

A penetrating Guard round can break a deployed Guard’s port or starboard support while leaving the hull intact. Select your Guard to check its condition. Losing either support removes its own deployed cover. You can pack up and move, but you must repair the supports to deploy again. A Worker, Cradle or Workshop can repair one support per paid service cycle before restoring hull health.

For a human match, both players need the same build and native helper. The connection checks that both players and the helper use matching physical dimensions and capacity limits. Select **This Mac only** or a private LAN address, **Host 1v1**, then **Copy private link**. The other player copies the invitation and clicks **Join copied link**. The guest gets the other faction. Both players can position their HQ before committing. Choose **Review rules & ready**, review the shared settings, then choose **Accept rules & ready**. Anyone holding the invitation can claim the guest seat. Use only a trusted network. Traffic is unencrypted and reconnect is unavailable. **Rescue exercise** opens the original scenario.

### Watch a simulation

Choose the board and western faction, then **Watch AI vs AI**. Live play opens over the western base with unrestricted vision. Press **Home** for an overview. Click a base button or press **4** for the western base and **5** for the eastern base.

Press **1** for unrestricted vision, **2** for AI A or **3** for AI B. Each opponent has to discover the enemy for itself. Previously observed ground does not tell you whether an enemy is still there. Switching perspectives preserves the same patch of ground, even in fog. Each AI view permits only its own base shortcut.

In a match with more than two seats, use **All** or choose a seat on the view bar. Choose **Review match** to look back while the live simulation continues. Drag the timeline or use **Back** and **Step** to move one tick at a time. **Play** and **Pause** control the review. Choose **Return to live** to rejoin the action and capture a live issue. If the match has finished, choose **Go to end**.

Drag the speed slider or click its minus and plus controls for tenths from 1.0× through 8.0×. Actual playback speed depends on the machine. Only the rate of advancing fixed simulation ticks changes. Press Home to frame the battlefield or Esc to return to setup. To report a slowdown or an unexpected move, [capture the current view](#capture-a-problem-or-make-a-test) while the match is running.

### Save and replay a match

In a solo game, press **F5** to save a quick copy. To name it, press **F2**, choose **Name save…**, type a title and press **Return**. Wait for the save confirmation. Each save creates another entry on this Mac. **Save rules as…** stores a rule set for future games.

From the lobby, open **Saves & replays**. Select an unfinished solo game and choose **Resume solo**. A running game continues immediately. A paused game opens in planning mode. Review or cancel pending orders before pressing **P** to submit them and resume. Unsent orders in the saved plan incur no charge until accepted.

Finished solo games, matches you host and AI games you watch through the result appear here as replays. Choose **Watch replay** to open one paused. Drag the timeline and release it to jump. **Space** plays or pauses, **,** goes back one tick and **.** steps forward. Use **‹** and **›** to inspect orders at a single tick. Press **1** for the full map when available, **2** for West and **3** for East. Each bank shows its own view.

To try a different order, pause at a playable point after deployment and before the result. Choose **Practice · West**. You take the west side in a new solo game against the AI. Save it to keep your branch. The original match remains available. For a file that has moved, select **Refresh**. If the game reports an unsupported file, choose a current recording or start a new match.

A supported save restores its map and rules. Rejected saves and recordings stay untouched on disk.

#### Capture a problem or make a test

During **Watch AI vs AI**, choose **Full map** for the whole battlefield or **AI A** or **AI B** for one seat. Select **Capture issue** below the left header. The match pauses at the current view. Switching views clears the previous view’s frame history. Close the panel to resume at the same speed. Capture requires an active local recording.

In solo play press **F2**. The panel requests a pause. Wait for **Paused** and for your last order to settle. Choose **Pause** if the match stays running. In a saved replay, pause at the exact order you want to inspect. Choose **Capture issue**. Live multiplayer has no capture control.

Describe the problem and select **Save private issue**. Wait for the saved folder name before quitting.

To check a result, choose a player seat and **Create test from here**. Pick the visible subject and an available expectation, then **Save private test**. The game saves the recording and cursor alongside the test. An exported expectation still needs to be [run in the simulator](Tests/SCENARIOS.md#investigate-a-captured-position).

To investigate stalls, open **Admin → Device settings** and set **Record stalls from**, **Before a stall** and **After a stall**. The first sets the frame gap in milliseconds. The other two limit how many frames to keep through the stall and during recovery. Changing these settings clears recent history. Use **Capture issue** to include that history. A test export leaves it out.

Preserve the original `RidgeIssues` capture for diagnosis. The description, camera, visible contacts, orders and recent frame history help locate a problem. Track required game recordings and companions as [test inputs](Tests/SCENARIOS.md#track-test-inputs); the full recording can contain both seats, but live seat observations must remain authorized. Leave incidental unused output outside Git.

### Field rendering

Open **Device settings** from **Controls** or **Admin**. You can change your own display settings while playing as a guest. **HDR** starts on **Auto**, which requests HDR whenever the current display can use it. **On** keeps an explicit request for HDR. **Off** requests SDR. If HDR is temporarily unavailable, the game keeps your choice for when the display is ready. Check the detected output, current mode and any restart message here. **Restore defaults** resets your device preferences.

Choose **Frame pacing** separately from **Visual quality**. Auto follows the presenting display’s refresh rate and uses a 60 fps budget while the rate is unknown. A saved frame-rate target stays in effect up to the current display’s limit. **Dynamic resolution** starts on **Auto**. With adaptive workload enabled, it can lower scene resolution under GPU pressure and restore it as pressure eases. Choose **Off** to keep native scene resolution. The interface keeps its full resolution.

Use the same panel to adjust effects, graphics workload and memory response on this Mac. The same page sets how you issue formation orders, including minimum land spacing, when to divide the group into regions, how far to search for positions and how long to show an order preview. These choices apply to your next orders. The host checks every destination. Shared rules and recorded orders stay intact.

**Report history** and **Maximum patch** apply when you next connect. The first controls how many recent views your link can reuse. The second caps the cost of an update as a percentage of the last full report. Set it to zero to request full reports. Both ends can shorten the history to stay within the memory budget.

Ordinary play stores these preferences in `RidgeLocal.v1`. For a repeatable session, pass `-ridge-local-settings` and the absolute path to a [validated settings file](Tests/SCENARIOS.md#inspect-rules-and-device-settings). Supplied values stay locked for this run. Other values start at their defaults and changes last until exit.

Live play adapts optional rain, distant foliage and river reflections to sustained load and reclaims spare resources under memory pressure. It keeps the command camera and orders unchanged. Use `-ridge-quality-floor 90` to set a 90 percent lower bound on adjustable quality. The range is 50–100 and the default is 75. Use `-ridge-workload fixed` to hold reference quality and disable pressure responses, or choose `adaptive`, `memory` or `both`. These launch settings last for the session. Batch captures default to fixed quality.

### Rules and inspection

Before launch, use **Admin** to browse categories, type a value or use its step buttons. **Save as** keeps a local revision. **Set as my default** affects your future hosted and solo matches. **Reset my default** restores Standard. The panel displays the location of the editable `RidgeRules/rules.txt` file. Edit a copy first, then use **Load rules.txt** to validate and review changes.

In solo play **F2** opens the inspector paused. Click a visible unit or structure. **Step 1 tick** advances one simulation step. **Run & inspect** lets you make live edits while play continues. **Close & resume** returns to orders. Global rules apply to both sides. For a supported stat, check the selected scope before applying a change. Health keeps its fraction when maximum HP changes. Paid queues keep their quoted terms. An active harvest keeps its duration and load, limited by ore left. Processing applies on delivery. **Setup only** changes require a new match. Competitive rules lock at launch. Effects detail adjusts particles and moving mist on this device. Turning it off preserves fog and scouting.

For focused smoke checks use `./Tools/scenario.sh suite RIDGE_FOCUS` from `Crossing` after building the local helper. This runs economy, tuning, repair and transport fixtures without a full match.

## Rescue exercise

Choose **Rescue exercise** in the match desk for the original offline scenario. Relaunch to return to the match desk.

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

Run these commands **from `Crossing`** in a complete owned [development checkout](Tools/dependencies/README.md#use-a-disposable-workspace) with the [pinned tools](Tools/dependencies/README.md). They work offline. Use `Tools/check.sh --help` and `Tools/check.sh targeted --help` before selecting providers. Discovery and planning require the project Python environment and .NET SDK. Both may build or reuse Checks.dll. A plan runs no selected checks.

**Choose the purpose first.** Local work uses bounded checks for the affected behavior. In a sealed production copy, `Tools/build.sh` defaults to `--purpose local`. It runs focused preflight, builds and signs the player and helper, verifies the package and exercises lifecycle and fresh Watch offscreen. Inspect [both receipts and the changed path](../.agents/skills/crossing-release/SKILL.md#build-stage). A build request stops there. Installation needs separate authority and tested recovery. Local work never starts or waits for release suites.

Execution of the `integration` and `full` profiles, the official Stage suites and [long scenario suites](Tests/SCENARIOS.md#run-a-verified-batch) requires a commissioned official release and sealed inputs. You can inspect any profile with `--plan`. Bare `Tools/check.sh` and local requests for long checks are rejected.

| Goal | Command and coverage |
| --- | --- |
| Find suite keys and host requirements | `Tools/scenario.sh list --json` |
| Run one focused suite | `Tools/scenario.sh suite BOARD_LIBRARY` |
| Inspect a short selection | `Tools/check.sh quick --plan` selects explicit recorder suites, shell syntax, top-level Tools Python checks and the catalogue when present. |
| Inspect broader coverage | `Tools/check.sh integration --plan` excludes native suites and diagnostic providers. Add `--atlas` or `--blender` to opt into their additional providers here or in quick. |
| Inspect all providers | `Tools/check.sh full --plan` includes native, diagnostic, Atlas and Blender checks. |
| Plan checks for a change | `Tools/check.sh targeted --changed Crossing/Assets/Core/RidgeFormation.cs --plan` takes repository paths. Repeat `--changed` for every changed path. |
| Select specific checks | `Tools/check.sh targeted BOARD_LIBRARY Tools/test_checks.py catalogue` mixes a suite, a Python module and a control. Use `cap:TAG` for a key in the plan's `capabilities`. The dispatcher selects provider/suite keys, not arbitrary dotted family-case names; use the compiled scheduled case runner or the sealed failed-batch retry below for an individual case. Avoid overlapping selections. |
| Check maintained examples | `Tools/check.sh targeted skill-shell` checks local links, Markdown headings and shell syntax across the source inventory. It leaves examples unexecuted. Run `Tools/check.sh targeted scenario-examples --out "$new"` with a fresh absolute directory for the [seven ordered simulator stages](Tests/SCENARIOS.md). A failure stops the workflow. Only a complete passing run verifies the examples. |
| Compile affected sources | `Tools/check.sh preflight --target checks` or `Tools/check.sh preflight --target diagnostic-client` with [matching references](Tools/dependencies/README.md#compile-before-an-engine-build). |
| Repeat a failed case | `Tools/scenario.sh batch --retry "$receipt" --first --out "$new"` with a sealed failed batch and fresh absolute directory. See [retry and comparison](Tests/SCENARIOS.md#run-a-verified-batch). |

**Choose by change.** Inspect `affected.checks`, `affected.followup` and `selected`. Use `--changed` for each affected path. Replace `--plan` with `--out "$run"` for a new absolute directory. Check the summary for `unclassified` inputs and trace their consumers directly. Keep `heldOfficial` and `heldNative` checks open until their prerequisites and authority are satisfied. Never change the purpose to bypass a refusal.

**Plan, then run.** Save the plan outside the copy. Keep the baseline from before your change to detect lost coverage. This example also works on an unchanged copy.

```sh
umask 077
proof="$(mktemp -d /private/tmp/crossing-checks.XXXXXXXX)"
previous="$proof/plan.json"
Tools/check.sh quick --plan > "$previous"
Tools/check.sh targeted BOARD_LIBRARY skill-shell --expect "$previous" --out "$proof/run"
```

`--expect` rejects names missing from the earlier **inventory** across all profiles. Additions, different selections and changed results can still pass. Check the exact intended `selected` list in `run/plan.json` against the keys and statuses in `run/results.json`. A scorecard that builds its worker also records `diagnostic-build` before `scorecard`. Failed setup blocks dependent checks. Keep partial results on failure. Investigate missing results, empty Python modules and skipped mandatory tests.

**Reuse a targeted result.** For the sealed result-reuse proof, run `Tools/check.sh targeted BOARD_LIBRARY ROSTER_SCHEMA Tools/test_lod.py --out "$proof/first"` and then `Tools/check.sh targeted BOARD_LIBRARY ROSTER_SCHEMA Tools/test_lod.py --reuse "$proof/first" --out "$proof/next"`. Keep both directories. Inspect which checks ran, which reused output and which reevaluated the original evidence. Missing or changed dependencies require fresh work. Use explicit selectors. Full checks, selection audits and measurements stay fresh.

Profiles submit independent checks and simulation suites together by default. Use `--jobs 1` for serial reproduction or `--jobs N` to cap total submissions including cases inside the batch. The [scheduler](Tools/Scheduling.md#run-and-diagnose) can admit fewer. On profiles and preflight use `--wait SECONDS` for each queue request. Profiles also accept `--timeout SECONDS` for each command.

Each Python module has its own interpreter, temporary files and log. Tests that write project outputs need the project lease. Scenario recipes stay in one shell after the batch, and measurements remain exclusive. Console output follows completion order. Results stay in selection order and link to logs. Inspect `run/suites/receipt.json` for individual case details and retries.

For trusted native suites, build or verify the matching helper with `Tools/host.sh` and add `--allow-native 1` to the dispatcher or batch. A direct `suite` call uses that helper without a batch flag. For `targeted compare` alone supply `--pair LEFT RIGHT` with two absolute diagnostic case paths. An explicitly commissioned `scorecard compare --purpose official` supplies a pair from the scorecard.

The dispatcher runs [selected guards](Tools/checks.py) first. On failure, check `summary.json` for missing work and preserve the first failure. Correct the cause and repeat unfinished or invalidated checks in a fresh directory. Reuse only complete, verified receipts.

**Official release only.** Follow [qualification](../.agents/skills/crossing-release/references/qualification.md). `Tools/build.sh --purpose official` includes the Stage checks. To run just those checks with a verified matching helper, use `Tools/check.sh --purpose official`. For the extended network siege, use `CROSSING_FULL_RIDGE=1` on the official `NETWORK` suite. Independent full regression also needs the [Atlas and Blender tools](Tools/dependencies/README.md#resolve-one-operation), diagnostic resources and matching helper. Use `Tools/check.sh --purpose official full --allow-native 1 --out "$new"`. For a selection audit add `--audit-selection "$run"` from a prior changed-path run in the same sealed workspace. Without a prior run, pass changed paths directly with `--changed`. Inspect missed failures and status differences in `summary.json`. Correct each miss and add a regression case.

Use [phase-specific scheduling](Tools/Scheduling.md). Let the launchers request resources. Keep projects and output paths independent. If a required process query or host counter is unavailable, preserve the diagnostic and use an authorized environment with that access. Never bypass admission. Use the current commission to select bounded diagnosis, joined functional or measured optimization work. Tune measured ordinary costs before increasing population; do not preempt the commissioned functional gate. Stop on a regression and repeat affected functional checks. Isolate timings through `../benchmark/run-comparison.sh` and check [diagnostic evidence](Diagnostics/README.md#investigate-a-case) on failure.

For an art change, begin with [mesh intake](../.agents/skills/crossing-atlas-mesh/SKILL.md). For [world generation](../AGENTS.md#world-generation), compare entire landscapes in private development views first. Adapt gameplay to the selected terrain, then [qualify the ordinary default](../.agents/skills/crossing-release/SKILL.md#check-the-live-menu). For individual assets use [component preview](Tools/Scale.md#compare-fits-in-one-offscreen-player) for game-owned fits, [guarded source transfer](Tools/KitTransfer/TRANSFER.md) for edited masters and [offscreen inspection](Tools/Watch.md#inspect-a-resized-unit) for a resized unit.

For changes to dimensions, see [Resizing a Ridge design](Tools/Scale.md). Locally check affected fits and refusals on both banks. Reserve the complete **SCALE** suite for official coverage of obstruction, vision, cargo, research, network fields, bridge endpoints and the coast.

Start scenario tests from [private recorded gameplay](Tests/SCENARIOS.md). Capture offscreen with the game and Admin rules, reuse a verified checkpoint and check the seat view or outcome independently. A script follows recorded commands until an order or explicit AI selection branches it. Test fresh decisions separately. Use [offscreen Watch](Tools/Watch.md) to inspect a named camera stop.

Ridge defaults come from [RidgeConfig](Assets/Core/RidgeConfig.cs). The Rescue exercise uses [field-rules.json](Assets/StreamingAssets/field-rules.json).
