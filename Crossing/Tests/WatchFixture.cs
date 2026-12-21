#nullable enable
namespace Crossing
{
    public sealed partial class RidgeWatch
    {
        // Access the real clock's match only in the check assembly.
        internal Duel WatchFixture => game;

        // A fault may have moved the cursor. Inspect its coordinates without
        // reading any state through the invalidated viewer.
        internal (int Tick, int Applied)? ReplayPosition =>
            cursor == null ? null : (cursor.Tick, cursor.Applied);
    }
}
