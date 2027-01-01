# The Crossing local server

Build the Apple Silicon helper from the repository root with
[`Crossing/Tools/host.sh`](../Tools/host.sh) outside timing runs. This selects
static archives for the installed SDK and checks the resulting binary for
Homebrew dependencies. The executable is `Crossing/Builds/Host/CrossingServer`.
Launch the session from the game. The match desk launches the helper in one of two TCP modes. The rescue exercise still uses its original pipe protocol.

## Match authority

`--duel ADDRESS PORT TOKEN MAP` waits for two human clients. `--bot ADDRESS PORT TOKEN MAP` binds loopback for one player and one AI. Use a private IPv4 address and port 0 for an ephemeral port. The helper prints `READY PORT`. Use `2` for `MAP`. The helper accepts Ridge only. The token is 32 lowercase hexadecimal characters, fresh for each game. The UI handles this setup and restricts join links to private or loopback addresses.

`READY` announces the public lobby. If the private opening is unavailable after authentication, the helper sends one terminal byte (`8`) before any first report. The client can return to the menu and choose another map or setup. The byte carries no private start or resource information. Invalid invitations retain their own refusal.

For a **fresh solo match**, the local launcher may append `grounded.guardProjectileSpeed=N` after the rules snapshot and board blueprint. Supply one speed in millimetres per second. Inspect valid settings with `Tools/scenario.sh rules --key guardProjectileSpeed` from `Crossing`. The server rejects a speed override on a duel or restore. Saved matches retain their recorded speed. The private launcher and helper use [library pipe version 7](../Assets/Link/DuelSession.cs). Practice sends the selected tick and a signed 64-bit cursor that counts inputs consumed through that point across recording segments. The helper rejects a version mismatch before reading a draft. Each nonempty [plan](../Assets/Core/MatchPlan.cs) carries a format marker.

Use matching DL46 peers. Before the first report, the host distinguishes an open invitation from preparation of the authenticated match. Neither status publishes a seat view. A crossing order carries its signed 32-bit survey slot or −1 for none. Completed and pending clearings use signed 32-bit counts with a shared report byte budget. Owner orders use an unsigned 16-bit queue count. Wrecks use a signed 32-bit count followed by complete validated rows. Each surveyed crossing has its own row with both landing coordinates, separate open, built and cable flags and the viewing seat’s observation. Checkpoints store only the required 64-bit words for each crossing set. Unknown IDs and nonzero padding are rejected. The verified survey determines the width of both the current observation and discovery masks, one 64-bit word for each group of up to 64 deposits. Reports contain only the seat’s known deposit coordinates, in ascending survey ID order and signed millimetres. The reader verifies them against the opening grant, discoveries and dated stock observations on every report, including a fresh connection to a restored match. Undiscovered positions, private random inputs and hidden yields remain on the host. Rebuild both players and the helper together. In a seat report the contact count immediately follows the map byte. A player report identifies each uninterrupted sighting of a rival. Reacquisition starts new motion and cue history even when intermediate reports were replaced. Before assigning a seat the helper checks the wire version, limits and physical catalogue fingerprint. Visual fits can differ. Pass the canonical Ridge rules snapshot and optional board blueprint after the map. Both seats see the same public survey and rule digest before readiness. Every report carries the 64-bit public survey stamp, including updates that omit the plan fields. The reader checks it against the generated terrain before publishing the report. A matching field list alone is insufficient. Only two players occupy a board. The helper draws one eligible pair of homelands privately. A participant identity contains a team, faction and controller. Feature flags are 0 for unseen, 1 for seen, 3 for a visible living hostile relay and 5 for a living relay supplying authorized sight. Relay ownership stays private. Unseen relays carry no health. Only visible groves may carry clearing progress. The public survey names the available districts. Each start remains private until disclosed by the match rules. Before committing, each player may reposition their HQ and crew on connected ground inside their own starting district. Movement into other territory starts after commitment. A conflicting footprint produces one shared conflict signal while each proposal stays private. Invitations grant access to a seat. Human matches lock the rules. Solo inspection supports pause, step and live tuning.

The [wire format](../Assets/Link/DuelLink.cs) accepts one physical Ridge report. The map byte is `0xD0 | Arena.Ridge`. After the contact count, even a quiet report carries the Patrol [aiming revision and geometry identity](../Assets/Core/RidgeScale.cs) followed by launch speed. Both peers must agree on geometry. Speed stays fixed for the session. Sighting and event cursors use 64 bits. Each event carries its outcome, observed phase and launch link. Only a launch carries a bore direction. A positive link can refer to a launch before the retained history. Within the retained window it must identify a launch that has yet to end. A confirmed zero hull hit differs from repair, a miss and a damaging hit. It does not establish a deflection or component failure. A hidden shooter supplies no launch point or bearing.

A woodland feature carries 16-bit health, a seen flag and 16-bit work remaining. Only a seen, standing grove can report work. Two 16-bit counts each precede their own list of known cuts or visible work. They share a limit of 65,535 rows. Each row carries 32-bit X, Y and width in millimetres. Only pending work adds 32-bit ticks remaining. A seat can see work at a visible cut or work face. The packet omits the work face and future path. Forest cues carry a sector code and a friendly receiver ID, without identifying a hidden source.

The top two bits of the contact detail flags and the [event outcome byte](../Assets/Core/MatchState.cs) identify broken or repaired Guard supports. Bit 6 is port and bit 7 is starboard. A Guard contact can carry both failures. A `BraceHit` or `BraceRepair` names exactly one side, with zero hull damage and zero HP restored. An observed support hit can outlive its visible target. Support service follows the same disclosure rules as hull repair. Validate the side, outcome and known endpoints together.

The authority advances at `Duel.Rate` (30 fixed ticks per simulation second). After both seats commit, victory requires elimination of all completed enemy HQs, depots and towers, or a concession. Simultaneous elimination or mutual incapacity can draw. There is no clock or score victory. A northern support facility does not keep a defeated seat alive. Stable identities survive changes in array position.

Use the accepted map for bounds, grade and passage geometry. Coordinates are signed millimetres. The planar projection from metres is `x = RidgeLayout.OriginX + round(X * 1000)`, `y = layout.MainY - round(Z * 1000)`. Movement and picking include the survey station. The helper validates a [board blueprint](../Assets/Core/RidgeBoard.cs) or rolls a fresh board. In both cases it checks gameplay readiness before starting a new match. A seat receives the public survey as signed 32-bit fields. Every reach reports its near and far landing latitudes separately. The public survey fixes both longitudes and the order of the reaches. Public bridges retain their original footings. A field project needs a valid pair on a surveyed reach and an available permit. Installation fixes both footings even after a breach. The owner sees reserved work. Opponents see a started project only with sight of both the site and builder, with no work totals or remaining progress. A survey carries public land. Private occupation, unseen work and unobserved collapses stay out of an opponent’s report.

The local AI observer runs separately from the network host. It presents an unrestricted view or either seat’s filtered report. Each AI receives only its own pre-decision view on every fixed turn. Observer speed and camera selection have no effect on its orders.

Each peer first confirms the capacity profile, order limit and report format. Each live command carries an epoch, an issuer sequence number and a [26-byte directive](../Assets/Core/MatchDirective.cs). Use the session epoch except for initial heartbeats while validating the first report, as described below. Sequence zero is reserved for heartbeats. The directive carries the action byte, three signed 32-bit values (`Unit`, `X`, `Y`), a 32-bit bearing in tenths of a degree, one flag byte and two more signed 32-bit values (`X2`, `Y2`). A bearing ranges from 0 to 3599. Unused extensions stay zero. The connection determines ownership. The server validates the order against the current world and each seat gets a filtered view. Orders, reservations, grid choices and research remain private.

Eligible formation marches share a command frame in pairs. Each member retains its own sequence, resolved destination, acceptance or refusal, retry and replay entry. The host charges both decisions to the normal budget. Owner reports use 32-bit counts for residents and maintained production. An acknowledged seat snapshot can serve as the base for a smaller change report. A missing base requires a complete report.

The [active rules and capacity profile](../Tools/Scale.md#limits) determine the mobile, site and combined limits for each seat. Passengers and paid reservations count toward mobile capacity. The [report reader](../Assets/Link/DuelLink.cs) checks the applicable contact and site budgets. The wire reserves one extra order for Resume beyond the shared plan budget defined by [RidgeCapacity](../Assets/Core/RidgeCapacity.cs). Each server writer keeps one snapshot in flight and one replaceable update. A full report carries a complete seat view with optional GZip compression. A new view can replace waiting state. Owner-only decisions, ticket updates and visible events remain ordered. A retry uses the original sequence number, so it cannot pay twice. A save waits for all earlier decisions from the requesting seat. Combat and service events have seat-local serials and retain their original visibility. A hidden shooter has no disclosed origin. Repairs carry positive provider and patient IDs, zero damage and no lethal flag. Hull repairs restore 1–100 HP in the 32-bit `Repaired` field. Only the owner receives the work event. Both endpoints retain presentation events younger than 60 ticks. The network reserves two roster bursts plus two flight windows for overlapping launches and effects. See [`BattleEvent.NetworkLimit`](../Assets/Core/DuelTypes.cs). An explicit serial cutoff retires older effects. Gaps outside that cutoff are invalid. A complete seat report carries the current health, stock, roster and result even when cues expire. Decisions and ticket transitions have their own ordered budget. Each client can hold two [order windows](../Assets/Link/DuelOrders.cs) of unread command decisions. Each window holds twice the wire order reserve. Admission reserves space for outstanding orders, jobs and routes before accepting more input. Reading receipts restores capacity.

On a compressed link, a heartbeat acknowledges the last validated report revision in the high and low words `X` and `Y`. A zero revision with the session epoch requests a full report. While the client validates its first report, it sends heartbeats with both epoch and revision zero. These keep the connection alive without changing the acknowledgement. The host rejects any nonzero revision sent with epoch zero. A replaceable update may refer to an acknowledged, same-size view on that connection. The patch names its epoch, seat, base and revision distance. Each end retains up to four reports by default within one maximum report of history. The connecting client sets `referenceFrames` from 1 through the independent refresh interval (30 reports) and `patchPercent` from 0 to 100 (default 50). Zero disables change reports. Both controls apply to the next connection. The link skips full compression when the ranges and acknowledgement fit the negotiated share of the last full frame. A decision, new effect, final result, size change, missing acknowledgement or periodic refresh forces a full report. A receiver missing the named reference keeps its last validated view and requests a full state. No acknowledgement consumes an order number, decision slot or simulation input.

This prototype is for trusted LAN testing. Invitations travel in clear text and the local process owner can see them. There is no public matchmaking, encryption or reconnect. A silent peer can time out. A disconnect concedes while the host remains alive. Closing the host shuts down its helper.

## Rescue transport

For rescue only, use `--stdio` with both streams redirected by the parent.

## Who controls the simulation

The helper owns a fresh `Drill`, the fixed clock and order validation. The client
starts from the same rules at tick zero. Its main thread calls `Submit` on input
and `Pump` each frame, including while paused. Only `Pump` advances this replica.
The offline path uses the same `Drill.Accept` and `Drill.Step` directly.

The two processes exchange a version marker and use binary standard streams.
The parent sends startup rules once, followed by length-prefixed orders. The
helper replies in execution order.

| Reply | Client action |
| --- | --- |
| Advance | Call `Step` once. Only the server clock can issue this reply. |
| Accepted | Apply the echoed order. Only then publish `OrderAccepted` to the player interface. |
| Rejected | Count the invalid order and preserve state. No route details are returned. |
| Checkpoint | Compare the tick and state digest. End replication on divergence. |

The return value of `Submit` indicates whether the request entered the local queue.
Only an accepted order can show a confirmation. The first checkpoint establishes readiness. Periodic checks continue during
pause. A pause transition or a tick change within an order triggers an extra
check. Pipe order survives resets, so the client never infers elapsed simulation
steps by subtracting tick numbers. A valid request with an illegal move receives
a rejection. Corrupt framing or a stalled stream ends the session.

Call `Dispose` when switching modes or quitting. The input pipe closes on
shutdown or parent exit. Only a stalled child spawned by this link is eligible
for forced shutdown. This mode opens no network listener.

This local prototype trusts both processes. The replica has full simulation
state for deterministic replay. Keep private state and digest values out of
player-facing views. The multiplayer path uses separate server-filtered views.
