#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Crossing
{
    // Ridge attacks resolve instantly. Mark draws short, depth-tested exposure
    // streaks. The particle systems own chip motion, gravity and lifetime.
    internal sealed class RidgeEffects : IDisposable
    {
        private const float Exposure = .105f;
        private const int FreshTicks = 9;
        private readonly RidgeField field;
        private readonly Transform desk, root;
        private readonly Material ink = new Material(Resources.Load<Shader>("Mark"));
        private readonly Material glints = new Material(Resources.Load<Shader>("Mark"));
        private readonly List<ParticleSystem> particles = new(4 + RidgeLayout.PadCount);
        private readonly ParticleSystem muzzle, impact, fracture, weld;
        private readonly ParticleSystem?[] smoke = new ParticleSystem?[RidgeLayout.PadCount];
        private readonly int[] occupant = new int[RidgeLayout.PadCount], nextPuff = new int[RidgeLayout.PadCount];
        private readonly LineRenderer[] lines = new LineRenderer[BattleEvent.Limit];
        private readonly float[] expires = new float[BattleEvent.Limit], widths = new float[BattleEvent.Limit];
        private readonly AudioSource[] voices;
        private readonly AudioClip[] clips;
        private AudioSource? controls;
        private DuelView? previous;
        private int serial, retired, allocated, level;
        private bool audible, paused;
        private float elapsed;

        // Personal rendering preference. Do not serialize in a match preset.
        private const string DetailKey = "Ridge.EffectsDetail";
        private static int preference = -1;
        internal static int Detail
        {
            get
            {
                if (preference < 0) preference = Mathf.Clamp(PlayerPrefs.GetInt(DetailKey, 2), 0, 2);
                return preference;
            }
            set
            {
                int chosen = Mathf.Clamp(value, 0, 2);
                if (chosen == Detail) return;
                preference = chosen;
                try
                {
                    PlayerPrefs.SetInt(DetailKey, chosen);
                    PlayerPrefs.Save();
                }
                catch (PlayerPrefsException e) { Debug.LogWarning("Particle detail applies this session. " + e.Message); }
            }
        }

        internal RidgeEffects(Transform parent, RidgeField field)
        {
            this.field = field;
            desk = parent;
            root = new GameObject("Ridge | observed fire") { layer = 8 }.transform;
            root.SetParent(parent, false);
            glints.SetFloat("_Feather", 1);
            muzzle = Emitter("Discharge", 16, .078f, 3.7f, .035f, 0);
            impact = Emitter("Armour chips", 57, .23f, 3.2f, .032f, 1);
            fracture = Emitter("Hull failure", 82, .48f, 5.3f, .064f, 1);
            weld = Emitter("Service arc", 46, .135f, 1.31f, .011f, 1);
            level = Detail;

            if (AudioSettings.outputSampleRate <= 0)
            {
                clips = Array.Empty<AudioClip>();
                voices = Array.Empty<AudioSource>();
                return;
            }
            clips = new[]
            {
                FieldSounds.Signal("Discharge", .14f, .009f, .041f, 167, 106, 72),
                FieldSounds.Signal("Armour", .092f, .004f, .028f, 1439, 781, 283),
                FieldSounds.Signal("Fracture", .195f, .021f, .083f, 391, 84, 56, 131)
            };
            // Two voices per class. A massed volley cannot consume the voices
            // reserved for losses or outrank the desk's order acknowledgements.
            voices = new AudioSource[clips.Length * 2];
            for (int i = 0; i < voices.Length; i++)
            {
                var source = Child("Report").AddComponent<AudioSource>();
                source.playOnAwake = false;
                source.spatialBlend = 0;
                source.priority = i / 2 == 2 ? 140 : 180;
                source.clip = clips[i / 2];
                voices[i] = source;
            }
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

        private ParticleSystem Emitter(string label, float arc, float duration, float speed, float size, float gravity)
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
            main.maxParticles = 1024;
            main.startLifetime = new ParticleSystem.MinMaxCurve(duration * .55f, duration);
            main.startSpeed = new ParticleSystem.MinMaxCurve(speed * .4f, speed);
            main.startSize = new ParticleSystem.MinMaxCurve(size * .41f, size);
            var emission = system.emission;
            emission.enabled = false;
            var shape = system.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.radius = .026f;
            shape.angle = arc;
            var shrink = system.sizeOverLifetime;
            shrink.enabled = true;
            shrink.size = new ParticleSystem.MinMaxCurve(1, AnimationCurve.EaseInOut(0, 1, 1, 0));
            var renderer = system.GetComponent<ParticleSystemRenderer>();
            Configure(renderer);
            renderer.sharedMaterial = glints;
            renderer.renderMode = ParticleSystemRenderMode.Stretch;
            renderer.lengthScale = 1;
            renderer.velocityScale = .011f;
            renderer.minParticleSize = .0009f;
            renderer.maxParticleSize = size < .025f ? .006f : .025f;
            system.Play(false);
            if (paused) system.Pause(false);
            particles.Add(system);
            return system;
        }

        // ParticleSystem handles normal play. Freeze the short exposures with
        // the particles in the solo inspector. Only a real step advances them.
        private float Advance(DuelView view)
        {
            bool hold = view.Paused && view.Winner < 0;
            float step = previous == null ? 0 : Mathf.Min(2, (view.Tick - previous.Tick) / (float)Duel.Rate);
            if (hold != paused || hold && step > 0)
            {
                foreach (var system in particles)
                {
                    if (!hold) system.Play(false);
                    else if (paused && step > 0) system.Simulate(step, false, false, false);
                    else system.Pause(false);
                }
            }
            paused = hold;
            elapsed += hold ? step : Time.unscaledDeltaTime;
            return elapsed;
        }

        internal void CutView(int through)
        {
            Clear();
            serial = through;
        }

        private int window = FreshTicks;
        internal void Present(DuelView? view, int speed=RidgeWatch.Minimum)
        {
            window = Math.Min(BattleEvent.Lifetime, (FreshTicks*speed+RidgeWatch.Scale-1)/RidgeWatch.Scale);
            if (view == null || view.Map != Arena.Ridge)
            {
                if (previous != null) Clear();
                return;
            }
            if (previous != null && (previous.Seat != view.Seat || previous.Own != view.Own ||
                view.Tick == 0 && previous.Tick > 0)) Clear();
            if (previous != null && view.Tick < previous.Tick) return;
            if (view.EffectsThrough > retired)
            {
                // Clear frozen traces and audio even if we never saw the intervening
                // unlocked view. Keep the wire history and consume only newer cues.
                retired = view.EffectsThrough;
                serial = Math.Max(serial, retired);
                Retire();
            }
            bool changed = level != Detail;
            if (changed)
            {
                level = Detail;
                ClearParticles();
            }
            // DuelDesk adds the listener and control bus after constructing RidgeField.
            if (controls == null) controls = desk.GetComponent<AudioSource>();
            bool sound = controls != null && !controls.mute && voices.Length != 0;
            if (audible && !sound) Silence();
            audible = sound;
            float now = Advance(view);
            for (int i = 0; i < allocated; i++)
            {
                if (expires[i] <= 0) continue;
                var line = lines[i];
                if (expires[i] <= now)
                {
                    line.enabled = false;
                    expires[i] = 0;
                }
                else line.widthMultiplier = widths[i] * ((expires[i] - now) / Exposure);
            }

            // No replay on rediscovery, material retune or disclosure reset.
            // A surveyed impact never identifies a hidden shooter.
            if(previous!=null && previous.Tick<view.Tick && previous.ConfigRevision==view.ConfigRevision &&
               previous.Features.Length==view.Features.Length)
                for(int i=0;i<view.Features.Length;i++)
                {
                    var before=previous.Features[i]; var current=view.Features[i];
                    if(!before.Seen || !current.Seen || current.Health>=before.Health) continue;
                    var relay=view.Layout.ServicePoint(i/RidgeFeature.PerBank);
                    // Direction comes from the viewer, never an unobserved attacker.
                    bool civil=RidgeFeature.Relay(i);
                    var eye=field.Lens.transform.position;
                    var edge=RidgeFeature.Point(view.Layout,i,RidgeLayout.OriginX+Mathf.RoundToInt(eye.x*1000),
                        RidgeLayout.SouthY-view.Layout.Station-Mathf.RoundToInt(eye.z*1000));
                    var point=civil?field.Ground(relay.X,relay.Y):field.Ground(edge.X,edge.Y);
                    point+=Vector3.up*(civil?1.5f:2.2f);
                    Burst(current.Health==0?fracture:impact,point,Vector3.up,
                        civil?new Color(1,.63f,.18f):new Color(.54f,.48f,.18f),current.Health==0?26:7);
                    Sound(1,point);
                }
            if(level>0 && previous!=null && previous.ConfigRevision==view.ConfigRevision && view!=previous &&
                previous.EffectsThrough==view.EffectsThrough)
                FieldService(previous,view);
            if (level > 0 && (view != previous || changed)) Maintenance(view);
            if (view == previous) return;
            // Each seat receives its own increasing serial stream. Consume even
            // stale and muted events once so a repeated history cannot replay them.
            foreach (var action in view.Events)
            {
                if (action.Serial <= serial || action.Tick > view.Tick) continue;
                serial = action.Serial;
                if (view.Tick - action.Tick > window || action.Target <= 0) continue;
                if (action.Repaired != 0)
                {
                    if (level > 0 && action.Repaired > 0 && action.Damage == 0 && !action.Lethal &&
                        action.Source > 0 && action.Source != action.Target)
                        PaidRepair(view, action);
                }
                else if (action.Damage > 0) Emit(view, action, now);
            }
            previous = view;
        }

        // A destroyed actor may already be absent. Only look up its size and
        // role by stable ID. Both world positions always come from the event.
        private Contact? Body(DuelView view, int id) =>
            RidgeSelection.Find(view, id) ?? (previous == null ? null : RidgeSelection.Find(previous, id));

        // Work progress and pack handoffs are private. Observers get no
        // extra emitter, inventory hint or lingering mark on rediscovery.
        private void FieldService(DuelView old,DuelView next)
        {
            int ticks=next.Tick-old.Tick;
            foreach(var unit in next.Units)
            {
                if(unit.Seat!=next.Seat || unit.Health<=0) continue;
                if(unit.Kind==Hull.Scout)
                {
                    bool pulse=ticks>0 && old.Tick/Duel.Rate!=next.Tick/Duel.Rate;
                    if(!pulse && !unit.Jamming) continue;
                    var prior=Body(old,unit.Id);
                    if(prior==null || unit.State!=Work.Idle || (!pulse && prior.Jamming)) continue;
                    var antenna=field.Ground(unit.X,unit.Y)+Vector3.up*(RidgeField.Height(next,unit)+.34f);
                    Burst(weld,antenna,Vector3.up,unit.Jamming?new Color(1,.48f,.08f):new Color(.35f,.85f,1),unit.Jamming?10:3);
                    continue;
                }
                if(unit.Kind!=Hull.Worker || ticks<=0) continue;
                var previousCrew=Body(old,unit.Id);
                if(previousCrew==null) continue;
                if(previousCrew.ResupplyId>0 && unit.AmmoPack!=previousCrew.AmmoPack)
                {
                    bool load=unit.AmmoPack>previousCrew.AmmoPack;
                    var receiver=load?unit:Body(next,previousCrew.ResupplyId);
                    if(receiver!=null && receiver.Seat==next.Seat)
                    {
                        var point=field.Ground(receiver.X,receiver.Y)+Vector3.up*RidgeField.Height(next,receiver);
                        Burst(weld,point,Vector3.up,new Color(1,.74f,.33f),load?7:12);
                    }
                }
                if(!unit.Capturing || unit.WorkTicks<=0 || unit.State!=Work.Salvage ||
                    unit.WreckId!=previousCrew.WreckId || !previousCrew.Capturing ||
                    previousCrew.WorkTicks>0 && (unit.WorkTicks>=previousCrew.WorkTicks || next.Tick/5==old.Tick/5)) continue;
                foreach(var wreck in next.Wrecks)
                    if(wreck.Id==unit.WreckId && wreck.Reusable)
                    {
                        Burst(weld,field.Ground(wreck.X,wreck.Y)+Vector3.up*.24f,Vector3.up,new Color(.38f,.8f,1),12);
                        break;
                    }
            }
        }

        private ParticleSystem Plume()
        {
            // The URP default particle material is Editor-only. Layer faint,
            // rotating wisps in the same runtime depth-tested material as fire.
            var system = Emitter("Damaged works", 14, 1.65f, 1.45f, .49f, 0);
            var main = system.main;
            main.maxParticles = 128;
            main.startRotation = new ParticleSystem.MinMaxCurve(0, 2 * Mathf.PI);
            var growth = system.sizeOverLifetime;
            growth.size = new ParticleSystem.MinMaxCurve(1, AnimationCurve.EaseInOut(0, .36f, 1, 1.48f));
            var gradient = new Gradient();
            gradient.SetKeys(new[] { new GradientColorKey(Color.white, 0), new GradientColorKey(Color.gray, 1) },
                new[] { new GradientAlphaKey(.12f, 0), new GradientAlphaKey(.08f, .41f), new GradientAlphaKey(0, 1) });
            var fade = system.colorOverLifetime;
            fade.enabled = true;
            fade.color = new ParticleSystem.MinMaxGradient(gradient);
            var noise = system.noise;
            noise.enabled = true;
            noise.quality = ParticleSystemNoiseQuality.Low;
            noise.strength = .22f;
            noise.frequency = .55f;
            system.GetComponent<ParticleSystemRenderer>().renderMode = ParticleSystemRenderMode.Billboard;
            return system;
        }

        // A pad keeps one plume only while its *same* completed, damaged
        // occupant is visible. Never infer a structure from the fixed terrain.
        private void Maintenance(DuelView view)
        {
            int observed = 0;
            foreach (var u in view.Units)
            {
                int pad = u.Pad;
                if ((uint)pad >= smoke.Length || RidgeStats.Mobile(u.Kind) || u.BuildTicks != 0 ||
                    u.Health <= 0 || u.Maximum <= 0 || u.Health > .65f * u.Maximum) continue;
                observed |= 1 << pad;
                if (occupant[pad] != u.Id)
                {
                    smoke[pad]?.Clear(false);
                    occupant[pad] = u.Id;
                    nextPuff[pad] = view.Tick;
                }
                if (view.Tick < nextPuff[pad]) continue;
                var emitter = smoke[pad] ??= Plume();
                // Fixed tower bearing or the weathered corner of the canopy.
                Vector3 vent = field.Member(u) + (u.Kind == Hull.Tower
                    ? new Vector3(.34f, 2.53f, 0) : new Vector3(1.58f, 3.625f, -1.27f));
                bool critical = u.Health <= .3f * u.Maximum;
                Burst(emitter, vent, new Vector3(.28f, 1, .12f),
                    critical ? new Color(.05f, .047f, .043f) : new Color(.25f, .26f, .27f), critical ? 6 : 4);
                nextPuff[pad] = view.Tick + (critical ? 3 : 5);
            }
            for (int pad = 0; pad < smoke.Length; pad++)
            {
                if (occupant[pad] == 0 || (observed & (1 << pad)) != 0) continue;
                smoke[pad]?.Clear(false);
                occupant[pad] = 0;
            }

            var before = previous;
            if (before == null || view.Tick <= before.Tick || view.Tick - before.Tick > window) return;
            foreach (var worker in before.Units)
            {
                // Blue sparks mark an observed service interval only. Approach,
                // a fresh assignment and a health edit cannot finish a repair.
                if (worker.Seat != view.Seat || worker.Kind != Hull.Worker || worker.State != Work.Repair ||
                    worker.WorkTicks <= 0 || worker.RepairId <= 0) continue;
                var crew = RidgeSelection.Find(view, worker.Id);
                var target = RidgeSelection.Find(view, worker.RepairId);
                if (crew == null || target == null || target.Seat != view.Seat ||
                    target.Health <= 0 || target.BuildTicks != 0 || target.Health >= target.Maximum ||
                    crew.State != Work.Repair || crew.RepairId != target.Id ||
                    crew.WorkTicks <= 0 || crew.WorkTicks >= worker.WorkTicks) continue;
                int period = level == 2 ? 4 : 8;
                if ((view.Tick + crew.Id) / period == (before.Tick + crew.Id) / period) continue;
                Repair(view, field.Member(crew), field.Member(target), target, false);
            }
        }

        // A short repair can start and finish between snapshots. The owner-only
        // payment record survives a new order, a retune and either unit's loss.
        // Look up shape only. Never move the weld to a later position.
        private void PaidRepair(DuelView view, BattleEvent action)
        {
            var worker = Body(view, action.Source);
            var target = Body(view, action.Target);
            if (worker != null && (worker.Seat != view.Seat || worker.Kind != Hull.Worker)) return;
            if (target != null && target.Seat != view.Seat) return;
            Repair(view, field.Ground(action.X, action.Y), field.Ground(action.TX, action.TY), target, true);
        }

        private void Repair(DuelView view, Vector3 origin, Vector3 center, Contact? target, bool restored)
        {
            Vector3 from = Vector3.ProjectOnPlane(origin - center, Vector3.up);
            Vector3 point;
            if (target == null) point = center + Vector3.up * .5f;
            else if (target.Kind == Hull.Base || target.Kind == Hull.Depot)
            {
                // The outpost canopy is mounted backwards on the same slab.
                float facing = target.Kind == Hull.Base ? 1 : -1;
                float z = from.z * facing < -.35f ? -1.48f : .78f;
                point = center + new Vector3(Mathf.Sign(from.x) * 1.82f, .68f, facing * z);
            }
            else if (target.Kind == Hull.Tower)
            {
                // WatchTowerCU straddles an open arch. Place the arc on the
                // near blue shoe. WatchTowerFS has one bronze central collar.
                if (view.Own == Side.Custodians)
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
            Burst(weld, point, Vector3.up + from.normalized * .55f,
                restored ? new Color(.5f, 1, .71f) : new Color(.47f, .84f, 1), restored ? 13 : 5);
        }

        private static Vector3 Port(DuelView view, Contact? unit, Vector3 ground, Vector3 aim)
        {
            if (unit == null) return ground + Vector3.up * .5f;
            if (unit.Kind == Hull.Tower || unit.Kind == Hull.Base)
                return RidgeIndustry.Muzzle(unit.Kind, ground, aim);
            if (unit.Kind == Hull.Patrol || unit.Kind == Hull.Heavy)
            {
                // Front optic of the shared walker at its .75 field scale.
                return ground + Vector3.up * .84f + aim * .479f + Vector3.Cross(Vector3.up, aim) * .064f;
            }
            return ground + Vector3.up * RidgeField.Height(view, unit) + aim * RidgeField.Radius(view, unit);
        }

        private void Emit(DuelView view, BattleEvent shot, float now)
        {
            var victim = Body(view, shot.Target);
            float height = victim == null ? .5f : RidgeField.Height(view, victim);
            Vector3 hit = field.Ground(shot.TX, shot.TY) + Vector3.up * height;
            Vector3 normal = Vector3.up;
            if (shot.Source > 0)
            {
                var actor = Body(view, shot.Source);
                Vector3 origin = field.Ground(shot.X, shot.Y);
                Vector3 aim = Vector3.ProjectOnPlane(hit - origin, Vector3.up).normalized;
                Vector3 port = Port(view, actor, origin, aim);
                if (!shot.Lethal && victim != null)
                    hit -= aim * Mathf.Min(RidgeField.Radius(view, victim), .45f * Vector3.Distance(port, hit));
                normal = (Vector3.up - aim * .88f).normalized;
                if ((hit - port).sqrMagnitude > .001f)
                {
                    Streak(port, hit, now);
                    Burst(muzzle, port, hit - port, new Color(1, .89f, .51f), 4);
                }
                Sound(0, port);
            }
            else
            {
                // No lookup, bearing, launch cue or audio for a redacted source.
                // A symmetric upward burst still reads over the struck housing.
                // The contact already includes the observed body's height.
            }
            Burst(impact, hit, normal, new Color(1, .68f, .25f), 7);
            if (shot.Lethal)
                Burst(fracture, hit, Vector3.up, new Color(1, .36f, .074f), 26);
            Sound(shot.Lethal ? 2 : 1, hit);
        }

        private void Burst(ParticleSystem system, Vector3 point, Vector3 direction, Color color, int count)
        {
            if (level == 0) return;
            system.transform.SetPositionAndRotation(point, Quaternion.FromToRotation(Vector3.forward, direction));
            system.Emit(new ParticleSystem.EmitParams { startColor = color }, level == 2 ? count : (count + 2) / 3);
        }

        private void Streak(Vector3 start, Vector3 end, float now)
        {
            int i = 0;
            while (i < allocated && expires[i] > now) i++;
            if (i == lines.Length) return; // Keep every impact even if the tracer pool is full.
            if (i == allocated)
            {
                var beam = Child("Instant fire").AddComponent<LineRenderer>();
                Configure(beam);
                beam.useWorldSpace = true;
                beam.positionCount = 2;
                beam.widthCurve = AnimationCurve.Linear(0, .48f, 1, 1);
                beam.startColor = new Color(1, .72f, .31f, .38f);
                beam.endColor = new Color(1, .95f, .77f, .97f);
                lines[allocated++] = beam;
            }
            var line = lines[i];
            float depth = Vector3.Distance(field.Lens.transform.position, (start + end) * .5f);
            widths[i] = Mathf.Clamp(depth * .00085f, .016f, .16f);
            line.widthMultiplier = widths[i];
            line.SetPosition(0, start);
            line.SetPosition(1, end);
            expires[i] = now + Exposure;
            line.enabled = true;
        }

        private void Sound(int kind, Vector3 point)
        {
            if (!audible) return;
            // The listener lives on DuelDesk, not the movable camera. Follow
            // the field mix's stereo approach and pan from the active lens.
            Vector3 p = field.Lens.WorldToViewportPoint(point);
            AudioSource? free = null;
            for (int i = kind * 2; i < kind * 2 + 2; i++)
            {
                var voice = voices[i];
                if (!voice.isPlaying) free = voice;
                else if ((voice.transform.position - point).sqrMagnitude < 25) return;
            }
            if (free == null) return;
            free.transform.position = point;
            free.panStereo = Mathf.Clamp((p.x - .5f) * 1.35f, -.85f, .85f) * (p.z < 0 ? -1 : 1);
            free.volume = p.z <= 0 || p.x < 0 || p.x > 1 || p.y < 0 || p.y > 1
                ? .28f : Mathf.Lerp(1, .54f, Mathf.InverseLerp(12, 135, p.z));
            free.Play();
        }

        private void Silence()
        {
            foreach (var voice in voices) voice.Stop();
        }

        private void Clear()
        {
            serial = retired = 0;
            Retire();
        }

        private void Retire()
        {
            previous = null;
            for (int i = 0; i < allocated; i++)
            {
                lines[i].enabled = false;
                expires[i] = 0;
            }
            ClearParticles();
            elapsed = 0;
            Silence();
        }

        private void ClearParticles()
        {
            foreach (var system in particles) system.Clear(false);
            Array.Clear(occupant, 0, occupant.Length);
        }

        public void Dispose()
        {
            if (root != null) Object.Destroy(root.gameObject);
            Object.Destroy(ink);
            Object.Destroy(glints);
            foreach (var clip in clips) Object.Destroy(clip);
        }
    }
}
