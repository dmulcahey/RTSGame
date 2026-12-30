#if UNITY_INCLUDE_TESTS
#nullable enable
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Crossing.Editor
{
    public sealed class RidgeSelectionTests
    {
        // Two Solo openings share the host's private deposit draw. The
        // player cannot distinguish which unseen district was occupied.
        // Admin then opens and closes sight at one tick in the first game.
        [Test]
        public void ResourceDisclosureDrivesAssaysAndOrders()
        {
            var (game,other,host)=RidgePlantingTests.MatchedOpenings();
            var hidden=game.View(0);
            var twin=other.View(0);
            Assert.IsTrue(hidden.Config.Fog && hidden.Tick>0);
            int rival=RidgeLayout.HomeNode(game.View(1).HomePad);
            int alternate=RidgeLayout.HomeNode(other.View(1).HomePad);
            Assert.AreNotEqual(rival,alternate);
            Assert.AreEqual(hidden.HomePad,twin.HomePad);
            Assert.AreEqual(hidden.Tick,twin.Tick);
            int unused=-1;
            foreach(int pad in host.Homelands)
            {
                int node=RidgeLayout.HomeNode(pad);
                if(pad==hidden.HomePad || node==rival || node==alternate) continue;
                unused=node;
                break;
            }
            Assert.GreaterOrEqual(unused,0,"Need a separate unoccupied loading face in both draws.");
            Assert.AreNotEqual(unused,RidgeLayout.HomeNode(hidden.HomePad));
            Assert.IsTrue(hidden.Layout.Active(hidden.Config,unused));
            int shoal=hidden.Layout.DrySites;
            var chart=new Rect(20,80,205,84);
            var worker=hidden.Units.Find(c=>c.Seat==0 && c.Kind==Hull.Worker)!;
            var crew=new[]{worker.Id};
            var hq=new[]{RidgeHomestead.FoundingHQ(hidden,0)!.Id};
            var offer=new RidgeSelection.Target(RidgeSelection.Subject.Node,unused);
            var next=new Directive(Maneuver.Gather,worker.Id,unused,flags:OrderFlags.Append);
            Assert.IsTrue(DuelDesk.InsetProspect(hidden,shoal,chart,out var area) && chart.Contains(area));
            Assert.IsTrue(DuelDesk.InsetProspect(twin,shoal,chart,out var sameArea) && area==sameArea);
            Assert.IsFalse(RidgeOrders.CanAppend(hidden,worker,new Directive(Maneuver.Gather,worker.Id,unused)),
                "Planning a queue disclosed an unseen loading face");
            foreach(var cut in new[]{hidden,twin})
            foreach(int id in new[]{rival,alternate,unused,shoal})
            {
                Assert.IsFalse(cut.KnownSeam(id));
                Assert.IsFalse(cut.Layout.TrySite(id,out _));
                Assert.IsFalse(RidgeSelection.KnownPosition(cut,id,out _));
                Assert.IsFalse(DuelDesk.InsetDeposit(cut,id,out _));
                Assert.IsFalse(RidgeIndustry.TryAssay(cut,id,out _));
                Assert.AreEqual(-1,RidgeSelection.ObservedStock(cut,id));
                if(id==shoal) continue;
                Assert.IsFalse(DuelDesk.InsetProspect(cut,id,chart,out _));
                var target=new RidgeSelection.Target(RidgeSelection.Subject.Node,id);
                foreach(var selection in new[]{crew,hq})
                {
                    var denied=RidgeOrders.Resolve(cut,selection,target);
                    Assert.IsFalse(denied.Allowed);
                    Assert.AreEqual("Choose a visible deposit.",denied.Hint);
                }
                Assert.IsFalse(RidgeOrders.CanAppend(cut,cut.ReportedContact(worker.Id)!,
                    new Directive(Maneuver.Gather,worker.Id,id,flags:OrderFlags.Append)));
            }

            DuelView Fog(int value)
            {
                Assert.IsTrue(game.Apply(0,new Directive(Maneuver.Tune,RidgeConfig.IndexOf("fog"),value,game.ConfigRevision)));
                return game.View(0);
            }
            var seen=Fog(0);
            // Use the same held command on the two real reports. Only the
            // second authorizes locating the ore and naming the obstruction.
            var lot=host.Site(unused);
            DuelView PaidHold(DuelView source,int fee,int foundation=0)
            {
                var builder=new Contact(source.Layout.Scale)
                {
                    Id=worker.Id,Seat=worker.Seat,Kind=Hull.Worker,Health=worker.Health,
                    State=Work.Build,RouteHeld=true,Placement=true,PlannedKind=Hull.Depot,
                    PlannedX=lot.X,PlannedY=lot.Y,PaidAlloy=fee,FoundationId=foundation
                };
                return new DuelView
                {
                    Map=source.Map,Tick=source.Tick,Seat=source.Seat,Layout=source.Layout,
                    Config=source.Config,HomePad=source.HomePad,Remaining=source.Remaining,
                    ObservedSeams=source.ObservedSeams,SurveyTicks=source.SurveyTicks,
                    Units=new[]{builder}
                }.PairedView();
            }
            int price=seen.Config.Price(Hull.Depot);
            var blind=PaidHold(hidden,price);
            var held=PaidHold(seen,price);
            var completed=PaidHold(seen,0,hq[0]);
            var free=PaidHold(seen,0);
            Assert.AreEqual("Build route held",DuelDesk.HeldPlacement(blind,blind.Units[0]));
            Assert.IsNull(DuelDesk.HeldPlacement(held,blind.Units[0]),"A stale worker read the new report");
            Assert.IsNull(DuelDesk.HeldPlacement(completed,completed.Units[0]),"Founded site promised a refund");
            Assert.AreEqual("Ore blocks site",DuelDesk.HeldPlacement(free,free.Units[0]));
            Assert.AreEqual("Ore blocks site · Stop for refund",DuelDesk.HeldPlacement(held,held.Units[0]));
            Assert.IsTrue(RidgeOrders.CanStop(held,crew));
            var stops=new List<Directive>();
            Assert.AreEqual(1,RidgeOrders.Stop(held,crew,o=>{ stops.Add(o); return true; }));
            Assert.AreEqual(1,stops.Count);
            Assert.AreEqual(Maneuver.Stop,stops[0].Action);
            Assert.AreEqual(worker.Id,stops[0].Unit);
            var repeat=game.View(0);
            Assert.IsFalse(RidgeEffects.WorkingOre(hidden,seen,unused,out _),
                "First disclosure inferred work that preceded discovery");
            Assert.IsTrue(RidgeEffects.WorkingOre(seen,repeat,unused,out var rare) && !rare,
                "Repeated observed alloy lost the work cue");
            var enemy=new RidgeSite(RidgeHomestead.FoundingHQ(seen,1)!);
            Assert.AreEqual(0f,new RidgeFootingCuts.Receiver(hidden.Layout,enemy).Run,
                "Unknown ore caused a road to an unseen loading face");
            var receiver=new RidgeFootingCuts.Receiver(seen.Layout,enemy);
            Assert.IsTrue(receiver.Run>0 && receiver.Source==rival);
            Assert.IsFalse(DuelDesk.InsetProspect(seen,shoal,chart,out _));
            Assert.IsFalse(RidgeIndustry.TryAssay(seen,shoal,out _),"Shoal acquired a land plate");
            foreach(int id in new[]{unused,rival,alternate,shoal})
            {
                Assert.IsTrue(RidgeSelection.KnownPosition(seen,id,out var pick));
                Assert.IsTrue(DuelDesk.InsetDeposit(seen,id,out var mark));
                Assert.AreEqual(host.Site(id),pick);
                Assert.AreEqual(pick,mark);
                if(id!=shoal)
                {
                    Assert.IsTrue(RidgeIndustry.TryAssay(seen,id,out var row));
                    Assert.AreEqual(pick,row);
                }
                Assert.Greater(RidgeSelection.ObservedStock(seen,id),0);
            }
            var live=RidgeOrders.Resolve(seen,crew,offer);
            Assert.IsTrue(live.Allowed && live.Action==Maneuver.Gather && live.X==unused);
            var hand=seen.ReportedContact(worker.Id)!;
            var patrol=seen.Units.Find(c=>c.Seat==0 && c.Kind==Hull.Patrol)!;
            Assert.IsTrue(RidgeOrders.CanAppend(seen,hand,new Directive(Maneuver.Gather,hand.Id,unused)),
                "An observed active deposit rejected a working crew");
            Assert.IsFalse(RidgeOrders.CanAppend(seen,patrol,new Directive(Maneuver.Gather,patrol.Id,unused)),
                "A patrol could queue extraction without harvesting equipment");
            Assert.IsFalse(RidgeOrders.CanAppend(seen,hand,new Directive(Maneuver.Gather,hand.Id,shoal)),
                "A land worker could queue a workboat pickup");
            Assert.AreEqual(0,RidgeOrders.Issue(hidden,crew,live,
                _=>throw new AssertionException("A hidden target survived stale-order validation")));
            var dated=Fog(1);
            Assert.AreEqual(hidden.Tick,dated.Tick);
            Assert.IsFalse(RidgeEffects.WorkingOre(seen,dated,unused,out _),
                "A dated reading continued to authorize fresh wear");
            Assert.IsTrue(RidgeIndustry.TryAssay(dated,unused,out var recollection));
            Assert.AreEqual(seen.Layout.Site(unused),recollection);
            Assert.AreEqual(-1,RidgeSelection.ObservedStock(dated,unused));
            Assert.IsFalse(DuelDesk.InsetProspect(dated,shoal,chart,out _));
            Assert.IsTrue(DuelDesk.InsetDeposit(dated,unused,out var remembered));
            Assert.AreEqual(recollection,remembered);
            Assert.IsTrue(RidgeOrders.CanAppend(dated,dated.ReportedContact(worker.Id)!,next));
            var rally=RidgeOrders.Resolve(dated,hq,offer);
            Assert.IsTrue(rally.Allowed && rally.Action==Maneuver.RallyNode);
            Assert.AreEqual(1,RidgeOrders.Issue(dated,hq,rally,d=>game.Apply(0,d)));
            Assert.AreEqual(unused,game.View(0).ReportedContact(hq[0])!.RallyNode);
            Assert.IsFalse(RidgeIndustry.TryAssay(hidden,unused,out _),"A held reader gained a future plate");
            Assert.IsTrue(DuelDesk.InsetProspect(hidden,shoal,chart,out var heldArea) && area==heldArea);
        }

        // The geometry tests require every row, including the last shoal.
        // Obtain them from a real, fully observed seat under explicit rules.
        private static DuelView DisclosedSurvey()
        {
            var rules=RidgeConfig.Standard;
            Assert.IsTrue(rules.TrySet(RidgeConfig.IndexOf("fog"),0,out var open));
            int pairs=RidgeConfig.IndexOf("shoalPairs");
            Assert.IsTrue(open.TrySet(pairs,RidgeConfig.Setting(pairs).Max,out var all));
            var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,all);
            for(int seat=0;seat<game.SeatCount;seat++)
                Assert.IsTrue(game.Apply(seat,new Directive(Maneuver.Commit,1)));
            game.Step();
            var view=game.View(0);
            for(int id=0;id<view.Layout.SiteTotal;id++)
                Assert.IsTrue(view.Observed(id) && view.Layout.TrySite(id,out _),$"Missing survey row {id}");
            return view;
        }

        // The public survey supplies terrain only. A predicted load, a spent
        // deposit and live ore must stay distinct across both resource paths.
        [Test]
        public void OnlyObservedStockMaySupplyPhysicalLoads()
        {
            var observed=DisclosedSurvey();
            var map=observed.Layout;
            var quantities=new int[map.SiteTotal];
            var report=new DuelView { Layout=map,Config=RidgeConfig.Standard }.PairedView();
            int Sample(bool wet)
            {
                for(int i=0;i<map.SiteTotal;i++)
                    if(map.WetNode(i)==wet && map.Site(i).Type!=0 && map.Active(report.Config,i) &&
                        observed.Remaining[i]>0) return i;
                throw new AssertionException("Missing active ore on the reference survey.");
            }
            foreach(int id in new[]{Sample(false),Sample(true)})
            {
                quantities[id]=observed.Remaining[id];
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
                Assert.IsFalse(RidgeEffects.WorkingOre(observed,report,id,out _),"Zero ore kept an active work cue");
                Assert.IsTrue(RidgeSelection.KnownPosition(report,id,out _));
                Assert.IsFalse(DuelDesk.InsetDeposit(report,id,out _),"Exhausted supply marker remained on the chart");
                quantities[id]=-1;
                report.Remaining=quantities;
                Assert.AreEqual(-1,RidgeSelection.ObservedStock(report,id),"Withheld count");
            }
        }

        [Test]
        public void AssaysClearSlopesAndRemainPickableAcrossTheSurvey()
        {
            var map=DisclosedSurvey().Layout;
            var forms=new HashSet<RidgeIndustry.Exposure>();
            for(int i=0;i<map.DrySites;i++)
            {
                var p=map.Site(i);
                var size=map.Scale.DryOre(p.Type);
                var (footprint,_)=RidgeIndustry.AssayFootprint(map,i);
                Assert.AreEqual(-1,footprint.Seat,$"Deposit class assigned an owner to assay {i}");
                Assert.AreEqual(0,footprint.Id,$"Deposit index became an actor ID for assay {i}");
                Assert.AreEqual((p.X,p.Y,size.HalfX,size.HalfY),
                    (footprint.X,footprint.Y,footprint.LocalHalfX,footprint.LocalHalfY));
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
            var map=DisclosedSurvey().Layout;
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
        public void SpecialistStatusUsesTheCurrentAuthorizedFreightIdentity()
        {
            const int mover=107, workshop=207, radiator=208, crane=307;
            var payload=new FieldDetail { Load=workshop,Payload=Hull.Workshop,Mode=FieldOp.Relocate,
                Destination=crane,Health=10,Maximum=10 };
            var owner=new Contact { Id=mover,Seat=0,Kind=Hull.Mover,Health=20,State=Work.Move,Detail=payload };
            var observed=new Contact { Id=mover,Seat=0,Kind=Hull.Mover,Health=20,Detail=payload.Observed(Hull.Mover) };
            DuelView Cut(int seat,Contact actor) => new DuelView { Seat=seat,Units=new[]{actor} }.PairedView();
            var own=Cut(0,owner);
            var rival=Cut(1,observed);
            Assert.AreEqual(1,observed.Detail.Load);
            Assert.AreEqual("Delivering · #207 · Crane #307",DuelDesk.OperationStatus(own,owner,summary:true));
            Assert.AreEqual("Delivering",DuelDesk.OperationStatus(rival,observed,summary:true));
            Assert.AreEqual("Delivering",DuelDesk.OperationStatus(rival,owner,summary:true));

            payload.Load=radiator;
            payload.Payload=Hull.Radiator;
            var replacement=new Contact { Id=mover,Seat=0,Kind=Hull.Mover,Health=20,State=Work.Move,Detail=payload };
            var current=Cut(0,replacement);
            Assert.AreEqual("Delivering · #208 · Crane #307",DuelDesk.OperationStatus(current,replacement,summary:true));
            Assert.AreEqual("Delivering",DuelDesk.OperationStatus(current,owner,summary:true),
                "Held actor identity was reused for a different load");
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
