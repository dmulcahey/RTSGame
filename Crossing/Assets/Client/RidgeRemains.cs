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
            internal readonly int X, Y;
            internal readonly Hull Kind;

            internal Loss(Wreck w, Contact victim, DuelView before)
            {
                X = w.X;
                Y = w.Y;
                Kind = w.Kind;
                Paint = victim.Seat == before.Seat ? before.Own : before.Rival;
                Heading = victim.FaceX == 0 && victim.FaceY == 0 ? Quaternion.identity :
                    Quaternion.LookRotation(new Vector3(victim.FaceX, 0, -victim.FaceY));
            }

            internal bool Matches(Wreck w) => Paint.HasValue && Kind == w.Kind && X == w.X && Y == w.Y;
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
                        return new Loss(w, victim, before);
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
            if (wreckReport != null && (wreckReport.Own != view.Own || wreckReport.Rival != view.Rival ||
                wreckReport.EffectsThrough != view.EffectsThrough || wreckReport.EventSerial > view.EventSerial))
                ClearWrecks();
            // RidgeField.CutView also calls Present(null) for Audience↔West,
            // which otherwise share seat 0. The dictionaries hold one report
            // only. Dropping a record retires its colour, shadow and bearing.
            int slot = 0;
            foreach (var w in view.Wrecks)
            {
                if (w.Amount <= 0 && !w.Reusable) continue;
                Loss loss = default;
                if (w.Reusable)
                {
                    if (!losses.TryGetValue(w.Id, out loss) || !loss.Matches(w))
                        loss = Witness(wreckReport, view, w);
                    if (loss.Paint.HasValue) observed.Add(w.Id, loss);
                }
                var site = remains[slot++] ??= new Remains(root, works);
                site.Place(w, loss, ground, view.Layout);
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
                hull.Find(key) is { } point ? point.localPosition :
                    throw new InvalidOperationException("Missing recovery socket " + key);

            internal void Place(Wreck w, Loss loss, RidgeField ground, RidgeMap map)
            {
                var heading = loss.Paint.HasValue ? loss.Heading : Quaternion.identity;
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
                    nextFrame = frames[style] ??= RidgeKit.Place(site, key, Vector3.zero, works);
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
                    race.localPosition = Socket(frame!, "Bearing");
                }
                if (race != null) Show(race, bearing);

                // A new hull can be worth zero. The first successful strip
                // removes the chassis even when there is more than one load.
                if (w.Amount > 0)
                {
                    cable ??= RidgeKit.Place(site, "WreckCable", Vector3.zero, works);
                    cable.localPosition = frame != null ? Socket(frame, "Cable") : Vector3.zero;
                }
                if (cable != null) Show(cable, w.Amount > 0);
                Show(site, true);
            }
        }
    }
}
