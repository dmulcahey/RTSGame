#if UNITY_INCLUDE_TESTS
#nullable enable
using System.Collections.Generic;
using NUnit.Framework;

namespace Crossing.Editor
{
    public sealed class RidgeSelectionTests
    {
        [Test]
        public void FindUsesOnlyThePublishedRoster()
        {
            var own = new Contact { Id = 7, Health = 12 };
            var lost = new Contact { Id = int.MaxValue, Health = 4, Seat = 1, Sighting = 9, SeenFrom = 11 };
            var dead = new Contact { Id = 22, Health = 0 };
            var report = new DuelView { Tick = 12, Seat = 0, Units = new[] { lost, own, dead } }.PairedView();
            var retained = report.WithEvents(new[] { new BattleEvent { Tick = 12 } });
            var privateOwner = new Contact { Id = lost.Id, Seat = 1, Health = 4, Cargo = 20 };
            var rival = new DuelView { Tick = report.Tick, Seat = 1, Units = new[] { privateOwner } }.PairedView();
            Assert.AreSame(lost,RidgeSelection.Find(report,lost.Id));
            Assert.AreSame(privateOwner,RidgeSelection.Find(rival,lost.Id));
            Assert.IsNull(RidgeSelection.Find(rival,own.Id));
            Assert.IsNull(RidgeSelection.Find(report,dead.Id));

            var selected = new HashSet<int> { own.Id, lost.Id, dead.Id, 5, 0, -1 };
            RidgeSelection.Prune(report,selected);
            CollectionAssert.AreEquivalent(new[] { own.Id },selected);

            // A new roster can arrive while paused. Event copies still see
            // exactly the observation they were delivered with.
            report.Units = new[] { own };
            Assert.IsNull(RidgeSelection.Find(report,lost.Id));
            Assert.AreSame(lost,RidgeSelection.Find(retained,lost.Id));
            var returned = new Contact { Id = lost.Id, Health = 3, Seat = 1, Sighting = 10, SeenFrom = 12 };
            report.Units = new[] { own, returned };
            Assert.AreSame(returned,RidgeSelection.Find(report,lost.Id));
            Assert.IsFalse(lost.SameSighting(RidgeSelection.Find(report,lost.Id)));
            Assert.AreSame(lost,RidgeSelection.Find(retained,lost.Id));
            Assert.AreSame(privateOwner,RidgeSelection.Find(rival,lost.Id));
            CollectionAssert.AreEqual(new[] { lost, own, dead },retained.Units);
        }

        [Test]
        public void DenseIdsPreserveOrderAndHolesAtTheIdLimit()
        {
            const int high = int.MaxValue;
            var last = new Contact { Id = high, Health = 5 };
            var first = new Contact { Id = high-3, Health = 10 };
            var dead = new Contact { Id = high-1, Health = -1 };
            var report = new DuelView { Units = new[] { last, first, dead } }.PairedView();
            Assert.AreSame(first,RidgeSelection.Find(report,first.Id));
            Assert.AreSame(last,RidgeSelection.Find(report,last.Id));
            Assert.IsNull(RidgeSelection.Find(report,high-2));
            Assert.IsNull(RidgeSelection.Find(report,1));
            Assert.IsNull(RidgeSelection.Find(report,dead.Id));
            CollectionAssert.AreEqual(new[] { last, first, dead },report.Units);
            report.Units = System.Array.Empty<Contact>();
            Assert.IsNull(RidgeSelection.Find(report,last.Id));
        }
    }
}
#endif
