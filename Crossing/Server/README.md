# The Crossing local server

Build the Apple Silicon helper from the repository root with
[`Crossing/Tools/host.sh`](../Tools/host.sh) outside timing runs. This selects
static archives for the installed SDK and checks the resulting binary for
Homebrew dependencies. The executable is `Crossing/Builds/Host/CrossingServer`.
Launch the session from the game. The match desk launches the helper in one of two TCP modes. The rescue exercise still uses its original pipe protocol.

## Match authority

`--duel ADDRESS PORT TOKEN MAP` waits for two human clients. `--bot ADDRESS PORT TOKEN MAP` binds loopback for one player and one AI. Use a private IPv4 address and port 0 for an ephemeral port. The helper prints `READY PORT`. Use `2` for `MAP`. The helper accepts Ridge only. The token is 32 lowercase hexadecimal characters, fresh for each game. The UI handles this setup and restricts join links to private or loopback addresses.

Use matching DL31 peers. Rebuild both players and the helper together. In a seat report the contact count immediately follows the map byte. A player report identifies each uninterrupted sighting of a rival. Reacquisition starts new motion and cue history even when intermediate reports were replaced. Before assigning a seat the helper checks the wire version, limits and physical catalogue fingerprint. Visual fits can differ. Pass the canonical Ridge rules snapshot and optional board blueprint after the map. Both seats see the same public survey and rule digest before readiness. Only two players occupy a board. The helper draws starting proposals privately. Each player may reposition their HQ and crew before committing. A conflicting footprint produces one shared conflict signal while each proposal stays private. Invitations grant access to a seat. Human matches lock the rules. Solo inspection supports pause, step and live tuning.

The [wire format](../Assets/Link/DuelLink.cs) identifies the combat rules even on a quiet report. In the map byte, `0x80` marks a scaled world and `0x40` marks District combat. District requires a scaled world. Keep one ruleset throughout a match. Original events retain their original width. A District event adds an outcome byte. A confirmed zero hull hit differs from repair, a miss and a damaging hit. It does not establish a deflection or component failure. A hidden shooter supplies no launch point or bearing.

The authority advances at `Duel.Rate` (30 fixed ticks per simulation second). After both seats commit, victory requires elimination of all completed enemy HQs, depots and towers, or a concession. Simultaneous elimination or mutual incapacity can draw. There is no clock or score victory. A northern support facility does not keep a defeated seat alive. Stable identities survive changes in array position.

Use the accepted map for bounds, grade and passage geometry. Coordinates are signed millimetres. The planar projection from metres is `x = RidgeLayout.OriginX + round(X * 1000)`, `y = layout.MainY - round(Z * 1000)`. Movement and picking include the survey station. New coastal surveys default to [v13](../Assets/Core/RidgeCoast.cs). Request v14 relief explicitly or reroll a v14 template. The [v15 headland pilot](../Tests/SCENARIOS.md#compare-surveys-and-combat-rules) uses a separate coastal survey. Rerolling its coastal template keeps v15. Removing the coast yields v14 inland relief. Restoring the coast in the same edit brings back v15. Reopening the saved inland map and adding a coast yields v14. Preserve each saved survey’s [board version](../Assets/Core/RidgeBoard.cs) and geometry. Contemporary field bridges use two selected bank endpoints. Standard rules permit up to 27 outer spans, subject to space, terrain and occupancy. A survey carries public land. Private occupation, unseen work and unobserved collapses stay out of an opponent’s report.

The local AI observer runs separately from the network host. It presents an unrestricted view or either seat’s filtered report. Each AI receives only its own pre-decision view on every fixed turn. Observer speed and camera selection have no effect on its orders.

Each peer first confirms the capacity profile, order limit and report format. A live command carries the session epoch, an issuer sequence number and the [26-byte directive](../Assets/Core/MatchDirective.cs), including a heartbeat. Sequence zero is reserved for heartbeats. The directive carries the action byte, three signed 32-bit values (`Unit`, `X`, `Y`), a 32-bit bearing in tenths of a degree, one flag byte and two more signed 32-bit values (`X2`, `Y2`). A bearing ranges from 0 to 3599. Unused extensions stay zero. Legacy archives retain 13-byte orders. The connection determines ownership. The server validates the order against the current world and each seat gets a filtered view. Orders, reservations, grid choices and research remain private.

Eligible formation marches share a command frame in pairs. Each member retains its own sequence, resolved destination, acceptance or refusal, retry and replay entry. The host charges both decisions to the normal budget. Owner reports use 32-bit counts for residents and maintained production. An acknowledged seat snapshot can serve as the base for a smaller change report. A missing base requires a complete report.

Standard permits 128 mobile units per seat. The installed profile allows up to 500 including passengers and paid reservations, plus 64 structures per seat. A two-seat view supports 1,128 contacts. The wire reserves one extra order for Resume beyond the 1,000 orders in a paused plan of up to eight rows. Each server writer keeps one snapshot in flight and one replaceable update. A full report carries a complete seat view with optional GZip compression. A new view can replace waiting state. Owner-only decisions, ticket updates and visible events remain ordered. A retry uses the original sequence number, so it cannot pay twice. A save waits for all earlier decisions from the requesting seat. Combat and service events have seat-local serials and retain their original visibility. A hidden shooter has no disclosed origin. Repairs have positive worker and patient IDs, zero damage, no lethal flag and 1–100 HP in the final 32-bit `Repaired` field. Only the owner receives the work event. Both endpoints retain up to one full wire roster of presentation events (1,128) younger than 60 ticks. An explicit serial cutoff retires older effects. Gaps outside that cutoff are invalid. A complete seat report carries the current health, stock, roster and result even when cues expire. Decisions and ticket transitions have their own ordered budget. Each client can hold two windows of unread command decisions (four times the wire order reserve, currently 4,004). Admission reserves space for outstanding orders, jobs and routes before accepting more input. Reading receipts restores capacity.

On a compressed link, a heartbeat acknowledges the last validated report revision in the high and low words `X` and `Y`. Zero requests a full report. A replaceable update may refer to an acknowledged, same-size view on that connection. The patch names its epoch, seat, base and revision distance. Each end retains up to four reports by default within one maximum report of history. The connecting client sets `referenceFrames` from 1 through the independent refresh interval (30 reports) and `patchPercent` from 0 to 100 (default 50). Zero disables change reports. Both controls apply to the next connection. The link skips full compression when the ranges and acknowledgement fit the negotiated share of the last full frame. A decision, new effect, final result, size change, missing acknowledgement or periodic refresh forces a full report. A receiver missing the named reference keeps its last validated view and requests a full state. No acknowledgement consumes an order number, decision slot or simulation input.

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
