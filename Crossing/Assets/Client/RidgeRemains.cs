#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Crossing
{
    internal sealed partial class RidgeIndustry
    {
        // GridSalvage keeps the fallen unit's id. It does not publish an owner,
        // crew, carried inventory or paint. A freshly discovered frame therefore
        // has stripped metal until a different, witnessed loss replaces it.
        private readonly List<Remains> remains = new();
        private Dictionary<int, Loss> losses = new(), observed = new();
        private DuelView? wreckReport;

        internal readonly struct Loss
        {
            internal readonly Side? Paint;
            internal readonly Quaternion Heading;
            internal readonly Vector3? Coil;
            internal readonly int X, Y;
            internal readonly Hull Kind;

            internal Loss(Wreck w, Side? paint, Quaternion heading, Vector3? coil = null)
            {
                X = w.X;
                Y = w.Y;
                Kind = w.Kind;
                Paint = w.Reusable ? paint : null;
                Heading = heading;
                Coil = coil;
            }

            internal bool Matches(Wreck w) => Kind == w.Kind && X == w.X && Y == w.Y;
        }

        internal static Loss Witness(DuelView? before, DuelView now, Wreck w)
        {
            if (before == null || now.Tick <= before.Tick || now.EventSerial <= before.EventSerial ||
                !w.Reusable || w.Kind is not (Hull.Patrol or Hull.Heavy) ||
                !RidgeSelection.SamePerspective(before, now)) return default;
            // GridSalvage keeps the victim ID and centre. A linked Guard
            // impact reports the swept contact instead. Never infer a shooter
            // or recover paint without the previously reported live victim.
            foreach (var shot in now.Events)
            {
                if (!shot.Lethal || shot.Damage <= 0 || shot.Target != w.Id ||
                    shot.Serial <= before.EventSerial || shot.Serial <= now.EffectsThrough ||
                    shot.Serial > now.EventSerial || shot.Tick < before.Tick || shot.Tick > now.Tick) continue;
                if (shot.Phase != RidgeEventPhase.Instant &&
                    (shot.Phase != RidgeEventPhase.Impact || !shot.ValidPayload())) continue;
                if ((shot.TX != w.X || shot.TY != w.Y) &&
                    (shot.Phase != RidgeEventPhase.Impact || shot.LaunchSerial == 0)) continue;
                var victim = RidgeSelection.Find(before, w.Id);
                if (victim != null && victim.Health > 0 && victim.Kind == w.Kind && victim.InSighting(shot))
                    return new Loss(w, before.FactionOf(victim.Seat),
                        victim.FaceX == 0 && victim.FaceY == 0 ? Quaternion.identity :
                        Quaternion.LookRotation(new Vector3(victim.FaceX, 0, -victim.FaceY)));
            }
            return default;
        }

        private void ClearWrecks()
        {
            TrimWrecks(0);
            wreckReport = null;
            losses.Clear();
            observed.Clear();
        }

        private void PresentWrecks(DuelView view)
        {
            if (wreckReport == view) return;
            if (wreckReport != null && (!RidgeSelection.SamePerspective(wreckReport,view) ||
                wreckReport.Tick > view.Tick ||
                wreckReport.EffectsThrough != view.EffectsThrough || wreckReport.EventSerial > view.EventSerial))
                ClearWrecks();
            // RidgeField.CutView also calls Present(null) for Audience↔West,
            // which otherwise share seat 0. The dictionaries hold one report
            // only. Dropping a record retires its colour, shadow and bearing.
            int slot = 0;
            foreach (var w in view.Wrecks)
            {
                if (w.Amount <= 0 && !w.Reusable) continue;
                if (!losses.TryGetValue(w.Id, out var loss) || !loss.Matches(w))
                    loss = w.Reusable ? Witness(wreckReport, view, w) : default;
                if (slot == remains.Count) remains.Add(new Remains(root, works));
                observed.Add(w.Id, remains[slot++].Place(w, loss, ground, view.Layout));
            }
            TrimWrecks(slot);
            (losses, observed) = (observed, losses);
            observed.Clear();
            wreckReport = view;
        }

        private void TrimWrecks(int count)
        {
            for (int i = count; i < remains.Count; i++) remains[i].Retire();
            remains.RemoveRange(count,remains.Count-count);
        }

        // Only an observed Heavy can contribute a shoulder. The compact
        // folded legs keep the wreck's dimensions. The loose race carried
        // the rotating head, so its bore remains round on a wider chassis.
        internal readonly struct FallenMount
        {
            internal readonly Vector3 Shoulder, Race;

            internal FallenMount(Side side, RidgeSize wreck, Vector3 socket,RidgeScaleSnapshot? scale=null)
            {
                const float stock = RidgeCompany.Scale;
                var fit = RidgeWalkerFit.For(side, Hull.Heavy,scale);
                bool cu = side == Side.Custodians;

                // Span of the fixed Heavy armour / span of the salvaged
                // CombatMantle. Keep the fork's proportions on both axes.
                float span = cu ? .908f : .918f;
                float reach = cu ? .473f : .486f;
                float fold = Mathf.Min((cu ? .92512f : 1.174f) / span,
                    Mathf.Min(wreck.WidthM / (span * fit.Body.x),
                        (wreck.DepthM * .5f - socket.z * stock) / (reach * fit.Body.z)));
                Shoulder = new Vector3(fold * fit.Body.x, fit.Body.y, fold * fit.Body.z) / stock;

                // Swivel base on the authored deck / outer radius of the
                // split arc. The raised torn tab, not the band's flat face,
                // sets the maximum rise above the wreck's Bearing socket.
                float radius = (cu ? .183f : .254f) * fit.Head.x / .209f;
                float rise = Mathf.Min(fit.Head.y, (wreck.HeightM - socket.y * stock) / .1285f);
                Race = new Vector3(radius, rise, radius) / stock;
            }
        }

        // One reusable local bearing for the wreck and the pile of stripped
        // fittings. All native levels share the live walker scale. Nothing
        // enters physics, the command target set or the static reflection bake.
        private sealed class Remains
        {
            private readonly Transform site;
            private readonly Material works;
            private readonly Transform?[] frames = new Transform?[3];
            private Transform? frame, race, cable, ivory, basalt;
            // The exposed ferrule survives as the raised button on the
            // distant kit. The middle of the cable coil is open.
            internal Vector3? Cable => cable!=null && cable.gameObject.activeInHierarchy
                ? cable.TransformPoint(new Vector3(.192f,.058f,.029f)) : null;
            private int x, y;
            private RidgeMap? surface;
            private Quaternion slope;

            internal Remains(Transform root, Material material)
            {
                works = material;
                site = Child(root, "Recoverable equipment");
                site.localScale = Vector3.one * RidgeCompany.Scale;
                Hide();
            }

            internal void Hide()
            {
                Show(site, false);
                surface = null;
            }

            internal void Retire()
            {
                Hide();
                if (Application.isPlaying) UnityEngine.Object.Destroy(site.gameObject);
                else UnityEngine.Object.DestroyImmediate(site.gameObject);
            }

            private static Vector3 Socket(Transform hull, string key) =>
                hull.Find(key) is { } point ? Vector3.Scale(point.localPosition,hull.localScale) :
                    throw new InvalidOperationException("Missing recovery socket " + key);

            internal Loss Place(Wreck w, Loss loss, RidgeField ground, RidgeMap map)
            {
                var heading = loss.Paint.HasValue || loss.Coil.HasValue ? loss.Heading : Quaternion.identity;
                // Grade is allowed to change at the same coordinates when a
                // crossing falls or is rebuilt. Align the entire resting pose.
                if (surface != map || x != w.X || y != w.Y)
                {
                    surface = map;
                    x = w.X;
                    y = w.Y;
                    site.localPosition = ground.Ground(x, y);
                    const int arm = 200;
                    var across = ground.Ground(x + arm, y) - ground.Ground(x - arm, y);
                    var along = ground.Ground(x, y - arm) - ground.Ground(x, y + arm);
                    var up = Vector3.Cross(along, across).normalized;
                    slope = up.y > .95f ? Quaternion.FromToRotation(Vector3.up, up) : Quaternion.identity;
                }
                site.localRotation = slope * heading;
                Transform? nextFrame = null;
                RidgeSize size = default;
                if (w.Reusable)
                {
                    int style = loss.Paint switch { Side.Custodians => 1, Side.FarShore => 2, _ => 0 };
                    string key = style switch { 1 => "WreckCU", 2 => "WreckFS", _ => "WreckBare" };
                    nextFrame = frames[style];
                    if (nextFrame == null)
                    {
                        nextFrame = frames[style] = RidgeKit.Place(site, key, Vector3.zero, works);
                        // The unpainted first sight must give away no identity.
                        // Apply a terminal crease once to the witnessed skin only.
                        if (loss.Paint is Side side) RidgeCondition.Broken(nextFrame,side);
                    }
                    size = map.Scale.Get(style switch
                    {
                        1 => "Wreck-CU", 2 => "Wreck-FS", _ => "Wreck-Bare"
                    });
                    nextFrame.localScale = RidgeKit.Factor(size);
                }
                if (frame != nextFrame)
                {
                    if (frame != null) Show(frame, false);
                    frame = nextFrame;
                    if (frame != null) Show(frame, true);
                }
                bool bearing = frame != null && w.Kind == Hull.Heavy;
                Transform? shoulder = null;
                if (bearing)
                {
                    race ??= RidgeKit.Place(site, "WreckRace", Vector3.zero, works);
                    var pin = Socket(frame!, "Bearing");
                    race.localPosition = pin;
                    if (loss.Paint is Side side)
                    {
                        var mount = new FallenMount(side, size, pin,map.Scale);
                        race.localScale = mount.Race;
                        shoulder = side == Side.Custodians
                            ? ivory ??= RidgeKit.Place(site, "CombatMantleCU", Vector3.zero, works)
                            : basalt ??= RidgeKit.Place(site, "CombatMantleFS", Vector3.zero, works);
                        shoulder.localScale = mount.Shoulder;
                        // Follow the pitch of the fallen crown in RidgeWreckGeometry.
                        // Pivot the fork at the shattered joint, leaving the loose
                        // thrust race resting level across its high edge.
                        var pitch = Quaternion.Euler(8.5f, 0, 0);
                        var seat = Vector3.up * (RidgeCombatMount.Bearing * mount.Shoulder.y);
                        shoulder.SetLocalPositionAndRotation(pin - pitch * seat, pitch);
                    }
                    else race.localScale = frame!.localScale;
                }
                if (race != null) Show(race, bearing);
                if (ivory != null) Show(ivory, shoulder == ivory);
                if (basalt != null) Show(basalt, shoulder == basalt);

                // A new hull can be worth zero. The first successful strip
                // removes the chassis while the remaining stock stays at its
                // observed socket. An unseen strip gives no socket or bearing.
                Vector3? coil = null;
                if (w.Amount > 0)
                {
                    cable ??= RidgeKit.Place(site, "WreckCable", Vector3.zero, works);
                    // The detachable coil keeps its own scale after stripping.
                    // Only its attachment follows the deformed chassis.
                    cable.localScale = RidgeKit.Factor("Wreck-cable",map.Scale);
                    cable.localPosition = frame != null ? Socket(frame, "Cable") : loss.Coil ?? Vector3.zero;
                    coil = cable.localPosition;
                }
                if (cable != null) Show(cable, w.Amount > 0);
                Show(site, true);
                return new Loss(w, loss.Paint, heading, coil);
            }
        }
    }
}
