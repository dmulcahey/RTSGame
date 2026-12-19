#nullable enable
namespace Crossing
{
    public sealed partial class RidgeWatch
    {
        // Access the real clock's match only in the check assembly.
        internal Duel WatchFixture => game;
    }
}
