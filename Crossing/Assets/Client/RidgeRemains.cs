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
        private readonly Remains?[] remains = new Remains?[RidgeEconomy.Capacity];
        private Dictionary<int, Loss> losses = new(RidgeEconomy.Capacity), observed = new(RidgeEconomy.Capacity);
        private DuelView? wreckReport;
        private int visibleWrecks;

        private readonly struct Loss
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

        private static Loss Witness(DuelView? before, DuelView now, Wreck w)
        {
            if (before == null || now.Tick <= before.Tick || now.EventSerial <= before.EventSerial)
                return default;
            // An impact can be visible while the shooter is redacted. Match
            // only the victim, the actual impact and the prior local contact.
            foreach (var shot in now.Events)
            {
                if (!shot.Lethal || shot.Damage <= 0 || shot.Target != w.Id ||
                    shot.Serial <= before.EventSerial || shot.Serial <= now.EffectsThrough ||
                    shot.Tick < before.Tick || shot.Tick > now.Tick ||
                    shot.TX != w.X || shot.TY != w.Y) continue;
                foreach (var victim in before.Units)
                    if (victim.Id == w.Id && victim.Health > 0 && victim.Kind == w.Kind)
                        return new Loss(w, victim.Seat == before.Seat ? before.Own : before.Rival,
                            victim.FaceX == 0 && victim.FaceY == 0 ? Quaternion.identity :
                            Quaternion.LookRotation(new Vector3(victim.FaceX, 0, -victim.FaceY)));
            }
            return default;
        }

        private void ClearWrecks()
        {
            for (int i = 0; i < visibleWrecks; i++) remains[i]!.Hide();
            visibleWrecks = 0;
            wreckReport = null;
            losses.Clear();
            observed.Clear();
        }

        private void PresentWrecks(DuelView view)
        {
            if (wreckReport == view) return;
            if (wreckReport != null && (wreckReport.PublicAudience != view.PublicAudience ||
                wreckReport.Seat != view.Seat || wreckReport.Tick > view.Tick ||
                wreckReport.Own != view.Own || wreckReport.Rival != view.Rival ||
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
                var site = remains[slot++] ??= new Remains(root, works);
                observed.Add(w.Id, site.Place(w, loss, ground, view.Layout));
            }
            for (int i = slot; i < visibleWrecks; i++) remains[i]!.Hide();
            visibleWrecks = slot;
            (losses, observed) = (observed, losses);
            observed.Clear();
            wreckReport = view;
        }

        // One reusable local bearing for the wreck and the pile of stripped
        // fittings. All native levels share the live walker scale. Nothing
        // enters physics, the command target set or the static reflection bake.
        private sealed class Remains
        {
            private readonly Transform site;
            private readonly Material works;
            private readonly Transform?[] frames = new Transform?[3];
            private Transform? frame, race, cable;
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
                    nextFrame.localScale=map.WorldScale ? RidgeKit.Factor(style switch
                    {
                        1 => "Wreck-CU", 2 => "Wreck-FS", _ => "Wreck-Bare"
                    }) : Vector3.one;
                }
                if (frame != nextFrame)
                {
                    if (frame != null) Show(frame, false);
                    frame = nextFrame;
                    if (frame != null) Show(frame, true);
                }
                bool bearing = frame != null && w.Kind == Hull.Heavy;
                if (bearing)
                {
                    race ??= RidgeKit.Place(site, "WreckRace", Vector3.zero, works);
                    race.localScale = frame!.localScale;
                    race.localPosition = Socket(frame, "Bearing");
                }
                if (race != null) Show(race, bearing);

                // A new hull can be worth zero. The first successful strip
                // removes the chassis while the remaining stock stays at its
                // observed socket. An unseen strip gives no socket or bearing.
                Vector3? coil = null;
                if (w.Amount > 0)
                {
                    cable ??= RidgeKit.Place(site, "WreckCable", Vector3.zero, works);
                    // The detachable coil keeps its own scale after stripping.
                    // Only its attachment follows the deformed chassis.
                    cable.localScale = map.WorldScale ? RidgeKit.Factor("Wreck-cable") : Vector3.one;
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
