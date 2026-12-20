#if UNITY_INCLUDE_TESTS
#nullable enable
using System;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using Is = UnityEngine.TestTools.Constraints.Is;
using Object = UnityEngine.Object;

namespace Crossing.Editor
{
    public sealed class RidgeRolesPoolTests
    {
        [Test]
        public void RetainingAWarmFittingDoesNotAllocate()
        {
            var owner = new GameObject("Role pool test");
            try
            {
                using var roles = new RidgeRoles(owner.transform);
                int health = RidgeStats.Hits(Hull.Worker);
                var worker = new Contact { Id = 1, Kind = Hull.Worker, Health = health, Maximum = health, Sighting = 1 };
                var report = new DuelView { Own = Side.Custodians, Rival = Side.FarShore, Units = new[] { worker } };
                roles.Begin(report);

                void Hold()
                {
                    roles.Add(worker,report.Own,Vector3.zero,Quaternion.identity,0,0);
                    roles.Draw();
                }

                // Warm the fitting, both alternating dictionaries and both lookups in Bind.
                Hold();
                Hold();
                Hold();
                Assert.That(roles.DamagePoint(report,worker).HasValue);
                // The constraint can report zero if its recorder is unavailable.
                Assert.That(() => GC.KeepAlive(new byte[256]),Is.AllocatingGCMemory());
                Assert.That(() =>
                {
                    for (int i=0;i<32;i++) Hold();
                },Is.Not.AllocatingGCMemory());
                Assert.That(roles.DamagePoint(report,worker).HasValue);
            }
            finally { Object.DestroyImmediate(owner); }
        }
    }
}
#endif
