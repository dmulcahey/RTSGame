# Physical event definition

Extend the [shared asset contract](../../crossing-atlas-mesh/references/production-contract.md) with one record per effect variant before authoring. Use the [tool index](../../../../Crossing/Tools/Atlas/README.md) for supported input formats. Link existing authoritative values rather than copying changeable rules. Keep a measured observation separate from the expected value.

| Field | Required content |
|---|---|
| Trigger | Gameplay event, event serial, tick, actor and target IDs, or displacement and distance threshold. Record which report supplies each field. |
| Physical source | Body, actual socket or wetted section, owning transform, local and world position, axes, orientation, units and bounds. |
| Motion | Direction, magnitude and units, inherited source velocity, ejection velocity, receiver motion, spread and environmental forces. |
| Time | Clock, start, latency, attachment interval, emission duration, maximum lifetime, last possible death and random seed including reset policy. |
| Environment | Receiver and surface type, contact plane, occlusion, depth source, water level, light response, weather and drift where relevant. |
| Visibility | Which observer may see source, path, target and residual history at each state. Include sight loss, owner change and redacted fields. |
| Termination | Natural stop, interruption, disappearance, pool release, clearing of particles, trails, lights and bookkeeping, and conditions for reactivation. |

For each field distinguish gameplay authority from visual interpretation. Derive simulation input from the actual authorized report. Do not invent an invisible shooter to point a visible hit. A plate can set a crest's profile or an impact's footprint without prescribing speed, damage or weapon range. Record inferred timing explicitly. Name the action, decisive views, identity cues and independently testable onset, coverage, contact, decay and recovery criteria at both play and inspection distance.

Follow the event from its report or hull displacement through the production socket, emitter, shader and receiver. Begin with [RidgeEffects](../../../../Crossing/Assets/Client/RidgeEffects.cs), [RidgeImpulses](../../../../Crossing/Assets/Client/RidgeImpulses.cs) and [RidgeWake](../../../../Crossing/Assets/Client/RidgeWake.cs) as applicable. A wake advances through the production displacement and time path. Stepping the particle system alone cannot verify new births or report visibility.
