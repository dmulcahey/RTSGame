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

        // Grade extends only the wall. Check the live fit with unequal axes
        // and read the same paving and concrete channels as RidgeWorks.
        [Test]
        public void AssayFillPreservesTheLoadingDeckAndWorkingEnvelope()
        {
            const float step=RidgeIndustry.PlateDepth, tolerance=.0001f;
            var source=RidgeScale.DryOre(0);
            var size=source.Resized(source.SourceWidth*4/5,source.SourceDepth*11/10,source.SourceHeight*3/2);
            var floor=new Vector3(7,16,-4);
            var site=new GameObject("Dry loading face").transform;
            int Seat(float need)=>RidgeIndustry.SeatAssay(site,size,(floor,need*size.ScaleY));
            try
            {
                Assert.Throws<System.ArgumentOutOfRangeException>(()=>Seat(float.NaN));
                Assert.Throws<System.ArgumentOutOfRangeException>(()=>RidgeIndustry.AssayBase(0));
                float lip=0;
                int braced=0;
                foreach(float need in new[]{step,step+.001f,1.67f,12.4f})
                {
                    var support=RidgeIndustry.AssayBase(Seat(need));
                    Assert.AreEqual(floor,site.localPosition);
                    Assert.AreEqual(size.ScaleY,site.localScale.y,tolerance,"Loading height stretched with grade");
                    if(need>2*step)
                    {
                        if(braced==0) braced=support.IndexCount;
                        Assert.AreEqual(braced,support.IndexCount,"Fitting deeper fill multiplied geometry");
                    }
                    var mesh=support.Bake("Assay support check",keepReadable:true);
                    try
                    {
                        var box=mesh.bounds;
                        Assert.AreEqual(0,box.max.y,tolerance,"Skid contact moved");
                        Assert.That(-box.min.y,Is.InRange(need-tolerance,need+step),"Wall misses grade or overbuilds fill");
                        Assert.AreEqual(size.WidthM,box.size.x*site.localScale.x,tolerance);
                        Assert.AreEqual(size.DepthM,box.size.z*site.localScale.z,tolerance);
                        var points=mesh.vertices;
                        var paint=mesh.colors32;
                        float paving=0,concrete=0;
                        bool anchored=false;
                        for(int i=0;i<points.Length;i++)
                        {
                            float down=-points[i].y;
                            if(paint[i].a==2) paving=Mathf.Max(paving,down);
                            if(paint[i].a==1) concrete=Mathf.Max(concrete,down);
                            if(paint[i].a==0 && down>step) anchored=true;
                        }
                        Assert.AreEqual(-box.min.y,concrete,tolerance,"Missing cast support");
                        if(need==step) lip=paving;
                        Assert.That(lip,Is.InRange(tolerance,step-tolerance));
                        Assert.AreEqual(lip,paving,tolerance,"Working surface stretched with grade");
                        if(need>step) Assert.IsTrue(anchored,"Unframed exposed wall");
                    }
                    finally { Object.DestroyImmediate(mesh); }
                }
            }
            finally { Object.DestroyImmediate(site.gameObject); }
        }

        [Test]
        public void DenseAssaySurveySharesAndRetiresOnlyItsOwnSupports()
        {
            var owner=new RidgeIndustry.AssaySupports();
            var faces=new MeshFilter[RidgeLayout.MaxSites-RidgeMap.MaxWaterShoals];
            var root=new GameObject("Dry survey");
            try
            {
                for(int i=0;i<faces.Length;i++)
                {
                    var face=new GameObject("Loading face");
                    face.transform.SetParent(root.transform,false);
                    faces[i]=face.AddComponent<MeshFilter>();
                }
                // Reuse every face across a level, all-distinct and level survey.
                foreach(int profiles in new[]{1,faces.Length,1})
                {
                    var live=new HashSet<Mesh>();
                    for(int i=0;i<faces.Length;i++)
                    {
                        owner.Bind(faces[i],1+i%profiles);
                        Assert.IsTrue(faces[i].sharedMesh!=null);
                        live.Add(faces[i].sharedMesh);
                    }
                    Assert.AreEqual(profiles,live.Count);
                    owner.Clear();
                    // Edit mode retires synchronously. Play mode defers to frame end.
                    if(!Application.isPlaying)
                        foreach(var mesh in live) Assert.IsTrue(mesh==null,"Retained an old abutment");
                }
            }
            finally { owner.Clear(); Object.DestroyImmediate(root); }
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
