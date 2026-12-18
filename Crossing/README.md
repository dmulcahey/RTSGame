# The Crossing

Follow the [Mac build instructions](../README.md) and run `./Crossing/Tools/playtest.sh stage` from the repository root. The app includes its own local server. No account is required.

## Ridge • Battle for the banks

**To play solo, choose a faction, click Skirmish vs AI, then Deploy.** Far Shore starts with Lintel. The Custodians start with April. The large figure beside the menu is a preview. The battlefield opens after deployment.

Destroy the last completed enemy HQ, depot or tower to win. Northern support equipment does not count toward this condition. A finished tower keeps its owner in the game after an HQ loss. A foundation alone cannot. Losing both sides’ last buildings in the same exchange is a draw. The game can also declare a draw if neither side can act or recover. There is no score threshold or time limit.

### Your first orders

1. **Start deliveries.** Your workers start selected under Standard rules. Right-click a nearby alloy deposit. A worker has to collect a load and deliver it to a completed HQ or depot before you can spend it. Check **Alloy** at the top left. Keep enough aside for a depot.
2. **Scout before committing.** Press **B** for your HQ. Train a scout and right-click open ground to set a rally point. Press **G** to select scouts. Scouts have long sight and no weapon. An empty clearing rules out one possible enemy start. You must regain sight to target a unit that disappears into fog.
3. **Expand and protect the route.** Select an empty worker, choose **Depot**, then click an eligible pad on your bank. Send workers to the new supply and find a rare deposit. Select a guard and Shift-click the worker it should protect. Press **O**, choose **Escort**, then **Armed only** to focus on armed threats. **Hold fire** suppresses automatic shooting even on escort.
4. **Develop your force.** Open **Tech** with a completed depot. Check the delivery requirements and the price. Custodians can research **Mutual aid** for faster repairs or **Local reserve** for faster guard training. Far Shore can choose **Light frames** for faster workers or **Deep footings** for stronger defensive fire. Choose one doctrine per match. **Siege works** unlocks heavy training under Standard rules. Keep guards with your heavy units.
5. **Fight and recover.** Right-click a visible enemy with combat units selected to focus fire. Use **Tower** on a matching pad to cover an approach. An unloaded worker can finish construction, rebuild a lost HQ or repair a stationary damaged ally. Repairs spend alloy as work completes. Clear an occupied exit to release paid recruits.

### Commands you can delegate

| Key | What you can do |
| --- | --- |
| **O** Standing orders | Give workers a resource or repair area, set a scout to withdraw, assign guards, or set fire policy. Select a producer to maintain a role count. All producers count that side’s deployed, sheltered and paid units toward the same target. Set reserves to protect stock from automatic spending. |
| **J** Jobs & crews | Select a producer and a specific job to review its stage, quote and cancellation. Check crew identity, service, losses and honours. **Stop** clears automatic assignments. It leaves paid jobs in the queue. |
| **U** Shelter & grid | Select a mobile unit, choose the site with **Next site** and use **Board**. Occupants try to leave a failing post unless ordered to hold it. Keep the exit clear. Choose whether production, research or defence gets priority when supply runs short. If salvage is enabled, select an unloaded worker for a visible wreck. |
| **K** River crossings | Select an unloaded worker. Choose a span to repair or a surveyed strip to build on. Armed units can breach a visible span. Watch for the collapse warning and withdraw units from the deck. |
| **T** Tactics | Inspect a blocking grove, clear it with an armed unit or check scout signals, field recovery and ammunition. Removing trees from solid rock opens sight but leaves the obstruction. |
| **V** Northern works | On a board with a northern terrace, make an industrial choice and manage the facility. Far Shore must seat its shop before refining. The Custodians can connect service or pay for independent works. |
| **P** Pause & plan | In solo play, pause to issue or remove planned orders. A new destination replaces an earlier one for that unit. Press **P** again to resume. The server checks each order against the situation when it executes. |
| **F2** Admin | In solo play, inspect and tune the match. During a competitive game you can inspect the shared rules. |

A worker waiting for a safe route needs visibility and a path clear of known threats. Scout the route, deal with the threat or send an explicit order. An escort also respects its own sight and route safety. A manual attack or march detaches that guard. Expansion and research commitments stay with you.

### Open a new route

On a newly rolled v10 map, scout both approaches to the northern district. A woodlot along one edge of a pass narrows that route and screens the far side. Select an armed unit, press **T** and target the blocking grove to open that ground, or take the other pass. A tree screen on stone leaves the stone behind. Roads are landmarks. You can order units across any open ground. Loading an older map preserves its original terrain.

On a new board, use **K** and **View banks**. The Middle, South and North strips are separate. Select the site button and click between the banks. Alternatively, **Preview midpoint** starts at the centre. Adjust by half a metre with the left and right arrows, then press Enter. Right-click or Esc cancels a preview.

The worker reserves the quoted alloy on dispatch. Cancel before work starts to reclaim it. Once work starts, materials are committed. A rival can reach the same landing first. Scout it again if your order cannot proceed. A completed crossing fixes its footing, even if it is later destroyed. Restoring it uses that same site.

Both outer strips can be built under Standard rules. **Admin → Crossings → Outer bridge limit** applies across the map to North and South together. Middle stays separate. Lowering the limit preserves paid work and existing footings. Older presets default to one outer crossing. Previously saved boards keep their own crossing options.

### Selection and camera

| Action | Input |
| --- | --- |
| Select, add or remove, select a group | Click, Shift-click, drag a box |
| Move, gather, attack, repair or rally | Right-click the destination or target |
| Select idle workers, HQ, army, scouts or all | I, B, F, G, Command-A or Ctrl-A |
| Save a formation and recall it | Command or Ctrl plus 1–9, then the digit |
| Detach the selected members from a saved group | Command or Ctrl plus Shift and its digit |
| Pan, orbit, zoom toward pointer | WASD with Shift for faster pan, Q/E or middle drag, wheel or trackpad |
| Adjust tilt | Up and down arrows |
| Follow selection, switch lead view, return to overview | Space, Tab, Home |
| Inspect the two banks | Left and right brackets. Pan or scroll to leave. Play continues |
| Hide controls, toggle sound, change window mode | H, M, F11 |

**Esc** closes a panel or cancels placement first. In normal play it opens the surrender prompt. A result stays on screen until you return to the lobby.

### Choose a map and opponent

Use **Map** in the lobby to roll a board, choose Compact or Standard, adjust the crossing position and set the number of possible starts. **Save new copy** keeps the terrain locally. Use **Load latest**, **Previous** or **Next** to reopen it. Choose **Random each game** for fresh geography. Two players occupy a legal pair of starts. Saving the public terrain does not fix an opponent’s location or save an ongoing battle.

For a human match, both players need the same build. Select **This Mac only** or a private LAN address, **Host 1v1**, then **Copy private link**. The other player copies the invitation and clicks **Join copied link**. The guest gets the other faction. Both players review the map and settings and choose **Accept rules & ready**. Anyone holding the invitation can claim the guest seat. Use only a trusted network. Traffic is unencrypted and reconnect is unavailable. **Rescue exercise** opens the original scenario.

### Watch a simulation

Choose the board and western faction, then **Watch AI vs AI**. Press **1** for the unrestricted view, **2** for AI A or **3** for AI B. Each opponent has to discover the enemy for itself. Previously observed ground does not tell you whether an enemy is still there. Switch to full vision to compare the two armies. Switching views preserves the same patch of ground, even in fog. Click a base button or press **4** for the western base and **5** for the eastern base. Each AI view permits only its own base shortcut.

Drag the speed slider or click its minus and plus controls for tenths from 1.0× through 8.0×. The measured speed depends on the machine. Only the rate of advancing fixed simulation ticks changes. Press Home to frame the battlefield or Esc to return to setup.

### Rules and inspection

Before launch, use **Admin** to browse categories, type a value or use its step buttons. **Save as** keeps a local revision. **Set as my default** affects your future hosted and solo matches. **Reset my default** restores Standard. The panel displays the location of the editable `RidgeRules/rules.txt` file. Edit a copy first, then use **Load rules.txt** to validate and review changes.

In solo play **F2** opens the inspector paused. Click a visible unit or structure. **Step 1 tick** advances one simulation step. **Run & inspect** lets you make live edits while play continues. **Close & resume** returns to orders. Rule changes apply to both sides. Health keeps its fraction when maximum HP changes. Paid queues keep their quoted terms. An active harvest keeps its duration and load, limited by ore left. Processing applies on delivery. **Setup only** changes require a new match. Competitive rules lock at launch. Particle detail affects only your display.

For focused smoke checks use `CROSSING_RIDGE_FOCUS=1 ./Tools/check.sh` from `Crossing` after building the local helper. This runs economy, tuning, repair and transport fixtures without a full match.

## Internal tactical lab

The previous prototype is available only with the `-duel-lab` launch argument. The rules below apply to that mode.

Select a faction and a map, then choose **Skirmish vs AI**. The AI plays the other faction and follows the same income, vision and order rules. The Narrows has three approaches through a central barrier. The Divide has staggered ridges. Both boards cover 1,000 by 600 metres.

For two people, use the same build on two Macs on a trusted private network. Traffic is unencrypted. Avoid public networks and port forwarding.

1. The host chooses a faction and map. Click **This Mac only** to cycle to the Mac’s private LAN address. Choose **Host human match**, then **Copy private link**. Send it privately. Anyone holding the invite on that network can claim the second seat.
2. The guest chooses a faction, copies the complete link and clicks **Join from clipboard**. The host sets the map. Choose a permanent opening on the board. Both players start with 100 alloy. The clock, movement and production wait for both choices. No AI fills an empty human seat.
3. For a same-Mac check, keep **This Mac only** and open another instance with `open -n "Crossing/Builds/Stage/The Crossing.app"` from the repository root. Copy the invite from the first instance and join from the second.

The first prototype has no reconnect or pause on disconnect. A departing player forfeits if the server stays up. Closing the hosting app stops its helper. Use **Concede** for a result on both sides. Each new lobby creates a fresh invite.

### Win the match

Use the three buttons under the rotating model in the lobby to inspect each faction’s base, patrol and heavy. On the board, mint marks your force and coral marks enemy contacts. Base health appears above the board while in view. Destroy the other base to win. A mobile Far Shore foundry may have left its starting position.

- Click or drag to select, Shift to add, **A** for all combat units. Right-click open ground to move. Units automatically engage in range. Right-click a base to spread attackers around it once they have sight. You can redirect them at any time. Select the mobile base separately. Striped areas block movement, gunfire and sight.
- Capture a lettered relay by getting within 45 metres while the opponent is outside the circle. It stays yours until captured. Ownership is public. Enemy units need a clear sightline within 190 metres.
- Choose one permanent opening before training. Everyone gains four alloy per second plus three per held relay. A Custodian district adds two more per relay. Isolated works add two per second regardless of territory. Far Shore can anchor for three extra per second or keep a moving base.
- A patrol costs 40 alloy, a heavy 80. This rules test fields up to twelve combat units per seat. Balance, map scale and the 3D models are provisional. After a result, wait one second before returning to the lobby.
- **F11** toggles window mode, **M** toggles sound and **Esc** opens or cancels the concede prompt.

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

From the RTSGame folder, run `./Crossing/Tools/host.sh` after changing the simulation or server. Then `./Crossing/Tools/check.sh` runs the simulation, local host, measurement and spelling checks. `./Crossing/Tools/build.sh` includes both steps and packages and signs the Stage player. The released copy stays separate. Numeric defaults live in [field-rules.json](Assets/StreamingAssets/field-rules.json).

Use [the sequential comparison runner](../benchmark/run-comparison.sh) with `--crossing` for timings. Keep the player closed during another test or build. To see available options, run `./benchmark/run-comparison.sh --crossing --help`.
