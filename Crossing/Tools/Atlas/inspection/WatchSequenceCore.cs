// Diagnostic-only member of Crossing.Core. Never serialize authority into a seat report.
namespace Crossing
{
    public sealed partial class RidgeWatch
    {
        public static RidgeWatch OpenInspection(byte[] data, out RecordedMatch recording)
        {
            recording = RecordedMatch.Read(data);
            return new RidgeWatch(recording, true);
        }

        public string StopFingerprint() => RecordedMatch.Hex(MatchRecording.Fingerprint(game.SaveState()));
    }
}
