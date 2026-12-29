#if UNITY_INCLUDE_TESTS
#nullable enable
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Crossing.Editor
{
    public sealed class RidgeSelectionTests
    {
        // The public survey supplies terrain only. A predicted load, a spent
        // deposit and live ore must stay distinct across both resource paths.
        [Test]
        public void OnlyObservedStockMaySupplyPhysicalLoads()
        {
            var map=RidgeMap.Reference;
            var quantities=new int[map.SiteTotal];
            var report=new DuelView { Layout=map,Config=RidgeConfig.Standard }.PairedView();
            int Sample(bool wet)
            {
                for(int i=0;i<map.SiteTotal;i++)
                    if(map.WetNode(i)==wet && map.Site(i).Type!=0 && map.Active(report.Config,i) &&
                        map.Deposit(report.Config,i,report.SeatCount)>0) return i;
                throw new AssertionException("Missing active ore on the reference survey.");
            }
            foreach(int id in new[]{Sample(false),Sample(true)})
            {
                quantities[id]=map.Deposit(report.Config,id,report.SeatCount);
                report.Remaining=quantities;
                report.ObservedSeams=default;
                Assert.AreEqual(-1,RidgeSelection.ObservedStock(report,id),"Estimate became a visible load");
                report.Tick=4*Duel.Rate;
                var dates=new int[map.SiteTotal];
                System.Array.Fill(dates,-1);
                dates[id]=report.Tick-2*Duel.Rate;
                report.SurveyTicks=dates;
                Assert.IsTrue(report.KnownSeam(id),"A dated reading lost its known location");
                Assert.AreEqual(-1,RidgeSelection.ObservedStock(report,id),"A dated reading drew current ore");
                report.ObservedSeams=default(SeamMask).With(id);
                Assert.AreEqual(quantities[id],RidgeSelection.ObservedStock(report,id));
                quantities[id]=0;
                report.Remaining=quantities;
                Assert.AreEqual(0,RidgeSelection.ObservedStock(report,id),"Observed exhausted seam");
                quantities[id]=-1;
                report.Remaining=quantities;
                Assert.AreEqual(-1,RidgeSelection.ObservedStock(report,id),"Withheld count");
            }
        }

        [Test]
        public void AssaysClearSlopesAndRemainPickableAcrossTheSurvey()
        {
            var map=RidgeMap.Reference;
            var forms=new HashSet<RidgeIndustry.Exposure>();
            for(int i=0;i<map.DrySites;i++)
            {
                var p=map.Site(i);
                var size=map.Scale.DryOre(p.Type);
                var bed=RidgeIndustry.AssayBed(map,i);
                var target=RidgeIndustry.AssayBounds(bed.Floor,size);
                var surface=RidgeField.World(p.X,p.Y,map.Station);
                Assert.AreEqual(surface.x,target.center.x);
                Assert.AreEqual(surface.z,target.center.z);
                Assert.AreEqual(bed.Floor.y+size.HeightM-RidgeIndustry.PadHeight*size.ScaleY,target.max.y,.0001f);
                for(int x=-1;x<=1;x++)
                for(int y=-1;y<=1;y++)
                {
                    float height=map.Grade(p.X+x*size.HalfX,p.Y+y*size.HalfY)*.001f;
                    Assert.That(height,Is.InRange(bed.Floor.y-bed.Depth-.0001f,bed.Floor.y+.0001f),$"Floating or buried assay {i}");
                }
                if(map.CoastNode(i)) forms.Add(RidgeIndustry.Outcrop(map,i));
            }
            Assert.Greater(forms.Count,1,"All shore seams repeat the same face");
        }

        [Test]
        public void SurveyReefsFollowSoundingsAndStayInsideTheWaterTarget()
        {
            var map=RidgeMap.Reference;
            var root=new GameObject("Shoal control");
            try
            {
                var group=RidgeFleetView.BuildReef(root.transform,0,Resources.Load<Material>("Valley/RidgeWorks"));
                var forms=new HashSet<RidgeFleetView.Reef>();
                var sea=map.Coast;
                for(int i=map.DrySites;i<map.SiteTotal;i++)
                {
                    var p=map.Site(i);
                    Assert.IsTrue(sea.Navigable(p.X,p.Y),"Unreachable shoal pin");
                    RidgeFleetView.PlaceReef(group,map,i);
                    var (shape,bearing)=RidgeFleetView.ReefAt(map,i);
                    forms.Add(shape);
                    int r=map.Marine.StandOff;
                    var deeper=new Vector3(sea.Depth(p.X+r,p.Y)-sea.Depth(p.X-r,p.Y),0,
                        sea.Depth(p.X,p.Y-r)-sea.Depth(p.X,p.Y+r));
                    if(deeper!=Vector3.zero)
                        Assert.Greater(Vector3.Dot(bearing*Vector3.forward,deeper.normalized),.999f);
                    var pin=group.GetChild(0).localPosition;
                    Assert.AreEqual(Vector2.zero,new Vector2(pin.x,pin.z),"Last load moved off the surveyed pin");
                    foreach(var filter in group.GetComponentsInChildren<MeshFilter>(true))
                    {
                        // Native LOD bounds include crystals hidden below the tide.
                        var box=filter.sharedMesh.bounds;
                        for(int x=-1;x<=1;x+=2)
                        for(int z=-1;z<=1;z+=2)
                        {
                            var corner=box.center+new Vector3(x*box.extents.x,0,z*box.extents.z);
                            var point=group.InverseTransformPoint(filter.transform.TransformPoint(corner));
                            Assert.LessOrEqual(new Vector2(point.x,point.z).magnitude,RidgeIndustry.WetRadius,
                                $"Shoal {i} escapes selection and shroud");
                        }
                    }
                }
                Assert.Greater(forms.Count,1,"All shoals repeat one composition");
            }
            finally { Object.DestroyImmediate(root); }
        }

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
