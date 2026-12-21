#if UNITY_INCLUDE_TESTS
#nullable enable
using System;
using NUnit.Framework;

namespace Crossing.Editor
{
    public sealed class RidgeCompanyTests
    {
        [Test]
        public void PriorViewsRequireTheSameActorAndSighting()
        {
            const Side side = Side.Custodians;
            var worker = new RidgeCompany.Chassis(false,false,"WorkerCU");
            var patrol = new RidgeCompany.Chassis(false,false,"PatrolCU");
            var rows = new RidgeCompany.Continuity();
            int count = RidgeCapacity.Render.Walkers;
            long stamp = (long)int.MaxValue + 1;
            int Serial(int i) => i + count;
            void Empty(RidgeCompany.Continuity.Row row)
            {
                Assert.AreEqual((-1,-1,-1),(row.Direct,row.Mirror,row.Motion));
            }

            rows.Begin();
            for (int i = 0; i < count; ++i)
            {
                int index = rows.Add(Serial(i),side,worker,stamp,out var old);
                Empty(old);
                Assert.AreEqual(i,index);
                rows.Current[index].Direct = 0;
                rows.Current[index].Mirror = worker.Policy.Count;
                rows.Current[index].Motion = i;
            }
            Assert.Throws<InvalidOperationException>(() => rows.Add(Serial(count),side,worker,stamp,out _));

            // A removal and an insertion may move a row even when the total
            // and the camera pose haven't changed.
            rows.Begin();
            for (int i = count-1; i > 0; --i)
            {
                int index = rows.Add(Serial(i),side,worker,stamp,out var old);
                Assert.AreEqual((0,worker.Policy.Count,i),(old.Direct,old.Mirror,old.Motion));
                Empty(rows.Current[index]);
                rows.Current[index].Direct = 1;
            }
            rows.Add(Serial(count),side,worker,stamp,out var added);
            Empty(added);

            rows.Begin();
            rows.Add(Serial(count-1),side,worker,stamp,out var retained);
            Assert.AreEqual((1,-1,-1),(retained.Direct,retained.Mirror,retained.Motion));
            rows.Add(Serial(count-2),side,worker,stamp+1,out var newSighting);
            rows.Add(Serial(count-3),Side.FarShore,worker,stamp,out var newSide);
            rows.Add(Serial(count-4),side,patrol,stamp,out var newChassis);
            rows.Add(Serial(0),side,worker,stamp,out var gap);
            Empty(newSighting);
            Empty(newSide);
            Empty(newChassis);
            Empty(gap);
            rows.Current[0].Direct = 1;
            rows.Clear();
            rows.Begin();
            rows.Add(Serial(count-1),side,worker,stamp,out var cut);
            Empty(cut);
        }

        [Test]
        public void PropertyBlocksCoverTheActualDraw()
        {
            int limit = RidgeCapacity.Render.DrawBatch;
            Assert.Throws<ArgumentOutOfRangeException>(() => RidgeCompany.PropertyRows(0));
            for (int count = 1; count <= limit; count++)
            {
                int width = RidgeCompany.PropertyRows(count);
                Assert.GreaterOrEqual(width,count);
                Assert.Less(width,2*count);
                Assert.LessOrEqual(width,limit);
            }
            Assert.AreEqual(limit,RidgeCompany.PropertyRows(limit));
            Assert.AreEqual(limit,RidgeCompany.PropertyRows(limit+1));
        }
    }
}
#endif
