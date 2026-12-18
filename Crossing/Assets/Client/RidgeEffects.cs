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

        // One response spends one particle on the point of contact. The rest
        // leave that point under the stock emitter's cone, gravity and fade.
        // Diameters are in metres. The renderer caps their close-up coverage.
        private readonly struct Response
        {
            internal readonly int Count;
            internal readonly float Diameter;
            internal readonly Color Contact, Ejecta;

            internal Response(int count, float diameter, Color contact, Color ejecta)
            {
                Count = count;
                Diameter = diameter;
                Contact = contact;
                Ejecta = ejecta;
            }

            internal Response Resize(int count, float diameter) => new(count, diameter, Contact, Ejecta);
        }

        private readonly struct Shell
        {
            internal readonly Response Hit, Failure;

            internal Shell(Color chip, Color debris)
            {
                Hit = new Response(7, .18f, new Color(1, .88f, .61f), chip);
                Failure = new Response(26, .27f, new Color(1, .68f, .26f), debris);
            }
        }

        // Paint belongs to the observed shell, never to the side of the map.
        private static readonly Shell
            Ivory = new(new Color(.89f, .90f, .87f), new Color(.74f, .80f, .89f)),
            Basalt = new(new Color(.78f, .60f, .27f), new Color(.47f, .40f, .32f)),
            Metal = new(new Color(.79f, .76f, .68f), new Color(.59f, .54f, .48f));

        private static readonly Response
            ShotFlash = new(4, .16f, new Color(1, .96f, .81f), new Color(1, .73f, .35f)),
            Splinters = new(7, .12f, new Color(.83f, .66f, .38f), new Color(.63f, .49f, .27f)),
            Branches = new(26, .22f, new Color(.84f, .68f, .41f), new Color(.44f, .51f, .24f)),
            ShortCircuit = new(7, .17f, new Color(.86f, .95f, 1), new Color(1, .66f, .24f)),
            RelayFailure = ShortCircuit.Resize(26, .26f),
            Working = new(5, .10f, new Color(.83f, .95f, 1), new Color(.48f, .80f, 1)),
            Restored = new(13, .14f, new Color(.78f, 1, .91f), new Color(.44f, .94f, .76f)),
            Fitting = Working.Resize(12, .12f),
            Pickup = new(7, .10f, new Color(1, .91f, .63f), new Color(.75f, .56f, .31f)),
            Delivery = Pickup.Resize(12, .13f),
            Listening = new(3, .07f, new Color(.68f, .92f, 1), new Color(.35f, .85f, 1)),
            Jamming = new(10, .10f, new Color(1, .78f, .40f), new Color(1, .48f, .08f)),
            Vapour = new(4, 0, Color.clear, new Color(.33f, .35f, .37f)),
            Soot = new(6, 0, Color.clear, new Color(.10f, .094f, .085f));

        private readonly RidgeField field;
        private readonly Transform desk, root;
        private readonly Material ink = new Material(Resources.Load<Shader>("Mark"));
        private readonly Material glints = new Material(Resources.Load<Shader>("Mark"));
        private const int Works = RidgeSiting.MaxStructures * RidgeMap.Players;
        private readonly List<ParticleSystem> particles = new(4 + Works);
        private readonly ParticleSystem muzzle, impact, fracture, weld;
        private readonly Dictionary<int, (ParticleSystem Emitter,int Next)> smoke = new(Works);
        private readonly Stack<ParticleSystem> unused = new(Works);
        private readonly List<int> expired = new(Works);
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
            muzzle = Emitter("Discharge", arc: 14, duration: .096f, speed: 3.7f, size: .048f,
                             gravity: 0, stretch: .018f, screenLimit: .016f);
            impact = Emitter("Armour chips", arc: 51, duration: .29f, speed: 3.4f, size: .054f,
                             gravity: 1, stretch: .021f, screenLimit: .017f);
            fracture = Emitter("Hull failure", arc: 79, duration: .61f, speed: 4.7f, size: .088f,
                               gravity: 1, stretch: .012f, screenLimit: .021f);
            weld = Emitter("Service arc", arc: 41, duration: .185f, speed: 1.47f, size: .023f,
                           gravity: 1, stretch: .021f, screenLimit: .011f);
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
            main.maxParticles = plume ? 128 : 1024;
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
            // Let a visible chip cool away even where the renderer enforces
            // a minimum diameter. No additive layer, light or depth copy.
            var gradient = new Gradient();
            gradient.SetKeys(new[] { new GradientColorKey(Color.white, 0), new GradientColorKey(Color.gray, 1) },
                new[] { new GradientAlphaKey(plume ? .19f : 1, 0),
                        new GradientAlphaKey(plume ? .12f : .83f, .39f), new GradientAlphaKey(0, 1) });
            var fade = system.colorOverLifetime;
            fade.enabled = true;
            fade.color = new ParticleSystem.MinMaxGradient(gradient);
            var renderer = system.GetComponent<ParticleSystemRenderer>();
            Configure(renderer);
            renderer.sharedMaterial = glints;
            renderer.renderMode = plume ? ParticleSystemRenderMode.Billboard : ParticleSystemRenderMode.Stretch;
            renderer.lengthScale = 1;
            renderer.velocityScale = stretch;
            renderer.minParticleSize = plume ? .0009f : .00135f;
            renderer.maxParticleSize = screenLimit;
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
                    // Direction comes from the viewer, never an unobserved attacker.
                    bool civil=RidgeFeature.Relay(i);
                    var eye=field.Lens.transform.position;
                    var edge=civil ? view.Layout.ServicePoint(RidgeFeature.Bank(i))
                        : RidgeFeature.Point(view.Layout,i,RidgeLayout.OriginX+Mathf.RoundToInt(eye.x*1000),
                        RidgeLayout.SouthY-view.Layout.Station-Mathf.RoundToInt(eye.z*1000));
                    var point=field.Ground(edge.X,edge.Y);
                    point+=Vector3.up*(civil?1.5f:2.2f);
                    // A relay shorts at its fitting. Torn foliage falls from
                    // the exposed edge without a flash or an incoming trail.
                    if (civil)
                        Burst(impact, point, Vector3.up, current.Health == 0 ? RelayFailure : ShortCircuit);
                    else
                        Burst(fracture, point, Vector3.up, current.Health == 0 ? Branches : Splinters);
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
                    var prior=RidgeSelection.Find(old,unit.Id);
                    if(prior==null || unit.State!=Work.Idle || (!pulse && prior.Jamming)) continue;
                    var antenna=field.Ground(unit.X,unit.Y)+Vector3.up*(RidgeField.Height(next,unit)+.34f);
                    Burst(weld, antenna, Vector3.up, unit.Jamming ? Jamming : Listening);
                    continue;
                }
                if(unit.Kind!=Hull.Worker || ticks<=0) continue;
                var previousCrew=RidgeSelection.Find(old,unit.Id);
                if(previousCrew==null) continue;
                if(previousCrew.ResupplyId>0 && unit.AmmoPack!=previousCrew.AmmoPack)
                {
                    bool load=unit.AmmoPack>previousCrew.AmmoPack;
                    var receiver=load?unit:Body(next,previousCrew.ResupplyId);
                    if(receiver!=null && receiver.Seat==next.Seat)
                    {
                        var point=field.Ground(receiver.X,receiver.Y)+Vector3.up*RidgeField.Height(next,receiver);
                        Burst(weld, point, Vector3.up, load ? Pickup : Delivery);
                    }
                }
                if(!unit.Capturing || unit.WorkTicks<=0 || unit.State!=Work.Salvage ||
                    unit.WreckId!=previousCrew.WreckId || !previousCrew.Capturing ||
                    previousCrew.WorkTicks>0 && (unit.WorkTicks>=previousCrew.WorkTicks || next.Tick/5==old.Tick/5)) continue;
                foreach(var wreck in next.Wrecks)
                    if(wreck.Id==unit.WreckId && wreck.Reusable)
                    {
                        Burst(weld, field.Ground(wreck.X, wreck.Y) + Vector3.up * .24f, Vector3.up, Fitting);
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
        private static Vector3 Vent(Hull kind) => kind == Hull.Tower
            ? new Vector3(.34f, 2.53f, 0) : new Vector3(1.58f, 3.625f, -1.27f);

        private static bool Smoking(Contact unit) => !RidgeStats.Mobile(unit.Kind) &&
            unit.BuildTicks == 0 && unit.Health > 0 && unit.Maximum > 0 && unit.Health <= .65f * unit.Maximum;

        // Retire hidden, healed and destroyed actors before issuing a plume.
        // Rebuilding at the very same point must start with a clean emitter.
        private void Maintenance(DuelView view)
        {
            expired.Clear();
            foreach (var current in smoke.Keys)
            {
                var body = RidgeSelection.Find(view,current);
                if (body == null || !Smoking(body)) expired.Add(current);
            }
            foreach (int id in expired)
            {
                var system = smoke[id].Emitter;
                system.Clear(false);
                unused.Push(system);
                smoke.Remove(id);
            }
            foreach (var u in view.Units)
            {
                if (!Smoking(u)) continue;
                bool continuing = smoke.TryGetValue(u.Id,out var state);
                if (continuing && view.Tick < state.Next) continue;
                var emitter = continuing ? state.Emitter : unused.Count != 0 ? unused.Pop() : Plume();
                Vector3 vent = field.Member(u) + Vent(u.Kind);
                bool critical = u.Health <= .3f * u.Maximum;
                Burst(emitter, vent, new Vector3(.28f, 1, .12f), critical ? Soot : Vapour);
                smoke[u.Id] = (emitter,view.Tick + (critical ? 3 : 5));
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
            Repair(view, field.Ground(action.X, action.Y), At(view,target,action.TX,action.TY), target, true);
        }

        private Vector3 At(DuelView view, Contact? body, int x, int y)
        {
            var surface = field.Ground(x,y);
            return body == null || body.X != x || body.Y != y ? surface :
                RidgeIndustry.Bearing(view.Layout,body,surface,out _);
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
            Burst(weld, point, Vector3.up + from.normalized * .55f, restored ? Restored : Working);
        }

        private Vector3 Port(DuelView view, Contact? unit, Vector3 ground, Vector3 aim)
        {
            if (unit == null) return ground + Vector3.up * .5f;
            if (unit.Kind == Hull.Tower || unit.Kind == Hull.Base)
                return RidgeIndustry.Muzzle(unit.Kind, ground, aim);
            if (unit.Kind == Hull.Patrol || unit.Kind == Hull.Heavy)
                return field.CombatPort(view, unit, ground, aim);
            return ground + Vector3.up * RidgeField.Height(view, unit) + aim * RidgeField.Radius(view, unit);
        }

        private void Emit(DuelView view, BattleEvent shot, float now)
        {
            var victim = Body(view, shot.Target);
            float height = victim == null ? .5f : RidgeField.Height(view, victim);
            Vector3 target = At(view,victim,shot.TX,shot.TY);
            Vector3 hit = target + Vector3.up * height;
            Vector3 normal = Vector3.up;
            if (shot.Source > 0)
            {
                var actor = Body(view, shot.Source);
                Vector3 origin = At(view,actor,shot.X,shot.Y);
                Vector3 aim = Vector3.ProjectOnPlane(hit - origin, Vector3.up).normalized;
                Vector3 port = Port(view, actor, origin, aim);
                if (!shot.Lethal && victim != null)
                    hit -= aim * Mathf.Min(RidgeField.Radius(view, victim), .45f * Vector3.Distance(port, hit));
                normal = (Vector3.up - aim * .88f).normalized;
                if ((hit - port).sqrMagnitude > .001f)
                {
                    Streak(port, hit, now);
                    Burst(muzzle, port, hit - port, ShotFlash);
                }
                Sound(0, port);
            }
            // A redacted source has no lookup, bearing, launch cue or tracer.
            // A standing roof would hide a burst inside the crew compartment.
            // Use the same fixed exterior fitting as its visible condition.
            Vector3 surface = shot.Source <= 0 && !shot.Lethal && victim != null &&
                victim.BuildTicks == 0 && !RidgeStats.Mobile(victim.Kind)
                ? target + Vent(victim.Kind) : hit;
            var shell = victim == null ? Metal :
                (victim.Seat == view.Seat ? view.Own : view.Rival) == Side.Custodians ? Ivory : Basalt;
            Burst(impact, surface, normal, shell.Hit);
            if (shot.Lethal) Burst(fracture, hit, Vector3.up, shell.Failure);
            Sound(shot.Lethal ? 2 : 1, hit);
        }

        private void Burst(ParticleSystem system, Vector3 point, Vector3 direction, in Response response)
        {
            if (level == 0) return;
            system.transform.SetPositionAndRotation(point, Quaternion.FromToRotation(Vector3.forward, direction));
            int count = level == 2 ? response.Count : (response.Count + 2) / 3;
            if (response.Diameter > 0)
            {
                // Stock world-space emission fixes the contact to its event
                // coordinate while the same pool immediately serves other actors.
                system.Emit(new ParticleSystem.EmitParams
                {
                    position = point,
                    velocity = direction.normalized * .12f,
                    startLifetime = Exposure,
                    startSize = response.Diameter,
                    startColor = response.Contact
                }, 1);
                count--;
            }
            if (count > 0)
                system.Emit(new ParticleSystem.EmitParams { startColor = response.Ejecta }, count);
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
            foreach (var state in smoke.Values) unused.Push(state.Emitter);
            smoke.Clear();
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
