#nullable enable
using System.Collections.Generic;
using UnityEngine;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        // The incident owner authorizes and groups attacks. This listener gets the
        // urgency only. A hidden weapon cannot change the defending seat's tone.
        internal struct AttackWindow
        {
            private IncidentUrgency peak;
            private double through;

            // Drain even while muted. Only renewed danger can start a tone,
            // so an informational impact cannot mask a simultaneous attack.
            internal static IncidentUrgency TakeHighest(RidgeIncidents.Read log)
            {
                var urgency = IncidentUrgency.Information;
                while (log.TakeAlert(out var item))
                    if (item.Urgency > urgency) urgency = item.Urgency;
                return urgency;
            }

            internal readonly bool Allows(DuelView? current, DuelView report, IncidentUrgency urgency,
                bool muted, double now) =>
                !muted && ReferenceEquals(current, report) && !report.IsAllSeatsObserver &&
                report.Map == Arena.Ridge && report.InPlay(report.Seat) &&
                urgency is IncidentUrgency.Moderate or IncidentUrgency.High or IncidentUrgency.Critical &&
                (now >= through || urgency > peak);

            internal void Begin(IncidentUrgency urgency, double end)
            {
                peak = urgency;
                through = end;
            }
        }

        private AttackWindow warnings;
        private Dictionary<(Side, IncidentUrgency), AudioClip>? attackTones;

        private void StartAttackAudio()
        {
            if (AudioSettings.outputSampleRate <= 0) return;
            // Authored command tones, not speech. Closely spaced damped modes
            // distinguish ceramic from brass. The critical signal repeats once.
            attackTones = new()
            {
                [(Side.Custodians, IncidentUrgency.Moderate)] =
                    FieldSounds.Signal("Ceramic contact", .09f, .006f, .019f, 1270, 1731),
                [(Side.Custodians, IncidentUrgency.High)] =
                    FieldSounds.Signal("Ceramic attack", .14f, .051f, .026f, 1270, 932),
                [(Side.Custodians, IncidentUrgency.Critical)] =
                    FieldSounds.Signal("Ceramic alarm", .18f, .065f, .031f, 1270, 932, 1270, 932),
                [(Side.FarShore, IncidentUrgency.Moderate)] =
                    FieldSounds.Signal("Brass contact", .09f, .006f, .019f, 755, 1034),
                [(Side.FarShore, IncidentUrgency.High)] =
                    FieldSounds.Signal("Brass attack", .14f, .051f, .026f, 755, 1048),
                [(Side.FarShore, IncidentUrgency.Critical)] =
                    FieldSounds.Signal("Brass alarm", .18f, .065f, .031f, 755, 1048, 755, 1048)
            };
        }

        private void ReportAttack(DuelView view, IncidentUrgency urgency)
        {
            if (attackTones == null) return;
            double now = AudioSettings.dspTime;
            if (!warnings.Allows(this.view, view, urgency, audioBus.mute || keys.QuietAttacks, now) ||
                !attackTones.TryGetValue((view.FactionOf(view.Seat), urgency), out var tone)) return;
            // One centred, immediate primary clip on the desk. Keep order
            // acknowledgements as one-shots. Never queue a suppressed warning.
            audioBus.clip = tone;
            audioBus.Play();
            warnings.Begin(urgency, now + tone.length);
        }

        private void ClearAttackAudio()
        {
            warnings = default;
            if (audioBus == null || audioBus.clip == null) return;
            audioBus.Stop();
            audioBus.clip = null;
        }

        private void ReleaseAttackAudio()
        {
            ClearAttackAudio();
            if (attackTones == null) return;
            foreach (var tone in attackTones.Values) Destroy(tone);
            attackTones = null;
        }
    }
}
