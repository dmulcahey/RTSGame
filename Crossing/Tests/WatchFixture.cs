#nullable enable
namespace Crossing
{
    public sealed partial class RidgeWatch
    {
        // Access the real clock's match only in the check assembly.
        internal Duel WatchFixture => game;
        internal Duel.WorldGeneration DisplayedWorld => shown!.World;

        // The worker samples only complete steps. No shared clock, sleeps
        // or changes to the real diagnostic timestamps in a player.
        internal long? StampTicksPerStep { get; set; }
        partial void FixtureStepStamp(ref long stamp)
        {
            if(StampTicksPerStep is long duration) stamp=checked(game.Tick*duration);
        }

        internal (long Credit,bool Pending) LiveBacklog => (credit,advancing!=null);

        // A fault may have moved the cursor. Inspect its coordinates without
        // reading any state through the invalidated viewer.
        internal (int Tick, int Applied)? ReplayPosition =>
            cursor == null ? null : (cursor.Tick, cursor.Applied);
    }
}
