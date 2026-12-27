#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Crossing
{
    // Only an instant shot exposes a line. A travelling round can show
    // its last reported position, never a forecast or a client-side hit.
    internal sealed partial class RidgeEffects : IDisposable
    {
        private const float Exposure = .105f;
        private const int FreshTicks = 9;

        // One response spends one particle on the point of contact. The rest
        // leave that point under the stock emitter's cone, gravity and fade.
        // Diameters are in metres. The renderer caps their close-up coverage.
        private readonly struct Response
        {
            internal readonly int Count;
            internal readonly float Diameter, Spin;
            internal readonly Color Contact, Ejecta;

            internal Response(int count, float diameter, Color contact, Color ejecta, float spin = 0)
            {
                Count = count;
                Diameter = diameter;
                Contact = contact;
                Ejecta = ejecta;
                Spin = spin;
            }

            internal Response Resize(int count, float diameter) => new(count, diameter, Contact, Ejecta, Spin);
        }

        private static readonly Response
            Splinters = new(7, .12f, new Color(.83f, .66f, .38f), new Color(.63f, .49f, .27f), 242),
            Branches = new(26, .22f, new Color(.84f, .68f, .41f), new Color(.44f, .51f, .24f), -180),
            ShortCircuit = new(7, .17f, new Color(.86f, .95f, 1), new Color(1, .66f, .24f)),
            RelayFailure = ShortCircuit.Resize(26, .26f),
            Listening = new(3, .07f, new Color(.68f, .92f, 1), new Color(.35f, .85f, 1)),
            Jamming = new(10, .10f, new Color(1, .78f, .40f), new Color(1, .48f, .08f)),
            Mist = new(4, 0, Color.clear, new Color(.70f, .78f, .80f)),
            Vapour = new(6, 0, Color.clear, new Color(.32f, .37f, .41f)),
            Exhaust = new(4, 0, Color.clear, new Color(.40f, .34f, .29f)),
            Soot = new(6, 0, Color.clear, new Color(.10f, .094f, .085f));

        private readonly RidgeField field;
        private readonly Transform desk, root;
        private readonly Material ink, contact;
        private readonly Material glints = new Material(Resources.Load<Shader>("RidgeImpulse"));
        private const int Works = RidgeCapacity.Render.SiteCapacity;
        private readonly List<ParticleSystem> particles = new(4 + Works);
        private readonly List<ParticleSystemRenderer> heldBounds = new(4);
        private readonly ParticleSystem muzzle, impact, fracture, weld;
        private ParticleSystem? rounds;
        private readonly FlightMarks travel = new();
        private readonly Dictionary<int, (ParticleSystem Emitter,int Next)> smoke = new(Works);
        private readonly Stack<ParticleSystem> unused = new(Works);
        private readonly List<int> expired = new(Works);
        private readonly LineRenderer[] lines;
        private readonly TracePool shots;
        private readonly TraceBatch? batch;
        private readonly HashSet<int> continuous = new(), emitters = new(), struck = new();
        private ParticleSystem.Particle[]? cueSamples;
        private float lastTrace;
        private const int LightCount = 4;
        private readonly Light[] flashes = new Light[LightCount];
        private readonly int[] lit = new int[LightCount];
        private readonly (RidgeActorKey Actor, Gun Gun, float Until)[] bores = new (RidgeActorKey, Gun, float)[LightCount];
        private readonly float[] coverage = new float[LightCount];
        internal const int VoicesPerClass = 2, NearbyVoice = -2, FullVoices = -1;
        private const float VoiceSpacing = 5; // metres shared by near suppression and the listener's terrain probes
        private readonly AudioSource[] voices;
        private readonly VoiceSet playing;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
        private WatchCombatAudio? watchAudio;
#endif
        private readonly AudioClip[] clips;
        private AudioClip? railReport, heavyReport, contactReport;
        private AudioSource? controls;
        private EventCursor cursor;
        private readonly RidgeIncidents incidents = new();

        internal RidgeIncidents.Read Incidents(DuelView view) =>
            previous != null && ReferenceEquals(previous, view) ? new RidgeIncidents.Read(incidents) : default;

        internal bool TryImpact(DuelView view, out OwnImpact result)
        {
            if (Incidents(view).TryTop(out var front) && front.Impact.Visible(view))
            {
                result = front.Impact;
                return true;
            }
            result = default;
            return false;
        }
        private DuelView? previous => cursor.Previous;
        private long serial => cursor.Serial;
        private int level;
        private bool audible, paused;
        private float elapsed;

        private int Detail => field.EffectsDetail;

        internal RidgeEffects(Transform parent, RidgeField field)
        {
            this.field = field;
            desk = parent;
            bool batched = true;
#if CROSSING_DIAGNOSTICS
            batched = Array.IndexOf(Environment.GetCommandLineArgs(), "-ridgeLineTracers") < 0;
#endif
            lines = batched ? Array.Empty<LineRenderer>() : new LineRenderer[BattleEvent.Limit];
            // Only fresh, authorized fire can draw over the screen-space
            // shroud. Keep service arcs, smoke, fractures and wakes separate.
            ink = new Material(glints);
            ink.SetFloat("_Ribbon", 1);
            contact = new Material(glints);
            root = new GameObject("Ridge | observed fire") { layer = 8 }.transform;
            root.SetParent(parent, false);
            muzzle = Emitter("Discharge", arc: 14, duration: .096f, speed: 3.7f, size: .048f,
                             gravity: 0, stretch: .023f, screenLimit: .034f);
            impact = Emitter("Armour chips", arc: 51, duration: .29f, speed: 3.4f, size: .054f,
                             gravity: 1, stretch: 0, screenLimit: .037f);
            muzzle.GetComponent<ParticleSystemRenderer>().sharedMaterial = contact;
            impact.GetComponent<ParticleSystemRenderer>().sharedMaterial = contact;
            fracture = Emitter("Hull failure", arc: 79, duration: .61f, speed: 4.7f, size: .088f,
                               gravity: 1, stretch: 0, screenLimit: .047f);
            weld = Emitter("Service arc", arc: 41, duration: .185f, speed: 1.47f, size: .023f,
                           gravity: 1, stretch: .026f, screenLimit: .021f);
            level = Detail;

            if (AudioSettings.outputSampleRate <= 0)
            {
                clips = Array.Empty<AudioClip>();
                voices = Array.Empty<AudioSource>();
            }
            else (clips, voices) = Audio();
            playing = new VoiceSet(voices.Length, slot =>
            {
                voices[slot].Stop();
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                watchAudio?.Released(voices[slot]);
#endif
            });
            shots = new TracePool(batched);
            try { if (batched) batch = new TraceBatch(); }
            catch { shots.Dispose(); throw; }
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            Debug.Log("Ridge trace mesh " + (batch != null));
#endif
        }

        private (AudioClip[], AudioSource[]) Audio()
        {
            var clips = new[]
            {
                FieldSounds.Signal("Discharge", .14f, .009f, .041f, 167, 106, 72),
                FieldSounds.Signal("Armour", .092f, .004f, .028f, 1439, 781, 283),
                FieldSounds.Signal("Fracture", .195f, .021f, .083f, 391, 84, 56, 131)
            };
            // Additional samples share the discharge pair and the original
            // peak and duration. They cannot take a loss or impact slot.
            railReport = FieldSounds.Signal("Rail discharge", .14f, .009f, .041f, 837, 469, 109);
            heavyReport = FieldSounds.Signal("Heavy discharge", .14f, .009f, .041f, 108, 67, 43);
            // A short dry tap for a confirmed contact without hull loss.
            // Use an existing impact voice, leaving the loss pair reserved.
            contactReport = FieldSounds.Signal("Surface contact", .057f, .003f, .011f, 514, 236);
            // Two voices per class. A massed volley cannot consume the voices
            // reserved for losses or outrank the desk's order acknowledgements.
            var voices = new AudioSource[clips.Length * VoicesPerClass];
            for (int i = 0; i < voices.Length; i++)
            {
                var source = Child("Report").AddComponent<AudioSource>();
                source.playOnAwake = false;
                source.spatialBlend = 0;
                source.priority = i / VoicesPerClass == 2 ? 140 : 180;
                source.clip = clips[i / VoicesPerClass];
                voices[i] = source;
            }
            return (clips, voices);
        }

        private GameObject Child(string label)
        {
            var item = new GameObject(label) { layer = 8 };
            item.transform.SetParent(root, false);
            return item;
        }

        private void Configure(Renderer renderer)
        {
            renderer.sharedMaterial = ink;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
        }

        private ParticleSystem Emitter(string label, float arc, float duration, float speed, float size,
            float gravity, float stretch, float screenLimit, bool plume = false)
        {
            var system = Child(label).AddComponent<ParticleSystem>();
            system.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = system.main;
            main.playOnAwake = false;
            main.loop = true;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate;
            main.useUnscaledTime = true;
            main.gravityModifier = gravity;
            main.maxParticles = plume ? 128 : BurstCapacity;
            main.startLifetime = new ParticleSystem.MinMaxCurve(duration * .55f, duration);
            main.startSpeed = new ParticleSystem.MinMaxCurve(speed * .4f, speed);
            main.startSize = new ParticleSystem.MinMaxCurve(size * .41f, size);
            var emission = system.emission;
            emission.enabled = false;
            var shape = system.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.radius = plume ? .026f : .012f;
            shape.angle = arc;
            var shrink = system.sizeOverLifetime;
            shrink.enabled = true;
            shrink.size = new ParticleSystem.MinMaxCurve(1, plume
                ? AnimationCurve.EaseInOut(0, .36f, 1, 1.48f)
                : AnimationCurve.EaseInOut(0, 1, 1, .24f));
            // Keep the luminous centre for the opening frames. The subsequent
            // falloff also removes chips held at the minimum screen diameter.
            var gradient = new Gradient();
            gradient.SetKeys(new[] { new GradientColorKey(Color.white, 0), new GradientColorKey(Color.gray, 1) },
                new[] { new GradientAlphaKey(plume ? .19f : 1, 0),
                        new GradientAlphaKey(plume ? .12f : .91f, .39f), new GradientAlphaKey(0, 1) });
            var fade = system.colorOverLifetime;
            fade.enabled = true;
            fade.color = new ParticleSystem.MinMaxGradient(gradient);
            var renderer = system.GetComponent<ParticleSystemRenderer>();
            Configure(renderer);
            renderer.sharedMaterial = glints;
            // Chips and larger sections must roll in flight. Sparks still
            // stretch along their own velocity, including in the river lens.
            renderer.renderMode = stretch == 0 ? ParticleSystemRenderMode.Billboard : ParticleSystemRenderMode.Stretch;
            if (stretch != 0)
            {
                // The broadside and head-on pressure core both have area.
                renderer.freeformStretching = true;
                renderer.rotateWithStretchDirection = true;
            }
            if (stretch == 0 && !plume) main.startRotation = new ParticleSystem.MinMaxCurve(-Mathf.PI, Mathf.PI);
            renderer.lengthScale = 1;
            renderer.velocityScale = stretch;
            renderer.minParticleSize = plume ? .0009f : .00135f;
            renderer.maxParticleSize = screenLimit;
            renderer.SetActiveVertexStreams(ImpulseStreams);
            StartEmitter(system, particles.Count);
            particles.Add(system);
            return system;
        }

        private void StartEmitter(ParticleSystem system, int index)
        {
            // Pool scatter repeats for the same event history. Per-particle
            // seeds still carry the actual contact or site IDs.
            system.randomSeed = (uint)index + 1;
            system.Play(false);
            if (paused || ReferenceEquals(system, rounds)) system.Pause(false);
        }

        // ParticleSystem handles normal play. Freeze the short exposures with
        // the particles in the solo inspector. Only a real step advances them.
        private float Advance(DuelView view, bool playbackPaused)
        {
            // Scrubbing and pausing Watch freeze the local presentation even
            // when the recorded match itself ran continuously.
            bool hold = playbackPaused || (view.Paused && view.Winner < 0);
            float step = previous == null ? 0 : Mathf.Min(2, (view.Tick - previous.Tick) / (float)Duel.Rate);
            if (!hold && paused) ReleaseBounds();
            if (hold != paused || hold && step > 0)
            {
                foreach (var system in particles)
                {
                    if (ReferenceEquals(system, rounds)) continue; // Explicit event positions only.
                    if (!hold) system.Play(false);
                    else if (paused && step > 0) system.Simulate(step, false, false, false);
                    else system.Pause(false);
                }
            }
            paused = hold;
            elapsed += hold ? step : Time.unscaledDeltaTime;
            return elapsed;
        }

        // As with RidgeWake.Drop, an explicit Emit can resume a paused
        // Shuriken system after Simulate. Latch once after the entire report,
        // including work, smoke and site births, never once per fragment.
        private void HoldBursts()
        {
            if (!paused && (rounds == null || rounds.particleCount == 0 && heldBounds.Count == 0)) return;
            ReleaseBounds();
            foreach (var system in particles)
            {
                if (!paused && !ReferenceEquals(system, rounds)) continue;
                system.Pause(false);
                if (system.particleCount == 0) continue;
                // A first world-space burst can appear several hundred metres
                // from the previous bounds. A frozen emitter has no automatic
                // simulation pass to refresh them. Enclose just its live marks.
                cueSamples ??= new ParticleSystem.Particle[BurstCapacity];
                int count = system.GetParticles(cueSamples);
                if (count == 0) continue;
                var area = new Bounds(cueSamples[0].position, Vector3.zero);
                float radius = .5f;
                for (int i = 0; i < count; i++)
                {
                    area.Encapsulate(cueSamples[i].position);
                    radius = Mathf.Max(radius, cueSamples[i].startSize);
                }
                area.Expand(radius * 2);
                var renderer = system.GetComponent<ParticleSystemRenderer>();
                renderer.bounds = area;
                heldBounds.Add(renderer);
            }
        }

        private void ReleaseBounds()
        {
            foreach (var renderer in heldBounds) renderer.ResetBounds();
            heldBounds.Clear();
        }

        // One cursor per presentation. Reading the authorized report never
        // advances transport, surface wear, replay, or another lens's reader.
        internal struct EventCursor
        {
            internal DuelView? Previous { get; private set; }
            internal long Serial { get; private set; }
            internal long Retired { get; private set; }

            internal void Cut(long through)
            {
                Previous = null;
                Serial = through;
                Retired = 0;
            }

            // Call before advancing even a paused effects clock. A discontinuity
            // starts at the destination, with no births from the intervening tail.
            internal bool Begin(DuelView view)
            {
                bool cut = Previous != null && (!RidgeSelection.SameSession(Previous, view) ||
                    view.CombatRules != Previous.CombatRules || view.EventSerial < Previous.EventSerial);
                if (cut) Cut(view.EventSerial);
                if (view.EffectsThrough <= Retired) return cut;
                Previous = null;
                Retired = view.EffectsThrough;
                Serial = Math.Max(Serial, Retired);
                return true;
            }

            internal Receipt Unread(DuelView view, int window) => new(view, Serial, window);
            internal void Accept(in Receipt receipt)
            {
                Previous = receipt.View;
                Serial = receipt.Serial;
            }
        }

        // Borrow the ordered suffix, without copying a seat's retained history.
        // LastContacts peeks through this same filter before an outgoing kit is
        // reused. Only Present accepts the receipt, including muted/stale rows.
        internal ref struct Receipt
        {
            internal readonly DuelView View;
            private readonly int window;
            private int next;
            internal long Serial { get; private set; }
            internal Receipt(DuelView view, long after, int window)
            {
                View = view;
                this.window = window;
                Serial = Math.Max(after, view.EffectsThrough);
                next = 0;
                int lo = 0, hi = view.Events.Length;
                if (Serial >= view.EventSerial) lo = hi;
                while (lo < hi)
                {
                    int mid = lo + (hi - lo) / 2;
                    if (view.Events[mid].Serial <= Serial) lo = mid + 1;
                    else hi = mid;
                }
                next = lo;
            }

            internal bool Read(out BattleEvent action) => Read(out action, out _);

            internal bool Read(out BattleEvent action, out int row)
            {
                while (next < View.Events.Length)
                {
                    action = View.Events[next++];
                    if (action.Serial > View.EventSerial || action.Tick > View.Tick) break;
                    if (action.Serial <= Serial) continue;
                    Serial = action.Serial;
                    if (action.Tick >= 0 && View.Tick - action.Tick <= window && action.ValidPayload(View.CombatRules))
                    {
                        row = next - 1;
                        return true;
                    }
                }
                next = View.Events.Length;
                row = -1;
                action = default;
                return false;
            }
        }

        internal void CutView(long through)
        {
            Clear(through);
            // Clear removes live marks but retains the native cone sequence.
            // A seek or viewpoint cut starts a new, independent observation.
            for (int i = 0; i < particles.Count; i++)
            {
                var system = particles[i];
                system.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
                StartEmitter(system, i);
            }
        }

        // Built once by the existing motion traversal. Preserve publication
        // order within each pass, including sites interleaved with workers.
        // The frame owns these lists until its next observation or cut.
        internal sealed class WorkSet
        {
            internal readonly List<Contact> Scouts = new(), Candidates = new(), Active = new(), Smoke = new();
            internal readonly List<Contact> Repairing = new();
            internal bool Service { get; private set; }

            internal void Clear()
            {
                Scouts.Clear();
                Active.Clear();
                Candidates.Clear();
                Smoke.Clear();
                Repairing.Clear();
                Service = false;
            }

            // ReportGroups already excluded casualties. A smoke vent can
            // remain visible without access to the building's private work.
            internal void Add(DuelView view, Contact actor, bool mobile)
            {
                if (mobile && actor.Kind is not (Hull.Worker or Hull.Scout or Hull.Sluice or Hull.Sifter or Hull.Thimble))
                    return;
                if (!mobile && Smoking(actor)) Smoke.Add(actor);
                if (actor.Kind == Hull.Scout)
                {
                    // An enemy scout can be the visible end of an observed jam.
                    if (view.Reports(actor))
                    {
                        if (actor.State != Work.Idle) return;
                        Scouts.Add(actor);
                    }
                }
                else if (!view.Reports(actor)) return;
                Candidates.Add(actor);
                // Empty carriers can still close a queued handoff. Leave them
                // in the ordered candidates, but visit only active rows until
                // a delivery was credited or a fitting has a ready receipt.
                if (!mobile || actor.Kind == Hull.Scout ||
                    actor.Cargo == 0 && actor.WorkTicks > 0 && actor.State is Work.Gather or Work.Salvage ||
                    actor.Kind == Hull.Worker && actor.State == Work.Return && actor.Cargo > 0 && actor.Scrap == 0)
                    Active.Add(actor);
                if (actor.Kind != Hull.Worker) return;
                if (actor.ResupplyId > 0 || actor.Capturing) Service = true;
                if (actor.State == Work.Repair && actor.WorkTicks > 0 && actor.RepairId > 0)
                    Repairing.Add(actor);
            }

            internal List<Contact> Actions(in DeliveryCredit credit, bool ready) =>
                ready || credit.Any ? Candidates : Active;

            internal static WorkSet Read(DuelView view, RidgeMotion motion)
            {
                if (ReferenceEquals(motion.Frame.Report, view)) return motion.Groups.Effects;
                // Detached or incomplete frames cannot borrow another viewer's
                // groups. Use only this publication, including an empty one.
                var local = new WorkSet();
                foreach (var actor in view.Contacts)
                    if (actor.Health > 0) local.Add(view, actor, RidgeStats.Mobile(actor.Kind));
                return local;
            }
        }

        // Compare against the last accepted report, even when it was muted.
        // Crew progress uses the old order, not the order after a handoff.
        internal sealed class WorkHistory
        {
            internal readonly List<Contact> Repairing = new();
            internal bool Service { get; private set; }

            internal void Accept(WorkSet? current)
            {
                Repairing.Clear();
                Service = current != null && current.Service;
                if (current != null) Repairing.AddRange(current.Repairing);
            }
        }
        private readonly WorkHistory workHistory = new();

        // New work and site actions compare two fresh, compatible reports.
        // Cleanup must also see a disclosure change at a frozen tick.
        partial void CullWorkCues(DuelView view, WorkSet work);
        partial void WorkCues(DuelView before, DuelView view, WorkSet work);
        partial void InfrastructureCues(DuelView before, DuelView view);
        partial void InfrastructureView(DuelView view);
        partial void ClearWorkCues();
        partial void ClearInfrastructureCues();

        private int window = FreshTicks;
        internal void Present(DuelView? view, RidgeMotion motion, int speed, bool playbackPaused)
        {
            window = Math.Min(BattleEvent.PresentationTicks, (FreshTicks*speed+RidgeWatch.Scale-1)/RidgeWatch.Scale);
            if (view == null || view.Map != Arena.Ridge)
            {
                if (previous != null || serial != 0) Clear();
                return;
            }
            if (cursor.Begin(view)) Retire();
            if (previous == null || previous.Layout.WorldScale != view.Layout.WorldScale)
            {
                // The impulse shader retains LEqual against actual geometry.
                // Neither the sight texture nor the observer's history changes.
                ink.renderQueue = contact.renderQueue = view.Layout.WorldScale ? field.Survey.ExposureQueue : -1;
            }
            bool changed = level != Detail;
            if (changed)
            {
                level = Detail;
                ClearParticles();
            }
            // DuelDesk adds the listener and control bus after constructing RidgeField.
            if (controls == null)
            {
                controls = desk.GetComponent<AudioSource>();
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                watchAudio = desk.GetComponentInParent<WatchCombatAudio>();
                watchAudio?.BindSlots(voices);
#endif
            }
            bool sound = controls != null && !controls.mute && voices.Length != 0 &&
                ReferenceEquals(motion.Frame.Report, view);
            if (playing.ChangeSession(motion.Frame.Session) || audible && !sound) Silence();
            audible = sound;
            if (sound) RefreshVoices(view, motion);
            float now = Advance(view,playbackPaused);
            bool advancing = !paused || view.Tick != previous?.Tick;
            bool checkSight = view != previous && (now < lastTrace || emitters.Count != 0 || struck.Count != 0);
            if (checkSight) CullContacts(view);
            var live = shots.Live;
            for (int i = 0; i < shots.Allocated; i++)
            {
                ref readonly var trace = ref live[i];
                if (trace.Until <= 0) continue;
                if (checkSight && trace.Until > now)
                {
                    KeepOwner(view, previous, trace.Source, continuous);
                    if (trace.Target > 0) KeepOwner(view, previous, trace.Target, continuous);
                }
                bool retained = shots.Advance(i, now, advancing, checkSight ? continuous : null);
                if (batch != null) continue;
                if (!retained) lines[i].enabled = false;
                else
                {
                    if (changed) SetExposure(lines[i], trace);
                    if (advancing) Expose(lines[i], trace.Gun, trace.Energy);
                }
            }
            FadeFlashes(view, now, advancing);

            bool refresh = level > 0 && (view != previous || changed);
            var work = refresh || view != previous ? WorkSet.Read(view, motion) : motion.Groups.Effects;
            if (refresh) CullWorkCues(view, work);
            if (previous != null && previous.Tick < view.Tick && view.Tick - previous.Tick <= window &&
                previous.ConfigRevision == view.ConfigRevision && previous.EffectsThrough == view.EffectsThrough)
            {
                if (level > 0)
                {
                    if (workHistory.Service) FieldService(previous, view, work);
                    WorkCues(previous, view, work);
                }
                // Site reports still carry sound when particle detail is off.
                InfrastructureCues(previous, view);
            }
            if (level > 0) InfrastructureView(view);
            if (refresh) Maintenance(view, work);
            if (view == previous)
            {
                if (refresh)
                {
                    PresentTravel(view);
                    HoldBursts();
                }
                // Frozen shots still need a new view-facing submission on a pan.
                DrawTraces();
                return;
            }
            // The observer can drain several ticks at once. Budget by the
            // newly received local stream, never by the global battle state.
            int received = (int)Math.Min(view.Events.Length, Math.Max(1L, view.EventSerial - serial));
            receiptLimit = Math.Max(1, BurstCapacity / Math.Max(1, received));
            // Each seat receives its own increasing serial stream. Consume even
            // stale and muted events once so a repeated history cannot replay them.
            var receipt = cursor.Unread(view, window);
            while (receipt.Read(out var action, out int row))
            {
                if (action.IsRepair)
                {
                    if (level > 0) PaidRepair(view, action);
                }
                else if (action.Phase == RidgeEventPhase.Instant) Emit(view, row, now);
                else if (action.Phase == RidgeEventPhase.Launch) Launch(view, row, now);
                else
                {
                    travel.Read(action);
                    if (action.Phase == RidgeEventPhase.Impact) Emit(view, row, now);
                }
            }
            PresentTravel(view);
            lastContacts.Clear();
            HoldBursts();
            DrawTraces();
            workHistory.Accept(work);
            cursor.Accept(receipt);
            incidents.Publish(view.Tick);
        }

        // A destroyed actor may already be absent. Only look up its size and
        // role by stable ID. Both world positions always come from the event.
        private Contact? Body(DuelView view, int id) =>
            RidgeSelection.Find(view, id) ?? (previous == null ? null : RidgeSelection.Find(previous, id));

        // Work progress and pack handoffs are private. Observers get no
        // extra emitter, inventory hint or lingering mark on rediscovery.
        private void FieldService(DuelView old,DuelView next,WorkSet work)
        {
            foreach (var unit in work.Candidates)
            {
                if (unit.Kind != Hull.Worker) continue;
                if (RidgeSelection.Find(old,unit.Id) is not { } previousCrew || !unit.SameSighting(previousCrew)) continue;
                if(previousCrew.ResupplyId>0 && unit.AmmoPack!=previousCrew.AmmoPack)
                {
                    bool load=unit.AmmoPack>previousCrew.AmmoPack;
                    var receiver=load?unit:RidgeSelection.Find(next,previousCrew.ResupplyId);
                    if (receiver != null && receiver.Seat == unit.Seat && receiver.Health > 0)
                    {
                        // A redirect between samples must not mark the old
                        // recipient. Suppress ambiguous transfers, including
                        // an entire pack fired between two observations.
                        if (load || RidgeSelection.Find(old,receiver.Id) is { } before && receiver.SameSighting(before) &&
                            (receiver.Kind == Hull.Heavy ? receiver.Rounds > before.Rounds :
                                receiver.AmmoPack > before.AmmoPack))
                            Couple(next, unit, receiver, load);
                    }
                }
                if(!unit.Capturing || unit.WorkTicks<=0 || unit.State!=Work.Salvage ||
                    unit.WreckId!=previousCrew.WreckId || !previousCrew.Capturing ||
                    previousCrew.WorkTicks>0 && (unit.WorkTicks>=previousCrew.WorkTicks || next.Tick/5==old.Tick/5)) continue;
                foreach(var wreck in next.Wrecks)
                    if(wreck.Id==unit.WreckId && wreck.Reusable)
                    {
                        Service(next.FactionOf(unit.Seat), field.Ground(wreck.X, wreck.Y) + Vector3.up * .24f,
                            Vector3.up, ActionCue.Fit);
                        break;
                    }
            }
        }

        private ParticleSystem Plume()
        {
            // The URP default particle material is Editor-only. Layer faint,
            // rotating wisps in the same runtime depth-tested material as fire.
            var system = Emitter("Damaged works", arc: 14, duration: 1.65f, speed: 1.45f, size: .49f,
                                 gravity: 0, stretch: 0, screenLimit: .025f, plume: true);
            var main = system.main;
            main.startRotation = new ParticleSystem.MinMaxCurve(0, 2 * Mathf.PI);
            var noise = system.noise;
            noise.enabled = true;
            noise.quality = ParticleSystemNoiseQuality.Low;
            noise.strength = .22f;
            noise.frequency = .55f;
            return system;
        }

        // Fixed tower bearing or the weathered corner of the canopy. This
        // exposed fitting has no dependence on an attacker's position.
        private static Vector3 Vent(DuelView view,Contact target)
        {
            if (RidgeDesigns.Added(target.Kind)) return RidgeSpecialistView.Vent(view,target);
            bool tower=target.Kind==Hull.Tower;
            if(!target.WorldScale)
                return tower ? new Vector3(.34f,2.53f,0) : new Vector3(1.58f,3.625f,-1.27f);
            var fit=new RidgeBuildingFit(view.FactionOf(target.Seat),target.Kind,target.Scale);
            var corner=tower ? new Vector3(fit.Ring*.2f,fit.Bearing,0) :
                new Vector3(fit.Width*.30f,fit.Top,-fit.Depth*.30f);
            return Quaternion.Euler(0,target.Heading*.1f,0)*corner+Vector3.up*RidgeIndustry.PadHeight;
        }

        // Keep both health thresholds inclusive. Mono can widen the
        // intermediate float and put 65 of 100 just above the smoke cutoff.
        internal static bool Smoking(Contact unit) => !RidgeStats.Mobile(unit.Kind) &&
            unit.BuildTicks == 0 && unit.Health > 0 && unit.Maximum > 0 && 100L * unit.Health <= 65L * unit.Maximum;

        internal static bool CriticalSmoke(Contact unit) => 100L * unit.Health <= 30L * unit.Maximum;

        // Retire hidden, healed and destroyed actors before issuing a plume.
        // Rebuilding at the very same point must start with a clean emitter.
        // A brace takes the next paid interval even if the hull also
        // needs service. Until payment there is no awarded support socket.
        // A coalesced refit must not leave a hull weld on its last frame.
        internal static bool HullInterval(DuelView before, Contact target)
        {
            if (target.Health <= 0 || target.BuildTicks != 0 || target.Health >= target.Maximum ||
                target.Detail.DamagedBraces != GuardBrace.None) return false;
            if (target.Kind != Hull.Patrol || before.CombatRules != RidgeCombatRules.Braced) return true;
            var old = RidgeSelection.Find(before, target.Id);
            return old != null && target.SameSighting(old) && old.Detail.DamagedBraces == GuardBrace.None;
        }

        private void Maintenance(DuelView view, WorkSet work)
        {
            expired.Clear();
            foreach (var current in smoke.Keys)
            {
                var body = RidgeSelection.Find(view,current);
                if (body == null || !Smoking(body) || !Continuing(view, previous, body)) expired.Add(current);
            }
            foreach (int id in expired)
            {
                var system = smoke[id].Emitter;
                system.Clear(false);
                unused.Push(system);
                smoke.Remove(id);
            }
            foreach (var u in work.Smoke)
            {
                bool continuing = smoke.TryGetValue(u.Id,out var state);
                if (continuing && view.Tick < state.Next) continue;
                var emitter = continuing ? state.Emitter : unused.Count != 0 ? unused.Pop() : Plume();
                Vector3 vent = field.DamagePoint(view, u) ?? (u.Kind == Hull.Dock
                    ? field.FleetHitPoint(view, u, field.Member(u),
                        Quaternion.Euler(0, RidgeFleetView.Heading(view.Layout, u, 0), 0) * Vector3.right)
                    : field.Member(u) + Vent(view,u));
                bool critical = CriticalSmoke(u);
                VentSmoke(view, u, emitter, vent, critical);
                smoke[u.Id] = (emitter,view.Tick + VentInterval(critical));
            }

            var before = previous;
            if (before == null || view.Tick <= before.Tick || view.Tick - before.Tick > window ||
                view.ConfigRevision != before.ConfigRevision) return;
            foreach (var worker in workHistory.Repairing)
            {
                // Blue sparks mark an observed service interval only. Approach,
                // a fresh assignment and a health edit cannot finish a repair.
                var crew = RidgeSelection.Find(view, worker.Id);
                var target = RidgeSelection.Find(view, worker.RepairId);
                if (crew == null || target == null || target.Seat != worker.Seat ||
                    crew.State != Work.Repair || crew.RepairId != target.Id ||
                    crew.WorkTicks <= 0 || crew.WorkTicks >= worker.WorkTicks || !HullInterval(before, target)) continue;
                int period = level == 2 ? 4 : 8;
                if ((view.Tick + crew.Id) / period == (before.Tick + crew.Id) / period) continue;
                Repair(view, field.Member(crew), field.Member(target), target, false);
            }
        }

        // A short repair can start and finish between snapshots. The owner-only
        // payment record survives a new order, a retune and either unit's loss.
        // Look up shape only. Never move the weld to a later position.
        internal static bool PaidBrace(DuelView view, in BattleEvent action, Contact? provider, Contact? guard) =>
            action.Outcome == RidgeImpactOutcome.BraceRepair && action.ValidPayload(view.CombatRules) &&
            provider != null && provider.Id == action.Source && RidgeCombatProfile.BraceService(provider.Kind) &&
            guard != null && guard.Id == action.Target && guard.Kind == Hull.Patrol &&
            provider.Seat == guard.Seat && view.Reports(guard) && guard.InSighting(action) &&
            guard.X == action.TX && guard.Y == action.TY && guard.Detail.Deployed &&
            (guard.Detail.DamagedBraces & action.Brace) == 0;

        private void PaidRepair(DuelView view, BattleEvent action)
        {
            var worker = Body(view, action.Source);
            if (action.Outcome == RidgeImpactOutcome.BraceRepair)
            {
                // The receipt awards a specific fitting. Do not spark on the
                // hull or the opposite brace if the reported pose has gone.
                var guard = RidgeSelection.Find(view, action.Target);
                if (PaidBrace(view, action, worker, guard) &&
                    field.GuardServicePoint(guard!, action.Brace) is Vector3 socket)
                    Service(view.FactionOf(guard!.Seat), socket, Vector3.up, ActionCue.Paid);
                return;
            }
            var target = Body(view, action.Target);
            if (worker != null && (!view.Reports(worker) || worker.Kind != Hull.Worker)) return;
            if (target != null && !view.Reports(target)) return;
            bool current = target != null && target.X == action.TX && target.Y == action.TY &&
                RidgeSelection.Find(view, action.Target) == target;
            Repair(view, field.Ground(action.X, action.Y), At(view,target,action.TX,action.TY), target, true, current);
        }

        private Vector3 At(DuelView view, Contact? body, int x, int y)
        {
            // Contacts use exact awarded coordinates, including the last
            // visible shot of a moving vessel. Unknown hulls stay anonymous.
            if (body != null ? RidgeFleetView.Afloat(body.Kind) : view.Layout.Coast?.Wet(x, y) == true)
                return RidgeField.World(x, y, view.Layout.Station) + Vector3.up * RidgeFleetView.Water;
            var surface = field.Ground(x,y);
            return body == null || body.X != x || body.Y != y ? surface :
                RidgeIndustry.Bearing(view,body,surface,out _);
        }

        // The outpost canopy is mounted backwards on the same slab.
        private static Vector3 ServicePost(Hull kind, Vector3 center, Vector3 from)
        {
            float facing = kind == Hull.Base ? 1 : -1;
            float z = from.z * facing < -.35f ? -1.48f : .78f;
            return center + new Vector3(Mathf.Sign(from.x) * 1.82f, .68f, facing * z);
        }

        private void Repair(DuelView view, Vector3 origin, Vector3 center, Contact? target, bool restored,
            bool current = true)
        {
            Vector3 from = Vector3.ProjectOnPlane(origin - center, Vector3.up);
            Vector3 point;
            Side faction=target!=null ? view.FactionOf(target.Seat) : view.Own;
            bool marine = target != null && RidgeFleetView.Afloat(target.Kind);
            if (target == null) point = center + Vector3.up * .5f;
            else if (current && field.DamagePoint(view, target) is Vector3 scar) point = scar;
            else if (marine) point = field.FleetHitPoint(view, target, center, from);
            else if (target.WorldScale && target.Kind is Hull.Base or Hull.Depot or Hull.Tower)
                point = RidgeIndustry.ServicePoint(target,faction,center,from,out _,bank:view.BankOf(target.Seat));
            else if (target.Kind == Hull.Base || target.Kind == Hull.Depot)
                point = ServicePost(target.Kind, center, from);
            else if (target.Kind == Hull.Tower)
            {
                // WatchTowerCU straddles an open arch. Place the arc on the
                // near blue shoe. WatchTowerFS has one bronze central collar.
                if (faction == Side.Custodians)
                {
                    float side = Mathf.Sign(from.x);
                    point = center + new Vector3(.741f * side, .656f, 0);
                    point += Mathf.Abs(from.x) > Mathf.Abs(from.z)
                        ? Vector3.right * (.206f * side) : Vector3.forward * (.482f * Mathf.Sign(from.z));
                }
                else point = center + Vector3.up * .55f + from.normalized * .36f;
            }
            else
                point = center + Vector3.up * RidgeField.Height(view, target) +
                    from.normalized * RidgeField.Radius(view, target);
            Service(faction, point, Vector3.up + from.normalized * .55f,
                restored ? ActionCue.Paid : ActionCue.Working, marine);
        }

        private Vector3? Port(DuelView view, Contact unit, BattleEvent shot, Vector3 ground, Vector3 aim)
        {
            if (unit.BuildTicks != 0 || aim.sqrMagnitude < 1e-8f) return null;
            if (unit.Kind == Hull.Tower || unit.Kind == Hull.Base)
                return field.SiteMuzzle(unit, shot.Serial, aim);
            if (unit.Kind is Hull.Patrol or Hull.Heavy or Hull.Cutter)
            {
                // A current firing pose can still be interpolating. A later
                // report at another position must not move a historical shot.
                var station = unit.X == shot.X && unit.Y == shot.Y ? field.Member(unit) : ground;
                if (unit.WorldScale && unit.Kind != Hull.Cutter) aim += ground - station;
                return field.CombatPort(view, unit, station, aim);
            }
            // Neither Lead nor the Eccentric's sweep has a modeled bore.
            return null;
        }

        private readonly Dictionary<long,(Vector3 aim,RidgeIndustry.PickKit.LastSurface pose)> lastContacts = new();

        // A lethal report can arrive after the receiver has gone. Sample the
        // outgoing, authorized kit before it returns to the pool. Never retain
        // a renderer, follow a hidden shooter or infer an earlier pose on seek.
        internal void LastContacts(DuelView? view)
        {
            lastContacts.Clear();
            var old=previous;
            if (view==null || old==null || view.EventSerial<=serial || view.Tick!=old.Tick+1 ||
                !RidgeSelection.SamePerspective(old,view) || view.EffectsThrough!=old.EffectsThrough ||
                view.Layout.Survey!=old.Layout.Survey || view.ConfigRevision!=old.ConfigRevision ||
                view.Layout.Scale.PresentationRevision!=old.Layout.Scale.PresentationRevision) return;
            var receipt = cursor.Unread(view, 0);
            while (receipt.Read(out var shot))
            {
                if (!shot.Lethal || shot.Source<=0) continue;
                var actor=Shooter(view,shot);
                if (actor==null) continue;
                var prior=RidgeSelection.Find(old,shot.Source);
                var target=RidgeSelection.ImpactTarget(view,old,shot);
                if (prior==null || !actor.SameSighting(prior) ||
                    target==null || !target.SameSighting(RidgeSelection.Find(old,shot.Target)) ||
                    !target.WorldScale || target.BuildTicks!=0 || !RidgeDesigns.Building(target.Kind) ||
                    RidgeFleetView.Afloat(target.Kind)) continue;
                var start=At(old,prior,shot.X,shot.Y)+Vector3.up*RidgeField.Height(old,prior);
                var face=At(old,target,shot.TX,shot.TY);
                face.y=field.Member(target).y+RidgeField.Height(old,target);
                var pose=field.CameraPath.LastSurface(old,target);
                if (pose!=null) lastContacts[shot.Serial]=(BuildingImpact(old,prior,target,start,face),pose);
            }
        }

        // The awarded horizontal face is a direction cue. The visible deck
        // or receiver can be recessed several metres, or have an open arch.
        // Resolve the current LOD on receipt before turning any firing mount.
        private Vector3 BuildingImpact(DuelView view,Contact actor,Contact victim,Vector3 from,Vector3 face)
        {
            var camera=field.CameraPath;
            // Mid-height tower hits aim down through an HQ's own roof.
            // Try its exposed upper works from the actual raised bearing.
            // The battery still checks clearance and selects a single bore.
            if(actor.WorldScale && actor.Kind==Hull.Base && victim.Kind==Hull.Tower && victim.BuildTicks==0)
            {
                var source=new RidgeBuildingFit(view.FactionOf(actor.Seat),actor.Kind,field.Presentation);
                var pivot=field.Member(actor)+Vector3.up*RidgeIndustry.PadHeight+
                    Quaternion.Euler(0,camera.Bearing(view,actor),0)*source.BatteryStation;
                if(camera.ImpactPoint(view,victim,pivot,face,out var upper,upperWorks:true)) return upper;
            }
            if(camera.ImpactPoint(view,victim,from,face,out var hit)) return hit;
            var centre=field.Member(victim);
            if (RidgeDesigns.Added(victim.Kind))
            {
                // The awarded point already lies on the footprint. A second
                // radius offset stops the line in air. An open assembly may
                // need a fitted panel or the exposed upper works instead.
                var middle=centre+Vector3.up*RidgeField.Height(view,victim);
                if (camera.ImpactPoint(view,victim,from,middle,out hit)) return hit;
                var panel=field.DamagePoint(view,victim) ?? centre+RidgeSpecialistView.Vent(view,victim);
                if (camera.ImpactPoint(view,victim,from,panel,out hit)) return hit;
                return camera.ImpactPoint(view,victim,from,middle,out hit,upperWorks:true) ? hit : face;
            }
            var side=view.FactionOf(victim.Seat);
            var fit=new RidgeBuildingFit(side,victim.Kind,field.Presentation);
            var bearing=centre+Vector3.up*(RidgeIndustry.PadHeight+fit.Bearing);
            if(camera.ImpactPoint(view,victim,from,bearing,out hit)) return hit;
            var socket=RidgeIndustry.ServicePoint(victim,side,centre,from-centre,out _,bank:view.BankOf(victim.Seat));
            return camera.ImpactPoint(view,victim,from,socket,out hit) ? hit : socket;
        }

        // Event delivery survives report coalescing. An earlier source
        // must not drive a newly revealed mount, even at the same tick.
        private static Contact? Shooter(DuelView view, in BattleEvent shot)
        {
            var actor = RidgeSelection.Find(view, shot.Source);
            return actor != null && actor.InSighting(shot) ? actor : null;
        }

        // Short-lived proof of what this publication disclosed. Emit and the
        // listener use the same contacts. A redacted launch can still have a
        // lawful impact. Never retain a report or actor in a playing slot.
        internal readonly struct ListenerEvent
        {
            private readonly DuelView? report;
            internal readonly BattleEvent Shot;
            internal readonly Contact? Source, Target;
            internal readonly int Feature, Viewer;

            private ListenerEvent(DuelView view, in BattleEvent shot, Contact? source, Contact? target, int feature)
            {
                report = view;
                Viewer = view.PublicAudience ? RidgeWatch.All : view.Seat;
                Shot = shot;
                Source = source;
                Target = target;
                Feature = feature;
            }

            // The event cursor owns the authorized tick/serial window. Resolve
            // each endpoint only once, including a same-tick loss of sight.
            internal static ListenerEvent Hit(DuelView view, DuelView? previous, int row)
            {
                if ((uint)row >= (uint)view.Events.Length) return default;
                var shot = view.Events[row];
                if (shot.Phase is not (RidgeEventPhase.Instant or RidgeEventPhase.Impact) ||
                    shot.Serial <= 0 || shot.IsRepair || !shot.ValidPayload(view.CombatRules)) return default;
                var victim = RidgeSelection.ImpactTarget(view, previous, shot);
                if (victim == null ? !shot.Lethal : !view.CombatRules.ValidBraces(victim.Kind, shot.Brace))
                    return default;
                return new ListenerEvent(view, shot, Shooter(view, shot), victim, -1);
            }

            internal static ListenerEvent Fire(DuelView view, int row)
            {
                if ((uint)row >= (uint)view.Events.Length) return default;
                var shot = view.Events[row];
                if (shot.Phase != RidgeEventPhase.Launch || !shot.ValidPayload(view.CombatRules) ||
                    shot.Tick < 0 || shot.Tick > view.Tick || shot.Serial <= view.EffectsThrough ||
                    shot.Serial > view.EventSerial || Shooter(view, shot) is not { Kind: Hull.Patrol } actor)
                    return default;
                return new ListenerEvent(view, shot, actor, null, -1);
            }

            internal static ListenerEvent Site(DuelView view, int id) =>
                (uint)id < (uint)view.Features.Length && view.Features[id].Seen
                    ? new ListenerEvent(view, default, null, null, id) : default;

            internal bool Allows(DuelView view, bool launch = false) =>
                ReferenceEquals(report, view) && Viewer == (view.PublicAudience ? RidgeWatch.All : view.Seat) &&
                (launch ? Source != null : Shot.Phase != RidgeEventPhase.Launch);

            internal bool ContactOnly => Shot.Outcome == RidgeImpactOutcome.ZeroHull;
            internal bool RedactedBrace => Shot.Outcome == RidgeImpactOutcome.BraceHit && Shot.LaunchSerial == 0;
            internal int Kind(bool launch) => launch ? 0 : Shot.Lethal ? 2 : 1;

            internal enum Timbre { Silent, Light, Rail, Heavy }

            internal Timbre Launch(DuelView view)
            {
                if (!Allows(view, launch: true) || Source is not Contact source) return Timbre.Silent;
                var gun = Gun.At(view, source);
                return gun.Heavy ? Timbre.Heavy : gun.RailShot ? Timbre.Rail : Timbre.Light;
            }
        }

        // The tactical desk shares the event cursor. Retain only the struck
        // player's own identity and the disclosed impact, never the shooter,
        // a contact, or a report. A volley after a loss must not erase it.
        internal readonly struct OwnImpact
        {
            internal readonly long Serial;
            internal readonly int Seat, Id, Tick, X, Y, Damage;
            internal readonly Hull Kind;
            internal readonly bool Lost, Harmless;
            internal readonly GuardBrace Brace;

            private OwnImpact(Contact body, in BattleEvent hit)
            {
                Seat = body.Seat;
                Id = body.Id;
                Serial = hit.Serial;
                Tick = hit.Tick;
                X = hit.TX;
                Y = hit.TY;
                Kind = body.Kind;
                Damage = hit.Damage;
                Lost = hit.Lethal;
                // Zero hull cost is shared by stopped rounds and real
                // support failures. Keep only the authorized consequence.
                Harmless = hit.Outcome == RidgeImpactOutcome.ZeroHull;
                Brace = hit.Brace;
            }

            internal static bool Owned(DuelView view, int seat) =>
                !view.PublicAudience && view.Seat == seat;

            internal bool Visible(DuelView view) =>
                Serial > view.EffectsThrough && Serial <= view.EventSerial &&
                Owned(view, Seat) && Tick <= view.Tick &&
                view.Tick - Tick <= BattleEvent.PresentationTicks;

            internal OwnImpact Observe(DuelView view, in ListenerEvent cue)
            {
                var body = cue.Target;
                if (!cue.Allows(view) || body == null || !Owned(view, body.Seat) ||
                    !view.CombatRules.ValidBraces(body.Kind, cue.Shot.Brace) ||
                    (Lost && !cue.Shot.Lethal && Visible(view))) return this;
                return new OwnImpact(body, cue.Shot);
            }
        }

        // Z is already a survey elevation in millimetres. In particular, a
        // muzzle is not at the firing actor's feet or the target's centre.
        internal static Vector3 FlightPoint(DuelView view, in BattleEvent point) =>
            RidgeField.World(point.TX, point.TY, view.Layout.Station) + Vector3.up * (point.TZ * .001f);

        private static bool StillVisible(DuelView view, in RidgeActorKey key) =>
            RidgeSelection.Find(view, key.Id) is Contact actor && key.Equals(new RidgeActorKey(view, actor));

        // A launch reference belongs to a single publication stream. Consume
        // consecutive, exactly joined samples before presenting anything.
        // No wall clock, extrapolation or reconstructed ray owns this position.
        internal sealed class FlightMarks
        {
            private struct Mark
            {
                internal RidgeActorKey Actor;
                internal BattleEvent Point;
            }

            private readonly Dictionary<long, Mark> active = new();
            private readonly List<long> retired = new();
            internal int Count => active.Count;

            internal bool Start(DuelView view, in ListenerEvent cue) =>
                cue.Shot.Phase == RidgeEventPhase.Launch && cue.Allows(view, true) &&
                cue.Source is Contact actor && active.TryAdd(cue.Shot.Serial,
                    new Mark { Actor = new RidgeActorKey(view, actor), Point = cue.Shot });

            // Receipt already checked the payload and event ordering. A
            // terminal contact is presented separately, even without a link.
            internal void Read(in BattleEvent shot)
            {
                long link = shot.LaunchSerial;
                if (link <= 0 || !active.TryGetValue(link, out var mark)) return;
                var prior = mark.Point;
                if (shot.Phase != RidgeEventPhase.Segment || shot.Serial <= prior.Serial ||
                    shot.Tick != prior.Tick + 1 || shot.X != prior.TX || shot.Y != prior.TY || shot.Z != prior.TZ)
                {
                    active.Remove(link);
                    return;
                }
                mark.Point = shot;
                active[link] = mark;
            }

            internal int Sample(DuelView view, Vector3 eye, ParticleSystem.Particle[]? output)
            {
                int count = 0;
                foreach (var pair in active)
                {
                    var mark = pair.Value;
                    var point = mark.Point;
                    if (point.Tick != view.Tick || pair.Key <= view.EffectsThrough ||
                        !StillVisible(view, mark.Actor))
                    {
                        retired.Add(pair.Key);
                        continue;
                    }
                    if (point.Phase != RidgeEventPhase.Segment || output == null || count == output.Length) continue;
                    var position = FlightPoint(view, point);
                    var gun = new Gun(mark.Actor.Faction == Side.FarShore, mark.Actor.Kind);
                    output[count++] = new ParticleSystem.Particle
                    {
                        position = position, velocity = Vector3.zero, startColor = gun.Tip,
                        startSize = Apparent(Vector3.Distance(eye, position), gun.RoundGlint),
                        startLifetime = 1f / Duel.Rate, remainingLifetime = 1f / Duel.Rate,
                        randomSeed = (uint)mark.Actor.Id
                    };
                }
                foreach (long key in retired) active.Remove(key);
                retired.Clear();
                return count;
            }

            internal void Clear()
            {
                active.Clear();
                retired.Clear();
            }
        }

        private void Launch(DuelView view, int row, float now)
        {
            var cue = ListenerEvent.Fire(view, row);
            if (!travel.Start(view, cue)) return;
            var actor = cue.Source!;
            var shot = cue.Shot;
            var gun = Gun.At(view, actor);
            var port = FlightPoint(view, shot);
            float age = (view.Tick - shot.Tick) / (float)Duel.Rate;
            field.PatrolLaunch(view, actor, shot);
            if (level > 0)
            {
                Pressure(actor, field.Member(actor), port, RidgeField.PatrolBore(shot), gun, gun.Weight, age);
                if (age < gun.Duration)
                    Flash(-1, port, gun, new RidgeActorKey(view, actor), now, age);
            }
            Sound(view, cue, port, launch: true);
        }

        private void PresentTravel(DuelView view)
        {
            if (travel.Count == 0)
            {
                if (rounds != null && rounds.particleCount > 0) rounds.Clear(false);
                return;
            }
            int count = travel.Sample(view, field.Lens.transform.position,
                level == 0 ? null : (cueSamples ??= new ParticleSystem.Particle[BurstCapacity]));
            if (count == 0 && rounds == null) return;
            if (rounds == null)
            {
                rounds = Emitter("Patrol rounds", 0, 1f / Duel.Rate, 0, 0, 0, 0, .034f);
                rounds.GetComponent<ParticleSystemRenderer>().sharedMaterial = contact;
            }
            if (count == 0) rounds.Clear(false);
            else rounds.SetParticles(cueSamples!, count);
        }

        private void Emit(DuelView view, int row, float now)
        {
            // A packet can combine a hit with loss of sight. Consume the
            // serial, but never start a new cue towards a vanished survivor.
            // Only an authorized lethal report can outlive the struck body.
            var disclosed = incidents.Observe(view, previous, row);
            if (!disclosed.Allows(view)) return;
            var shot = disclosed.Shot;
            var victim = disclosed.Target;
            float height = victim == null ? .5f : RidgeField.Height(view, victim);
            Vector3 target = At(view,victim,shot.TX,shot.TY);
            // Without a disclosed flight the packet supplies the target's
            // ground position, not a point on the failed assembly. Preserve
            // its legitimate sound, persistent condition and owner warning.
            if (disclosed.RedactedBrace)
            {
                Sound(view, disclosed, target);
                return;
            }
            bool arrival = shot.Phase == RidgeEventPhase.Impact;
            Vector3 hit = arrival ? FlightPoint(view, shot) : target + Vector3.up * height;
            Vector3 normal = Vector3.up;
            bool marine = victim != null && RidgeFleetView.Afloat(victim.Kind);
            bool specialist = victim != null && RidgeDesigns.Added(victim.Kind);
            // Resolve the same visible lip for any authorized contact.
            // A redacted source never supplies a bearing or a launch cue.
            var actor = disclosed.Source;
            var torn=actor!=null && !shot.Lethal && victim!=null && victim.Kind==Hull.Patrol &&
                victim.X==shot.TX && victim.Y==shot.TY &&
                Finish(view,victim)==FinishKind.Basalt ? field.PatrolLeaf(victim) : null;
            if (actor != null)
            {
                Vector3 origin = At(view,actor,shot.X,shot.Y);
                if (marine) hit = field.FleetHitPoint(view, victim!, target, Vector3.ProjectOnPlane(origin - target, Vector3.up));
                bool wall = victim!=null && victim.WorldScale && !marine && RidgeDesigns.Building(victim.Kind)
                    && (!specialist || victim.BuildTicks==0);
                if (specialist && !wall) hit = field.SpecialistHitPoint(view,victim!,target,origin-target);
                Vector3 displacement = Vector3.ProjectOnPlane(hit - origin, Vector3.up);
                Vector3 aim = displacement.normalized;
                bool mounted = wall && !shot.Lethal;
                RidgeIndustry.PickKit.LastSurface? outgoing=null;
                if (wall)
                {
                    hit.y = field.Member(victim!).y + height;
                    if (shot.Lethal && lastContacts.TryGetValue(shot.Serial,out var final))
                    {
                        (hit,outgoing)=final;
                        lastContacts.Remove(shot.Serial);
                    }
                    if (mounted)
                        hit = BuildingImpact(view,actor,victim!,origin+Vector3.up*RidgeField.Height(view,actor),hit);
                }
                bool battery = actor.WorldScale && actor.Kind is Hull.Base or Hull.Tower;
                bool traverse = battery || actor.WorldScale && actor.Kind is Hull.Heavy or Hull.Patrol;
                // Each call drives a real recoil. Articulated mounts need the
                // final 3D endpoint, cutters retain their planar displacement.
                Vector3? port = traverse ? null : Port(view, actor, shot, origin,
                    actor.Kind == Hull.Cutter ? displacement : aim);
                if(torn!=null) hit=torn.Tear;
                else if (!wall && !marine && !specialist && victim != null)
                    hit -= aim * Mathf.Min(RidgeField.Radius(view, victim), .45f * Vector3.Distance(port ?? origin, hit));
                if (traverse) port = Port(view, actor, shot, origin, hit - origin);
                // A signed port can be high above or beside the bearing.
                // Stop at the first actual surface on that final bore ray.
                if (mounted && port.HasValue && field.CameraPath.ImpactPoint(view,victim!,port.Value,hit,out var skin))
                    hit=skin;
                else if (outgoing!=null && port.HasValue)
                    hit=outgoing.Stop(port.Value,hit);
                normal = (Vector3.up - aim * .88f).normalized;
                if (port.HasValue && (hit - port.Value).sqrMagnitude > .001f)
                {
                    Discharge(view, actor, origin, port.Value, hit, now, shot);
                    Sound(view, disclosed, port.Value, launch: true);
                }
            }
            else if (!arrival && marine)
            {
                // A zero-bearing centre can lie below the deck. Only use
                // the fixed visible damage panel while the recipient still
                // occupies the awarded point. Never infer a firing side.
                Vector3? panel = !shot.Lethal && victim != null && victim.X == shot.TX && victim.Y == shot.TY
                    ? field.DamagePoint(view, victim) : null;
                hit = panel ?? field.FleetHitPoint(view, victim!, target, Vector3.zero);
            }
            Vector3 surface = hit;
            if (!arrival && !marine && actor == null && !shot.Lethal && victim != null &&
                victim.BuildTicks == 0 && !RidgeStats.Mobile(victim.Kind))
            {
                var scar = victim.X == shot.TX && victim.Y == shot.TY &&
                    RidgeSelection.Find(view, victim.Id) == victim ? field.DamagePoint(view, victim) : null;
                surface = scar ?? target + Vent(view,victim);
            }
            if (disclosed.ContactOnly)
            {
                // Rounding alone can yield zero loss. Keep the glint and tap
                // local. Do not infer a deflection, torn plate or failure.
                if (level > 0)
                {
                    struck.Add(shot.Target);
                    Element(impact, surface, Vector3.zero, Steel, Apparent(surface, .18f), Exposure,
                        source: (uint)shot.Target);
                }
                Sound(view, disclosed, surface);
                return;
            }
            if (level > 0)
            {
                var shell = Finish(view, victim);
                float force = victim == null ? 1 : HitResponse(marine, shot.Damage, victim.Maximum);
                Strike(shell, surface, normal, force, torn?.Outward, shot.Lethal ? 0 : shot.Target);
                if (shot.Lethal)
                {
                    if (marine) Founder(view, victim!, shell, target, hit);
                    else Collapse(view, victim, shell, target, hit, normal);
                }
            }
            // The fracture report stays centred on the lost land actor.
            Sound(view, disclosed, !arrival && shot.Lethal && !marine ? target + Vector3.up * height : hit);
        }

        internal static float HitResponse(bool marine, int damage, int maximum) =>
            Mathf.Lerp(.86f, marine ? 1.62f : 1.32f, damage * 10f / Mathf.Max(1, maximum));

        private void Burst(ParticleSystem system, Vector3 point, Vector3 direction, in Response response)
        {
            if (level == 0) return;
            int count = Quantity(response.Count);
            if (response.Diameter > 0)
            {
                Element(system, point, direction.normalized * .12f, response.Contact, response.Diameter, Exposure);
                count--;
            }
            Grain(system, point, direction, response.Ejecta, count, response.Spin);
        }

        // Width stays resolved until retirement. Fade energy instead of
        // narrowing the line below a pixel and losing pieces on bright ground.
        internal static void Expose(LineRenderer line, in Gun gun, float remaining)
        {
            Color a = gun.Breech, b = gun.Tip;
            a.a = b.a = gun.TraceHeat(remaining);
            line.startColor = a;
            line.endColor = b;
        }

        private MaterialPropertyBlock? linePaint;
        private static readonly int LineSpan = Shader.PropertyToID("_RidgeLineSpan");

        // Unity can bake V as 0..1 even with negative textureScale. Supply
        // normalized coordinates on the diagnostic line and apply the same
        // signed span as the batch in the vertex shader. Rebind at each birth.
        internal static void SetLineProfile(LineRenderer line, MaterialPropertyBlock paint, in Gun gun, float metres)
        {
            line.textureMode = LineTextureMode.Stretch;
            line.textureScale = Vector2.one;
            line.widthCurve = gun.Taper;
            var span = gun.TraceSpan(metres);
            paint.SetVector(LineSpan, new Vector4(span.x, span.y, 0, 0));
            line.SetPropertyBlock(paint);
        }

        private void SetExposure(LineRenderer line, in Trace trace)
        {
            var sample = trace.Sample;
            Vector3 end = trace.VisibleEnd(level > 0);
            SetLineProfile(line, linePaint ??= new MaterialPropertyBlock(), trace.Gun, (end - sample.Start).magnitude);
            line.widthMultiplier = sample.Width;
            line.SetPosition(0, sample.Start);
            line.SetPosition(1, end);
        }

        private void Streak(Vector3 start, Vector3 end, float now, in Gun gun, in BattleEvent shot, RidgeCombatRules rules)
        {
            float depth = Vector3.Distance(field.Lens.transform.position, (start + end) * .5f);
            int i = shots.Add(shot, rules, start, end, depth, now, gun);
            if (i < 0) return; // Impact and sound are independent of the ribbon budget.
            ref readonly var trace = ref shots.Live[i];
            if (batch == null)
            {
                var line = lines[i];
                if (line == null)
                {
                    lines[i] = line = Child("Instant fire").AddComponent<LineRenderer>();
                    Configure(line);
                    line.useWorldSpace = true;
                    line.positionCount = 2;
                }
                SetExposure(line, trace);
                Expose(line, gun, 1);
                line.enabled = true;
            }
            lastTrace = Mathf.Max(lastTrace, trace.Until);
            if (level > 0) Flash(i, start, gun);
        }

        private static bool Continuing(DuelView view, DuelView? prior, Contact unit) =>
            prior != null && !ReferenceEquals(prior, view) && unit.SameSighting(RidgeSelection.Find(prior, unit.Id));

        // A shooter and receiver can leave sight independently. A terminal
        // hit has no surviving receiver and keeps its authorized debris.
        internal static void KeepOwner(DuelView view, DuelView? prior, int id, HashSet<int> retained)
        {
            if (retained.Contains(id)) return;
            if (RidgeSelection.Find(view, id) is { } actor && Continuing(view, prior, actor))
                retained.Add(id);
        }

        private void CullContacts(DuelView view)
        {
            continuous.Clear();
            CullContacts(view, muzzle, emitters);
            CullContacts(view, impact, struck);
        }

        private void CullContacts(DuelView view, ParticleSystem pool, HashSet<int> owners)
        {
            if (owners.Count == 0) return;
            if (pool.particleCount == 0) { owners.Clear(); return; }
            foreach (int id in owners) KeepOwner(view, previous, id, continuous);
            if (owners.IsSubsetOf(continuous)) return;
            // Work and site debris share the impact pool. Inspect only on
            // a sight change, and remove only marks we actually registered.
            cueSamples ??= new ParticleSystem.Particle[BurstCapacity];
            int count = pool.GetParticles(cueSamples), keep = 0;
            for (int i = 0; i < count; i++)
            {
                uint tag = cueSamples[i].randomSeed;
                if (tag > int.MaxValue || !owners.Contains((int)tag) || continuous.Contains((int)tag))
                    cueSamples[keep++] = cueSamples[i];
            }
            owners.IntersectWith(continuous);
            if (keep == 0) pool.Clear(false);
            else if (keep < count) pool.SetParticles(cueSamples, keep);
        }

        internal void CollectLights(RidgeField.ObserverLights lights)
        {
            foreach(var flash in flashes) lights.Add(flash);
        }

        // Let the native Valley surface, glazing and river shaders receive
        // this brief light. No shadow maps, per-receiver materials or timers.
        private void Flash(int line, Vector3 port, in Gun gun, RidgeActorKey actor = default,
            float now = 0, float age = 0)
        {
            float power = FlashPower(gun, 1 - age / gun.Duration);
            if (power <= 0) return;
            Vector3 p = field.Lens.WorldToViewportPoint(port);
            if (p.z <= 0 || p.x < -.1f || p.x > 1.1f || p.y < -.1f || p.y > 1.1f) return;
            // View-height fraction at birth ranks the optional light only.
            // Reserve the reference's first-come policy for matched controls.
            float projected = batch == null ? 1 : gun.Range * Mathf.Abs(field.Lens.projectionMatrix.m11) /
                (field.Lens.orthographic ? 1 : Mathf.Max(field.Lens.nearClipPlane, p.z));
            int i = LightBudget.Slot(coverage, projected, batch != null);
            if (i < 0) return;
            var lamp = flashes[i];
            if (lamp == null)
            {
                flashes[i] = lamp = Child("Bore light").AddComponent<Light>();
                lamp.type = LightType.Point;
                lamp.shadows = LightShadows.None;
                lamp.cullingMask = 1 << 8;
            }
            lit[i] = line;
            if (line < 0) bores[i] = (actor, gun, now + (gun.Duration - age));
            coverage[i] = projected;
            lamp.transform.position = port;
            lamp.range = gun.Range;
            lamp.color = gun.LightColour;
            lamp.intensity = power;
            lamp.enabled = true;
        }

        internal static class LightBudget
        {
            internal static int Slot(float[] live, float projected, bool prioritize)
            {
                int smallest = -1;
                for (int i = 0; i < live.Length; i++)
                {
                    if (live[i] == 0) return i;
                    if (prioritize && live[i] < projected)
                    {
                        projected = live[i];
                        smallest = i;
                    }
                }
                return smallest;
            }
        }

        private static float FlashPower(in Gun gun, float remaining)
        {
            float hot = Mathf.InverseLerp(gun.Bronze ? .32f : .17f, 1, remaining);
            return hot * hot * gun.Weight * (gun.Bronze ? 1.28f : 1.86f);
        }

        private void FadeFlashes(DuelView view, float now, bool advancing)
        {
            for (int i = 0; i < flashes.Length; i++)
            {
                var lamp = flashes[i];
                if (lamp == null || !lamp.enabled) continue;
                float power;
                if (lit[i] < 0)
                {
                    // A physical launch owns a light but never a line slot.
                    var bore = bores[i];
                    if (!StillVisible(view, bore.Actor)) power = 0;
                    else if (!advancing) continue;
                    else power = FlashPower(bore.Gun, (bore.Until - now) / bore.Gun.Duration);
                }
                else
                {
                    ref readonly var trace = ref shots.Live[lit[i]];
                    if (trace.Until <= 0) { lamp.enabled = false; coverage[i] = 0; continue; }
                    // Preserve initial intensity across repeated holds.
                    if (!advancing) continue;
                    power = FlashPower(trace.Gun, trace.Energy);
                }
                if (power <= 0) { lamp.enabled = false; coverage[i] = 0; }
                else if (lamp.intensity != power) lamp.intensity = power;
            }
        }

        // Preserve the last-free slot policy and suppress nearby repeats
        // even when the other slot in this pair is still available.
        internal static int VoiceSlot(int kind, Vector3 point, Vector3? first, Vector3? second)
        {
            bool Near(Vector3? p) => p.HasValue && (p.Value - point).sqrMagnitude < VoiceSpacing * VoiceSpacing;
            if (Near(first) || Near(second)) return NearbyVoice;
            int start = kind * VoicesPerClass;
            if (!second.HasValue) return start + 1;
            return first.HasValue ? FullVoices : start;
        }

        // One listener owns the accepted event positions. Snapshot playback once
        // per presentation, then reserve immediately even if the audio thread has
        // not started that source yet. A dense volley cannot repeatedly steal it.
        internal sealed class VoiceSet
        {
            private struct Entry
            {
                internal Vector3? Point;
                internal RidgeActorKey? Actor;
                internal int Feature;
            }

            private readonly Entry[] active;
            private readonly Action<int> stop;

            internal VoiceSet(int slots, Action<int> stop)
            {
                active = new Entry[slots];
                this.stop = stop;
            }

            internal int Count { get; private set; }
            internal Vector3? this[int slot] => active[slot].Point;

            private ulong session;

            internal bool ChangeSession(ulong current)
            {
                bool cut = Count != 0 && session != current;
                session = current;
                return cut;
            }

            // A hidden cue must not probe a slot, count as nearby/full, or
            // affect the next legal cue. Null makes that distinct from a drop.
            internal int? Reserve(DuelView view, in ListenerEvent cue, Vector3 point, bool launch = false)
            {
                if (!cue.Allows(view, launch)) return null;
                int kind = cue.Kind(launch);
                int start = kind * VoicesPerClass;
                int slot = VoiceSlot(kind, point, active[start].Point, active[start + 1].Point);
                if (slot >= 0)
                {
                    var actor = launch ? cue.Source : cue.Shot.Lethal ? null : cue.Target;
                    active[slot] = new Entry { Point = point, Feature = cue.Feature,
                        Actor = actor == null ? null : new RidgeActorKey(view, actor) };
                    Count++;
                }
                return slot;
            }

            // An event fixes the position. Never follow a moving actor. Only
            // an authorized loss may finish after the victim has disappeared.
            internal bool Disclosed(int slot, DuelView view, RidgeMotion motion)
            {
                ref readonly var entry = ref active[slot];
                if (!entry.Point.HasValue || !ReferenceEquals(motion.Frame.Report, view) ||
                    motion.Frame.Session != session) return false;
                if (entry.Feature >= 0)
                    return entry.Feature < view.Features.Length && view.Features[entry.Feature].Seen;
                // Read the existing authorized track, never build a whole report
                // membership index for a short tail. Boarding changes the key.
                if (entry.Actor is not RidgeActorKey actor) return slot / VoicesPerClass == 2;
                return motion.Actor(actor.Id) is RidgeActorKey current && actor.Equals(current);
            }

            internal bool Refresh(int slot, bool running, DuelView? publication, RidgeMotion motion)
            {
                if (running && (publication == null || Disclosed(slot, publication, motion))) return true;
                Release(slot);
                return false;
            }

            internal void Release(int slot)
            {
                if (!active[slot].Point.HasValue) return;
                // Even a dormant source can have a queued start. Stop before
                // forgetting its owner or offering the slot to another cue.
                stop(slot);
                active[slot] = default;
                Count--;
            }

            internal void Clear()
            {
                for (int i = 0; i < active.Length; i++) Release(i);
            }
        }

        // Broad terrain shadow, not tactical line of sight. Probe at most seven
        // interior points per admitted source when the listener moves. Use only
        // public survey grade. Physics and mutable deck state could reveal fogged
        // geometry. Thin obstacles between samples do not suppress the cue.
        private static bool TerrainShadow(RidgeMap map, Vector3 point, Vector3 eye)
        {
            const int maxIntervals = 8;
            Vector3 path = eye - point;
            int intervals = Math.Min(maxIntervals, Mathf.CeilToInt(
                Mathf.Max(Mathf.Abs(path.x), Mathf.Abs(path.z)) / VoiceSpacing));
            for (int i = 1; i < intervals; i++)
            {
                Vector3 p = point + path * (i / (float)intervals);
                int x = RidgeLayout.OriginX + Mathf.RoundToInt(p.x * 1000);
                int y = map.MainY - Mathf.RoundToInt(p.z * 1000);
                if (map.Contains(x, y) && map.Grade(x, y) > p.y * 1000) return true;
            }
            return false;
        }

        internal static (float Pan, float Gain) VoiceMix(RidgeMap map, Vector3 point, Vector3 eye, Vector3 viewport)
        {
            float pan = Mathf.Clamp((viewport.x - .5f) * 1.35f, -.85f, .85f) * (viewport.z < 0 ? -1 : 1);
            bool distant = viewport.z <= 0 || viewport.x < 0 || viewport.x > 1 || viewport.y < 0 || viewport.y > 1;
            float gain = distant || TerrainShadow(map, point, eye)
                ? .28f : Mathf.Lerp(1, .54f, Mathf.InverseLerp(12, 135, viewport.z));
            return (pan, gain);
        }

        private Matrix4x4 listenerView, listenerProjection;
        private Vector3 listenerEye;

        private bool UpdateLens(Camera lens)
        {
            var view = lens.worldToCameraMatrix;
            var projection = lens.projectionMatrix;
            if (listenerView.Equals(view) && listenerProjection.Equals(projection)) return false;
            listenerView = view;
            listenerProjection = projection;
            listenerEye = lens.transform.position;
            return true;
        }

        private void Mix(AudioSource source, RidgeMap map, Vector3 point)
        {
            var mix = VoiceMix(map, point, listenerEye, field.Lens.WorldToViewportPoint(point));
            source.panStereo = mix.Pan;
            source.volume = mix.Gain;
        }

        private void RefreshVoices(DuelView view, RidgeMotion motion)
        {
            if (playing.Count == 0) return;
            bool moved = UpdateLens(field.Lens);
            for (int i = 0; i < voices.Length; i++)
            {
                if (playing[i] is not Vector3 point) continue;
                var voice = voices[i];
                if (playing.Refresh(i, voice.isPlaying, view != previous ? view : null, motion) && moved)
                    Mix(voice, view.Layout, point);
            }
        }

        private void Sound(DuelView view, in ListenerEvent cue, Vector3 point, bool launch = false)
        {
            if (!audible || playing.Reserve(view, cue, point, launch) is not int slot) return;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            watchAudio?.Decision(slot, slot < 0 ? null : voices[slot], cue.Viewer,
                cue.Feature < 0 ? cue.Shot : null, cue.Kind(launch));
#endif
            if (slot < 0) return;
            if (playing.Count == 1) UpdateLens(field.Lens);
            var free = voices[slot];
            if (launch)
                free.clip = cue.Launch(view) switch
                {
                    ListenerEvent.Timbre.Light => clips[cue.Kind(true)],
                    ListenerEvent.Timbre.Rail => railReport,
                    ListenerEvent.Timbre.Heavy => heavyReport,
                    _ => throw new InvalidOperationException("Undisclosed discharge claimed a voice.")
                };
            // A pooled impact slot can follow a no-loss hit with a damaging
            // hit or a site cue, so restore its clip on each reservation.
            else free.clip = cue.ContactOnly ? contactReport : clips[cue.Kind(false)];
            free.transform.position = point;
            Mix(free, view.Layout, point);
            free.Play();
        }

        private void Silence()
        {
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            watchAudio?.Retire();
#endif
            playing.Clear();
        }

        private void Clear(long through = 0)
        {
            cursor.Cut(through);
            Retire();
        }

        private void Retire()
        {
            incidents.Clear();
            workHistory.Accept(null);
            lastContacts.Clear();
            if (batch == null)
                for (int i = 0; i < shots.Allocated; i++) lines[i].enabled = false;
            shots.Clear();
            travel.Clear();
            DrawTraces();
            ClearParticles();
            elapsed = lastTrace = 0;
            continuous.Clear();
            Silence();
        }

        private void ClearParticles()
        {
            shots.ClearImpacts();
            ReleaseBounds();
            foreach (var system in particles) system.Clear(false);
            foreach (var state in smoke.Values) unused.Push(state.Emitter);
            smoke.Clear();
            emitters.Clear();
            struck.Clear();
            foreach (var flash in flashes)
                if (flash != null) flash.enabled = false;
            Array.Clear(coverage, 0, coverage.Length);
            Array.Clear(bores, 0, bores.Length);
            ClearWorkCues();
            ClearInfrastructureCues();
        }

        private bool disposed;
        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            Clear();
            DisposeTraceAlternatives();
            batch?.Dispose();
            shots.Dispose();
            if (root != null) Object.Destroy(root.gameObject);
            Object.Destroy(ink);
            Object.Destroy(contact);
            Object.Destroy(glints);
            if (railReport != null) Object.Destroy(railReport);
            if (heavyReport != null) Object.Destroy(heavyReport);
            if (contactReport != null) Object.Destroy(contactReport);
            foreach (var clip in clips) Object.Destroy(clip);
        }
    }
}
