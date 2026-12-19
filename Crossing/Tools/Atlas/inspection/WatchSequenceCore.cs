// Diagnostic-only member of Crossing.Core. Never serialize authority into a seat report.
namespace Crossing
{
    public sealed partial class RidgeWatch
    {
        public string StopFingerprint() => RecordedMatch.Hex(MatchRecording.Fingerprint(game.SaveState()));
    }
}
