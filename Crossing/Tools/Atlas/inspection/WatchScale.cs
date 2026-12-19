// Optional data on an ordinary Watch stop. stage.py installs this file only
// in a disposable diagnostic project. The seat report never receives a fit.
#nullable enable
using System;
using System.IO;
using System.Linq;
using UnityEngine;

namespace Crossing
{
    internal sealed partial class RidgeIndustry
    {
        internal int[] ScaleReaders(RidgeScaleSnapshot expected, RidgeScaleFit component)
        {
            if (lifts.Scale.PresentationRevision != expected.PresentationRevision ||
                buildings.Values.Any(site => !site.Matches(expected)))
                throw new InvalidDataException("The live building fits did not finish refreshing.");
            return buildings.Where(pair => pair.Value.Kind is Hull.Base or Hull.Tower &&
                (component.Policy == RidgeFitPolicy.Entrance ||
                 expected.For(pair.Value.Faction, pair.Value.Kind).Key + "/gun" == component.Key))
                .Select(pair => pair.Key).OrderBy(id => id).ToArray();
        }
    }

    internal sealed partial class DuelDesk
    {
        [Serializable] private sealed class ScaleStop
        {
            public int generation, picked;
            public int[] consumers = Array.Empty<int>();
            public string physical = "", presentation = "", previous = "";
            public double settledMs;
        }

        private sealed class ScaleSession
        {
            private RidgeScaleSnapshot? original, current;
            private int generation;
            private long start;
            private ScaleStop? result;

            internal void Begin(StopShot shot, RidgeWatch player, RidgeField field, DuelView report,
                                RidgeIndustry industry, Contact? actor)
            {
                start = System.Diagnostics.Stopwatch.GetTimestamp();
                if (shot.generation != ++generation || actor == null || actor.Seat != shot.pov ||
                    actor.Kind is not (Hull.Base or Hull.Tower) || actor.BuildTicks != 0 ||
                    shot.pov != report.Seat || !player.PlaybackPaused)
                    throw new InvalidDataException("Wrong scale generation, owner, hold or subject.");
                var before = field.Presentation;
                original ??= before;
                if (before.PresentationRevision != (shot.action == "seek" ? original : current)!.PresentationRevision ||
                    before.PhysicalRevision != original.PhysicalRevision)
                    throw new InvalidDataException("Stale scale revision or incomplete replay reset.");
                var fit = original.Component(shot.component);
                if (fit.Policy != RidgeFitPolicy.Entrance &&
                    original.For(report.Own, actor.Kind).Key + "/gun" != fit.Key)
                    throw new InvalidDataException("The selected assembly does not read " + fit.Key);
                int? Axis(int i) => shot.mm[i] == 0 ? null : shot.mm[i];
                var next = shot.mm.Length == 0 ? original : original.With(
                    new RidgeScaleEdit(fit.Key, Axis(0), Axis(1), Axis(2),
                        socketY: shot.hasSocket ? shot.socketY : null));
                if (!field.ReplacePresentation(report, next, before.PresentationRevision, player.PlaybackPaused) ||
                    field.Presentation.PresentationRevision != next.PresentationRevision)
                    throw new InvalidDataException("Failed to adopt the requested fit.");
                current = next;
                result = new ScaleStop {
                    generation = generation, previous = before.PresentationRevision,
                    physical = next.PhysicalRevision, presentation = next.PresentationRevision,
                    consumers = industry.ScaleReaders(next, fit)
                };
                if (!result.consumers.Contains(actor.Id))
                    throw new InvalidDataException("Missing live consumer for " + fit.Key);
            }

            internal ScaleStop Capture(RidgeField field, DuelView report, Contact actor)
            {
                if (field.Presentation.PresentationRevision != current!.PresentationRevision)
                    throw new InvalidDataException("Lost scale revision before readback.");
                if (result!.picked == 0)
                {
                    var size = current.For(report.Own, actor.Kind);
                    var point = field.Member(actor) + Vector3.up * (.5f * size.HeightM);
                    result.picked = RidgeSelection.Pick(field, report, field.Lens.WorldToScreenPoint(point));
                    if (result.picked != actor.Id)
                        throw new InvalidDataException($"Pick returned {result.picked}, expected {actor.Id}.");
                    result.settledMs = (System.Diagnostics.Stopwatch.GetTimestamp() - start) *
                        (1000d / System.Diagnostics.Stopwatch.Frequency);
                }
                return result;
            }

            // Do not submit the batch until the host has decoded the actual
            // probe, checked its triangles, and verified suppression and reset.
            internal void Probe(string folder, string hash)
            {
                if (generation != 1) return;
                var path = Path.Combine(folder, "probe.ok");
                var wait = System.Diagnostics.Stopwatch.StartNew();
                while (!File.Exists(path))
                {
                    if (wait.Elapsed.TotalSeconds > 90) throw new TimeoutException("Missing Watch probe acknowledgement.");
                    System.Threading.Thread.Sleep(20);
                }
                if (File.ReadAllText(path) != hash) throw new InvalidDataException("Wrong Watch probe acknowledgement.");
            }
        }
    }
}
