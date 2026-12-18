# The Crossing local server

Build the Apple Silicon helper from the repository root with
[`Crossing/Tools/host.sh`](../Tools/host.sh) outside timing runs. This selects
static archives for the installed SDK and checks the resulting binary for
Homebrew dependencies. The executable is `Crossing/Builds/Host/CrossingServer`.
Launch the session from the game. The match desk launches the helper in one of two TCP modes. The rescue exercise still uses its original pipe protocol.

## Match authority

`--duel ADDRESS PORT TOKEN MAP` waits for two human clients. `--bot ADDRESS PORT TOKEN MAP` binds loopback for one player and one AI. Use a private IPv4 address and port 0 for an ephemeral port. The helper prints `READY PORT`. Map 2 is Ridge. Maps 0 and 1 are the internal Narrows and Divide tests. The token is 32 lowercase hexadecimal characters, fresh for each game. The UI handles this setup and restricts join links to private or loopback addresses.

Use matching DUL6 clients. The optional final Ridge argument is a versioned canonical rules snapshot validated by `RidgeConfig` before the lobby is opened. A malformed preset fails startup. Each seat sees the same effective values and digest before readiness. Human matches lock the settings. Only the solo host can pause, step or tune live settings. A shared invite grants no administrative rights.

The authority runs at 30 ticks per simulation second. Both seats must commit before tick one. No elapsed time or earned score ends a Ridge match. Losing all completed structures ends the match after the volley. Simultaneous elimination draws. Each seat starts with an HQ, a lead and a configurable number of workers and guards. Contact IDs survive changes in array position and are never reused. Positions and distances use signed millimetres. World metres convert via `x = round((X + 6) * 1000)` and `y = round((4 - Z) * 1000)`. Water, site reservations and obstacles constrain movement inside the envelope x −49000 to 61000 and y −30000 to 12000.

Each order carries an action and three signed 32-bit integers. The connection determines ownership. The server validates movement, sight, resource transfers, purchases, combat and repairs. Both AI and player clients see filtered views. The separate lab retains its own opening choices and objectives.

Each peer can queue 128 outgoing orders and sends idle heartbeats. Each server writer has one snapshot in flight and room for one replaceable update. Combat and service records have seat-local serials and retain their original visibility. Damage is positive and a hidden shooter has no disclosed origin. A paid repair has a positive worker and patient ID, zero damage, no lethal flag and 1–100 HP in the final 32-bit `Repaired` field. Only the owner receives the work event. Both endpoints retain up to 1,024 pending records independently of replaceable snapshots. Exceeding that bound disconnects the peer explicitly.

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
