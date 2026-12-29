#if UNITY_INCLUDE_TESTS
#nullable enable
using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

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
                int index = rows.Add(new RidgeActorKey(Serial(i),0,side,Hull.Worker,stamp),worker,out var old);
                Empty(old);
                Assert.AreEqual(i,index);
                rows.Current[index].Direct = 0;
                rows.Current[index].Mirror = worker.Policy.Count;
                rows.Current[index].Motion = i;
            }
            Assert.Throws<InvalidOperationException>(() => rows.Add(new RidgeActorKey(Serial(count),0,side,Hull.Worker,stamp),worker,out _));

            // A removal and an insertion may move a row even when the total
            // and the camera pose haven't changed.
            rows.Begin();
            for (int i = count-1; i > 0; --i)
            {
                int index = rows.Add(new RidgeActorKey(Serial(i),0,side,Hull.Worker,stamp),worker,out var old);
                Assert.AreEqual((0,worker.Policy.Count,i),(old.Direct,old.Mirror,old.Motion));
                Empty(rows.Current[index]);
                rows.Current[index].Direct = 1;
            }
            rows.Add(new RidgeActorKey(Serial(count),0,side,Hull.Worker,stamp),worker,out var added);
            Empty(added);

            rows.Begin();
            rows.Add(new RidgeActorKey(Serial(count-1),0,side,Hull.Worker,stamp),worker,out var retained);
            Assert.AreEqual((1,-1,-1),(retained.Direct,retained.Mirror,retained.Motion));
            rows.Add(new RidgeActorKey(Serial(count-2),0,side,Hull.Worker,stamp+1),worker,out var newSighting);
            rows.Add(new RidgeActorKey(Serial(count-3),0,Side.FarShore,Hull.Worker,stamp),worker,out var newSide);
            rows.Add(new RidgeActorKey(Serial(count-4),0,side,Hull.Worker,stamp),patrol,out var newChassis);
            rows.Add(new RidgeActorKey(Serial(0),0,side,Hull.Worker,stamp),worker,out var gap);
            Empty(newSighting);
            Empty(newSide);
            Empty(newChassis);
            // A transfer within the same faction, or a chassis shared
            // between two unit roles, cannot carry a previous camera pose.
            rows.Add(new RidgeActorKey(Serial(count-5),1,side,Hull.Worker,stamp),worker,out var transferred);
            rows.Add(new RidgeActorKey(Serial(count-6),0,side,Hull.Scout,stamp),worker,out var changedRole);
            rows.Add(new RidgeActorKey(Serial(count-7),0,side,Hull.Worker,stamp,10,1),worker,out var passenger);
            Empty(transferred);
            Empty(changedRole);
            Empty(passenger);
            Empty(gap);
            rows.Current[0].Direct = 1;
            rows.Clear();
            rows.Begin();
            rows.Add(new RidgeActorKey(Serial(count-1),0,side,Hull.Worker,stamp),worker,out var cut);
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

        // No scene rendering. Inspect the real bound property arrays while
        // they still belong to this command, before the next cell reuses them.
        private sealed class Draws : IDisposable
        {
            internal readonly Camera Direct = CameraAt(0,2048), Mirror = CameraAt(32,16);
            internal readonly RidgeCompany Company;
            internal readonly List<(Camera Lens,Mesh Mesh,bool Shadow,int Count,float[] Serial,
                Vector4[] Old,Vector4[] Deck,long Properties)> Commands = new();
            private ulong sequence;
            private float seconds;
            internal Draws()
            {
                Company = new RidgeCompany(Capture);
                Mirror.enabled = false;
            }

            private static Camera CameraAt(float x,int size)
            {
                var go = new GameObject("Company command inspection");
                go.SetActive(false);
                var camera = go.AddComponent<Camera>();
                camera.targetTexture = new RenderTexture(size,size,0);
                camera.orthographic = true;
                camera.orthographicSize = 4;
                camera.aspect = 1;
                camera.transform.position = new Vector3(x,0,-10);
                camera.depthTextureMode = DepthTextureMode.MotionVectors;
                return camera;
            }

            internal void Begin(int viewer = 0, int step = 1, int skip = 0, ulong session = 1)
            {
                Commands.Clear();
                sequence += 1 + (ulong)skip;
                Company.InspectionFrame += step;
                var report = new DuelView { Seat = viewer }.PairedView(Side.Custodians,Side.Custodians);
                Company.Begin(Direct,Mirror,new RidgePresentationFrame(report,sequence,session,++seconds,1));
            }

            internal void Add(int id,float x = 0,int seat = 0,long sighting = 1,float loss = .25f,
                int host = 0,int slot = 0,Hull kind = Hull.Worker) =>
                Company.Add(new RidgeActorKey(id,seat,Side.Custodians,kind,sighting,host,slot),
                    new Vector3(x,0,1),Quaternion.identity,id,.5f,Vector4.one,Vector4.one,Vector4.one,loss);

            private void Capture(RenderParams draw,Mesh mesh,int n)
            {
                var block = draw.matProps!;
                float[] serial = block.GetFloatArray("_UnitSerial");
                int width = serial.Length;
                Assert.AreEqual(RidgeCompany.PropertyRows(n),width);
                long bytes = 0;
                foreach (var key in new[] { "_UnitSerial","_Stride","_Motion","_RidgeLoss" })
                {
                    var values = block.GetFloatArray(key);
                    Assert.AreEqual(width,values.Length,key);
                    bytes += values.Length * sizeof(float);
                    for (int i = n; i < width; ++i) Assert.AreEqual(0f,values[i],key);
                }
                foreach (var key in new[] { "_HeavyPlant","_HeavySwing","_RidgeSupport","_RidgeDeckPose",
                    "_RidgeOldGait","_RidgeOldDeck","_RidgeOldPlant","_RidgeOldSwing","_RidgeOldSupport" })
                {
                    var values = block.GetVectorArray(key);
                    if (values == null || values.Length == 0) continue;
                    Assert.AreEqual(width,values.Length,key);
                    bytes += values.Length * 4 * sizeof(float);
                    for (int i = n; i < width; ++i) Assert.AreEqual(Vector4.zero,values[i],key);
                }
                Commands.Add((draw.camera!,mesh,draw.shadowCastingMode == ShadowCastingMode.ShadowsOnly,
                    n,serial,block.GetVectorArray("_RidgeOldGait") ?? Array.Empty<Vector4>(),
                    block.GetVectorArray("_RidgeDeckPose") ?? Array.Empty<Vector4>(),bytes));
            }

            public void Dispose()
            {
                Company.Dispose();
                foreach (var camera in new[] { Direct,Mirror })
                {
                    var target = camera.targetTexture;
                    camera.targetTexture = null;
                    Object.DestroyImmediate(target);
                    Object.DestroyImmediate(camera.gameObject);
                }
            }
        }

        [Test]
        public void BothCamerasOwnTheirFrustumCastersLodAndPayload()
        {
            using var batch = new Draws();
            var company = batch.Company;
            batch.Mirror.enabled = true;
            batch.Begin();
            batch.Add(1);        // Primary.
            batch.Add(2,32);     // Reflection.
            batch.Add(3,6);      // Outside primary, inside its caster margin.
            batch.Add(4,38);     // Outside reflection, inside its caster margin.
            batch.Add(5,16);     // Beyond both margins.
            company.Draw();
            Assert.AreEqual((4,1,2),(company.Culled,company.MirrorOnly,company.ShadowOnly));
            Assert.AreEqual(4,batch.Commands.Count);
            var worker = new RidgeCompany.Chassis(false,false,"WorkerCU");
            void Check(Camera camera, RidgeCompany.PassDiagnostics pass, int first, int vectors)
            {
                Assert.AreEqual((2,2,1,1,vectors,2),(pass.Calls,pass.Instances,pass.ShadowOnlyCalls,
                    pass.ShadowOnlyInstances,pass.MotionInstances,pass.PropertyRows));
                long bytes = 0;
                foreach (bool shadow in new[] { false,true })
                {
                    var command = batch.Commands.Find(c => c.Lens == camera && c.Shadow == shadow);
                    Assert.AreEqual(1,command.Count);
                    Assert.AreEqual(first + (shadow ? 2 : 0),command.Serial[0]);
                    Assert.AreEqual(shadow ? 0 : vectors,command.Old.Length);
                    float pixels = worker.Sweep.size.y * RidgeCompany.Scale *
                        .5f * camera.pixelHeight * Mathf.Abs(camera.projectionMatrix.m11);
                    int level = worker.Policy.Select(pixels,-1,shadow,camera == batch.Mirror);
                    Assert.AreSame(worker.Levels[level],command.Mesh);
                    bytes += command.Properties;
                }
                Assert.AreEqual(bytes,pass.PropertyBytes);
                Assert.AreEqual((pass.Instances + vectors) * 16 * sizeof(float),pass.TransformBytes);
                Assert.AreEqual(bytes + pass.TransformBytes,pass.SubmittedBytes);
            }
            Check(batch.Direct,company.Diagnostics.Direct,0,1);
            Check(batch.Mirror,company.Diagnostics.Mirror,1,0);
            batch.Mirror.enabled = false;
            batch.Begin();
            batch.Add(2,32);
            company.Draw();
            Assert.IsEmpty(batch.Commands);
            Assert.AreEqual(0,company.Diagnostics.Mirror.SubmittedBytes);
        }

        [Test]
        public void RepeatedCellsRespectEachLensAndClearBeforeRegrouping()
        {
            using var batch = new Draws();
            batch.Mirror.enabled = true;
            batch.Direct.orthographicSize = 48;
            // Keep the primary midway between the two mirror positions. The
            // reflection requires its own view matrix, even at a different zoom.
            batch.Direct.transform.position = new Vector3(4,0,-10);
            // The same cell is wholly visible in the primary lens. Only half
            // lies in reflection, with the rest inside the caster margin.
            void Check(bool moved,int viewer)
            {
                batch.Mirror.transform.position = new Vector3(moved ? 8 : 0,0,-10);
                batch.Begin(viewer);
                batch.Add(1,2); batch.Add(2,2);
                batch.Add(3,6); batch.Add(4,6);
                batch.Add(5,2); batch.Add(6,2);
                batch.Company.Draw();
                var data = batch.Company.Diagnostics;
                Assert.AreEqual((1,5),(data.Direct.CellLookups,data.Direct.CellHits));
                Assert.AreEqual((3,3),(data.Mirror.CellLookups,data.Mirror.CellHits));
                Assert.AreEqual(3,batch.Commands.Count);
                Assert.AreEqual(batch.Direct,batch.Commands[0].Lens);
                CollectionAssert.AreEqual(new float[]{5,4,3,2,1,0},batch.Commands[0].Serial[..6]);
                Assert.AreEqual((batch.Mirror,moved),(batch.Commands[1].Lens,batch.Commands[1].Shadow));
                CollectionAssert.AreEqual(new float[]{5,4,1,0},batch.Commands[1].Serial);
                Assert.AreEqual((batch.Mirror,!moved),(batch.Commands[2].Lens,batch.Commands[2].Shadow));
                CollectionAssert.AreEqual(new float[]{3,2},batch.Commands[2].Serial);
            }
            Check(false,0);
            Check(false,0); // An unchanged key still needs a fresh first slot.
            Check(true,0);
            Check(true,1);
        }

        [Test]
        public void InterleavedFamiliesKeepTheirOwnSlotAndReturnToEarlierCellsInOrder()
        {
            using var batch = new Draws();
            batch.Direct.orthographicSize = 48;
            batch.Begin();
            batch.Add(1,2);
            batch.Add(2,2,kind:Hull.Patrol);
            batch.Add(3,2);
            batch.Add(4,2,kind:Hull.Patrol);
            batch.Add(5,-2);
            batch.Add(6,2);
            batch.Company.Draw();
            var pass = batch.Company.Diagnostics.Direct;
            Assert.AreEqual((4,2),(pass.CellLookups,pass.CellHits));
            Assert.AreEqual(3,batch.Commands.Count);
            CollectionAssert.AreEqual(new float[]{5,2,0},batch.Commands[0].Serial[..3]);
            CollectionAssert.AreEqual(new float[]{3,1},batch.Commands[1].Serial);
            CollectionAssert.AreEqual(new float[]{4},batch.Commands[2].Serial);
        }

        [Test]
        public void ChangesAreContiguousBySourceSlotAndResetAcrossViewerCuts()
        {
            using var batch = new Draws();
            var company = batch.Company;
            void Sample(int count,bool change = false,int viewer = 0)
            {
                batch.Begin(viewer);
                for (int id = 1; id <= count; id++)
                    batch.Add(id,change && id == 2 ? .000001f : 0,change && id == 5 ? 1 : 0,
                        loss:change && id == 3 ? .5f : .25f);
                company.Draw();
            }

            Sample(6);
            Assert.AreEqual((0,6),company.DirtyRange(0));
            Sample(6);
            Assert.AreEqual((0,0),(company.Diagnostics.DirtyRows,company.Diagnostics.DirtyRanges));
            Sample(6,true);
            Assert.AreEqual((3,2),(company.Diagnostics.DirtyRows,company.Diagnostics.DirtyRanges));
            Assert.AreEqual((1,2),company.DirtyRange(0));
            Assert.AreEqual((4,1),company.DirtyRange(1));
            Sample(5,true);
            Assert.AreEqual((5,0,1),(company.Diagnostics.Rows,company.Diagnostics.DirtyRows,company.Diagnostics.RetiredRows));
            Sample(5,true,1);
            Assert.AreEqual((0,5),company.DirtyRange(0));
            Assert.AreEqual((5UL,1UL),(company.Diagnostics.Sequence,company.Diagnostics.Session));
            // Reuse a four-wide payload with only three live entries. The
            // capture checks all scalar and previous-vertex padding too.
            Sample(4,true,1);
            Sample(4,true,1);
            Sample(3,false,0);
            Assert.AreEqual(4,batch.Commands[0].Serial.Length);
            Assert.AreEqual(3,company.Diagnostics.DirtyRows);
            company.Clear();
            Assert.AreEqual(0,company.Diagnostics.Rows);
            Assert.Throws<InvalidOperationException>(() => company.Draw());
            Assert.Throws<InvalidOperationException>(() => batch.Add(1));
        }

        [Test]
        public void SharedDeckHistoryFollowsTheActorWhileDirtyRangesFollowTheSlot()
        {
            using var batch = new Draws();
            var company = batch.Company;
            // Project the Worker inside its articulated tier, below the
            // primary inspection assist. The camera and mesh stay constant.
            batch.Direct.orthographicSize = 48;
            void Sample(int viewer,params int[] ids)
            {
                batch.Begin(viewer);
                foreach (int id in ids) batch.Add(id);
                company.Draw();
                Assert.AreEqual(1,batch.Commands.Count);
                var draw = batch.Commands[0];
                Assert.AreEqual(draw.Serial.Length,draw.Deck.Length);
                Assert.AreEqual(Vector4.one,draw.Deck[0]);
                Assert.AreEqual(draw.Properties,company.Diagnostics.Direct.PropertyBytes);
            }
            Sample(0,1,2,3,4);
            Sample(0,4,2,3,1);
            Assert.AreEqual(2,company.Diagnostics.DirtyRows);
            Assert.AreEqual((0,1),company.DirtyRange(0));
            Assert.AreEqual((3,1),company.DirtyRange(1));
            var reordered = batch.Commands[0];
            float stride = RidgeWalkerFit.For(Side.Custodians,Hull.Worker).Stride;
            for (int i = 0; i < reordered.Count; i++)
                Assert.AreEqual((reordered.Serial[i] + 1) / stride,reordered.Old[i].x);
            Sample(1,4,2,3);
            Assert.AreEqual(Vector4.zero,batch.Commands[0].Deck[3]);
            Assert.AreEqual(-1f,batch.Commands[0].Old[0].w);
            batch.Begin(1);
            batch.Add(4);
            // Abandon the prepared sample. No previous draw was committed.
            Sample(1,4);
            Assert.AreEqual(-1f,batch.Commands[0].Old[0].w);
        }

        [Test]
        public void MotionHistoryKeepsThePriorTailUntilBothPathsHaveReadIt()
        {
            using var batch = new Draws();
            var company = batch.Company;
            batch.Begin();
            company.Draw();
            Assert.AreEqual((0,0),company.MotionStorage);
            batch.Begin();
            for (int i=1;i<=4;i++) batch.Add(i);
            company.Draw();
            Assert.AreEqual((0,4),company.MotionStorage);
            batch.Begin();
            batch.Add(4);
            company.Draw();
            Assert.AreEqual((4,1),company.MotionStorage);
            Assert.GreaterOrEqual(batch.Commands[0].Old[0].w,0f);
            batch.Begin();
            for (int i=1;i<=5;i++) batch.Add(i);
            company.Draw();
            Assert.AreEqual(1,company.MotionStorage.Before);
            Assert.GreaterOrEqual(company.MotionStorage.Now,5);
            Assert.AreEqual(1,Array.FindAll(batch.Commands[0].Old[..5],row=>row.w>=0).Length);
            batch.Begin(viewer:1);
            batch.Add(4);
            company.Draw();
            Assert.AreEqual((0,1),company.MotionStorage);
            Assert.Less(batch.Commands[0].Old[0].w,0f);
        }

        [Test]
        public void OnlyTheImmediatelyPrecedingPrimaryDrawMaySupplyMotion()
        {
            using var batch = new Draws();
            var company = batch.Company;
            void Check(bool retained,int seat = 0,long sighting = 1,int viewer = 0,
                int step = 1,int skip = 0,ulong session = 1,int host = 0,int slot = 0)
            {
                batch.Begin(viewer,step,skip,session);
                batch.Add(1,seat:seat,sighting:sighting,host:host,slot:slot);
                company.Draw();
                var old = batch.Commands[0].Old[0];
                Assert.AreEqual(retained,old.w >= 0);
                if (!retained) Assert.AreEqual(new Vector4(0,0,0,-1),old);
            }

            Check(false);
            Check(true);
            // Draw submission precedes URP arming resetHistory. Neither a
            // reflection cut nor a previous primary cut may cancel a later
            // continuous draw. No temporal upscaler is required.
            RidgeMetalHistory.Cut(batch.Mirror);
            Check(true);
            RidgeMetalHistory.Cut(batch.Direct);
            Check(false);
            Check(true);
            var target=batch.Direct.targetTexture;
            batch.Direct.targetTexture=new RenderTexture(target.descriptor);
            Object.DestroyImmediate(target);
            Check(false);
            Check(true);
            Check(false,seat:1);
            Check(true,seat:1);
            Check(false,seat:1,sighting:2);
            Check(false,seat:1,sighting:2,viewer:1);
            Check(false);
            Check(true);
            batch.Begin();
            batch.Add(1,6);
            company.Draw();
            Assert.IsTrue(batch.Commands[0].Shadow);
            Assert.IsEmpty(batch.Commands[0].Old);
            Check(false);
            Check(true);
            batch.Direct.depthTextureMode = DepthTextureMode.None;
            batch.Begin();
            batch.Add(1);
            company.Draw();
            Assert.IsEmpty(batch.Commands[0].Old);
            batch.Direct.depthTextureMode = DepthTextureMode.MotionVectors;
            Check(false);
            Check(true);
            Check(false,step:2);
            Check(true);
            Check(false,skip:1);
            Check(true);
            Check(false,host:10,slot:1);
            Check(true,host:10,slot:1);
            Check(false,host:10,slot:2);
            Check(false,host:10,slot:2,session:2);
            Assert.Throws<InvalidOperationException>(() => company.Draw());
            company.Dispose();
            Assert.Throws<ObjectDisposedException>(() => batch.Begin());
        }

        [Test]
        public void TheFinalCommandUsesItsOwnWidthThroughTheLastLegalRow()
        {
            using var batch = new Draws();
            var company = batch.Company;
            int limit = RidgeCapacity.Render.DrawBatch, capacity = RidgeCapacity.Render.Walkers;
            foreach (int total in limit < capacity ? new[] { limit + 1,capacity } : new[] { capacity })
            {
                batch.Begin();
                for (int i = 1; i <= total; i++) batch.Add(i);
                if (total == capacity)
                    Assert.Throws<InvalidOperationException>(() => batch.Add(total + 1));
                company.Draw();
                int remaining = total, width = 0;
                long bytes = 0;
                foreach (var command in batch.Commands)
                {
                    Assert.AreEqual(Math.Min(limit,remaining),command.Count);
                    width += command.Serial.Length;
                    bytes += command.Properties;
                    for (int j = 0; j < command.Count; j++)
                        Assert.AreEqual(--remaining,command.Serial[j]);
                }
                Assert.AreEqual(0,remaining);
                var pass = company.Diagnostics.Direct;
                Assert.AreEqual((1,total-1),(pass.CellLookups,pass.CellHits));
                Assert.AreEqual((total,width,bytes),(pass.Instances,pass.PropertyRows,pass.PropertyBytes));
                if (total == limit + 1) Assert.AreEqual(total,width);
            }
        }
    }
}
#endif
