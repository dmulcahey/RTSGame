# The Crossing local server

Build the Apple Silicon helper from the repository root with
[`Crossing/Tools/host.sh`](../Tools/host.sh) outside timing runs. This selects
static archives for the installed SDK and checks the resulting binary for
Homebrew dependencies. The executable is `Crossing/Builds/Host/CrossingServer`.
Launch the session from the game. The helper
expects `--stdio` with both streams redirected by its parent.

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
for forced shutdown. The helper opens no network listener.

This local prototype trusts both processes. The replica has full simulation
state for deterministic replay. Keep private state and digest values out of
player-facing views. Remote competitive sessions would need separate visibility
filtering at the server.
