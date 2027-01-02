#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using Cause=Crossing.RidgePlanting.Cause;

namespace Crossing.Editor
{
    public sealed class RidgePlantingTests
    {
        private static void Check(bool valid,string message)
        {
            if (!valid) throw new InvalidOperationException(message);
        }

        // Compare complete fresh surveys of one width. A different seed or
        // changed crown alone cannot prove that timber follows the new bed.
        private static void FreshForestsFollowTheirOwnGround()
        {
            static RidgeMap Roll(int seed)
            {
                Check(RidgeMap.TryRollBoard(seed,true,RidgeConfig.Standard.CoverCount,null,out var map) &&
                    !map.TidalWalls.IsEmpty,$"Missing compact watershed for seed {seed}.");
                return map;
            }
            static int[] Relief(RidgeMap map)
            {
                // Sample the whole inland surface independently of tree placement.
                const int stride=16*RidgeMap.ReliefPitch;
                var heights=new List<int>();
                for(int y=map.ShelfTop+RidgeMap.ReliefPitch;y<map.Bottom;y+=stride)
                for(int x=-map.LandMargin;x<=map.LandMargin;x+=stride)
                    heights.Add(map.Grade(RidgeLayout.OriginX+x,y));
                return heights.ToArray();
            }
            static void CheckRoots(RidgeMap map,RidgeMap other)
            {
                var field=map.WithSites(Array.Empty<RidgeSite>());
                bool crossedWater=false;
                foreach(var (x,y,_,_) in map.HighlandForest())
                {
                    if(!field.HighlandRoot(x,y) || field.Grade(x,y)<=RidgeCoast.Water || field.RiverWet(x,y))
                        throw new InvalidOperationException($"Missing or submerged root at {x},{y} on {map.Code}.");
                    // Negative control in each direction. A root copied to
                    // the other survey would stand in an actual watercourse.
                    if(crossedWater || !other.SurveyedDrainage(y) || !other.RiverWet(x,y)) continue;
                    Check(!other.HighlandRoot(x,y),$"Root leaked from {map.Code} into {other.Code}.");
                    crossedWater=true;
                }
                Check(crossedWater,$"No distinguishing wet-bed control for {map.Code} against {other.Code}.");
            }

            const int seed=615;
            var first=Roll(seed);
            var heights=Relief(first);
            var water=first.TidalWalls.ToArray();
            var roots=first.HighlandForest().ToArray();
            var second=Roll(68231);
            Check(!first.SameSurvey(second) && !ValleyScene.KeepTerrain(first,second,true,true) &&
                !heights.SequenceEqual(Relief(second)) &&
                !second.TidalWalls.SequenceEqual(water) && !roots.SequenceEqual(second.HighlandForest()),
                "Distinct rolls reused terrain, drainage or highland timber.");
            CheckRoots(first,second);
            CheckRoots(second,first);
            var repeat=Roll(seed);
            foreach(var map in new[]{first,repeat})
                Check(first.SameSurvey(map) && heights.SequenceEqual(Relief(map)) &&
                    map.TidalWalls.SequenceEqual(water) && roots.SequenceEqual(map.HighlandForest()),
                    $"Changing surveys contaminated the original or its reroll on {map.Code}.");
            CheckRoots(repeat,second);
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void ViewerCutUsesOneBoundedDirectTurnWithoutReusingTheOldGrant()
        {
            static void Reject(Action run)
            {
                try { run(); }
                catch(RidgePlantSubmission.StorageUnavailable) { return; }
                throw new InvalidOperationException("An unsafe cut received a plant draw.");
            }
            var roster=RidgeRoster.Pair(Side.Custodians,Side.FarShore,false);
            var west=DuelView.EditorAudience(roster,0,Array.Empty<Contact>());
            var east=DuelView.EditorAudience(roster,1,Array.Empty<Contact>());
            var first=new RidgePresentationFrame(west,1,1,0,0);
            var other=new RidgePresentationFrame(east,1,1,0,0);
            var unsealed=new RidgePresentationFrame(new DuelView(),1,1,0,0);
            // A public reader still owns its allocation throughout the cut.
            // No CPU checks, new audience or elapsed frame can release it.
            var budget=new RidgePlantSubmission.StorageBudget("cut");
            var markers=new RidgePlantSubmission.Markers();
            var held=budget.Reserve(sizeof(uint),sizeof(uint));
            markers.Submit();
            markers.Close(held.Dispose);
            for(int depth=2;depth<=RidgePlantSubmission.Viewer.MaxPages;depth++)
            {
                var cut=new RidgePlantSubmission.Viewer.Admission();
                Reject(()=>cut.DirectCut(0,depth,0,first,other,RidgePlantSubmission.Viewer.FullPacket));
                Reject(()=>cut.DirectCut(0,depth,0,unsealed,unsealed,RidgePlantSubmission.Viewer.FullPacket));
                Reject(()=>cut.DirectCut(0,depth,0,first,default,RidgePlantSubmission.Viewer.FullPacket));
                Reject(()=>cut.DirectCut(0,depth,1,first,first,RidgePlantSubmission.Viewer.FullPacket));
                cut.DirectCut(0,depth,0,first,first,RidgePlantSubmission.Viewer.FullPacket);
                Reject(()=>cut.DirectCut(0,depth,0,other,other,RidgePlantSubmission.Viewer.FullPacket));
                Reject(()=>cut.DirectCut(1,depth,0,first,first,RidgePlantSubmission.Viewer.FullPacket));
                for(int i=1;i<depth;i++)
                {
                    var next=new RidgePresentationFrame(east,(ulong)i,2,0,0);
                    cut.DirectCut(i,depth,0,next,next,RidgePlantSubmission.Viewer.FullPacket);
                }
                Check(!cut.Stalled && budget.Count==1 && budget.Bytes==sizeof(uint),
                    "An ordinary audience change lost its direct turn or freed an old page.");
                Reject(()=>cut.DirectCut(depth,depth,0,default,default,RidgePlantSubmission.Viewer.FullPacket));
                Check(cut.Stalled,"A retiring viewer bypassed the queue bound.");

                var busy=new RidgePlantSubmission.Viewer.Admission();
                Check(!busy.Accept(false,0,1,depth,0,RidgePlantSubmission.Viewer.FullPacket),"A busy device granted a page.");
                for(int i=1;i<depth;i++) busy.DirectCut(i,depth,0,default,default,RidgePlantSubmission.Viewer.FullPacket);
                Reject(()=>busy.DirectCut(depth,depth,0,first,first,RidgePlantSubmission.Viewer.FullPacket));
                Check(busy.Stalled,"A cut restarted an exhausted queue turn.");
            }
            markers.Resolve(false);
            Check(budget.Count==0 && budget.Bytes==0,"Terminal marker did not release the old owner.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void PlantWorkBoundsAndDelayedCompletion()
        {
            RidgePlanting.CheckSubmissionBudget();
            RidgePlanting.CheckLandscapeEnvelope();
            // A clipped or withdrawn member must never survive in a far stand.
            // Exercise the same projected limits and resident grants without a GPU.
            RidgePlanting.CheckHorizonScale();
            RidgePlanting.CheckCanopyMass();
            var lens=new GameObject("Plant projection boundary").AddComponent<Camera>();
            lens.enabled=false;
            lens.aspect=4128f/2586;
            lens.fieldOfView=60;
            lens.farClipPlane=2000;
            var surface=new Material(Resources.Load<Shader>("Valley/ValleySurface"));
            try
            {
                RidgePlanting.Submissions.CheckProjectedViewer(lens,surface,lens.transform);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(surface);
                UnityEngine.Object.DestroyImmediate(lens.gameObject);
            }
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void SignalStylesUseOnlyObservedStationsAndKnownHomes()
        {
            var pair=new DuelView().PairedView();
            pair.SwitchPairedViewer(1);
            Check(pair.Controls(1) && !pair.Controls(0) && pair.Hostile(0) && !pair.Hostile(1),
                "Changing viewer kept the old grants.");
            var roster=new RidgeRoster(
                new RidgeParticipant(0,0,Side.Custodians,RidgeController.Human),
                new RidgeParticipant(1,1,Side.FarShore,RidgeController.Human),
                new RidgeParticipant(2,0,Side.FarShore,RidgeController.Computer));
            var map=RidgeMap.Reference;
            int pad=map.Homelands[^1],id=map.ServiceId(pad);
            for(int seat=0;seat<roster.Count;seat++)
            {
                var features=new RidgeFeature[RidgeFeature.Limit];
                var report=new DuelView { Seat=seat,Layout=map,Features=features,HomePad=-1 }.WithRoster(roster);
                report.HomePads[2]=pad;
                Check(ValleyScene.SignalStyle(report,id)==null,"An unseen station rendered from home knowledge");
                features[id]=new RidgeFeature { Seen=true,Health=1 };
                report.Features=features;
                Check(ValleyScene.SignalStyle(report,id)==Side.FarShore,
                    "Station style was inferred from the viewer or district index");
                report.HomePads[2]=-1;
                Check(ValleyScene.SignalStyle(report,id)==Side.Custodians,
                    "Station style leaked the hidden owner");
            }
        }

        // Read the posed axes independently of the renderer's cached
        // diameter. A map width cannot predict a particular plant's tier.
        private static float HerbRange(LODGroup group,Matrix4x4 pose,Vector3 eye)
        {
            float span=group.size*Mathf.Max(pose.GetColumn(0).magnitude,
                Mathf.Max(pose.GetColumn(1).magnitude,pose.GetColumn(2).magnitude));
            float range=Vector3.Distance(eye,pose.MultiplyPoint3x4(group.localReferencePoint))/span;
            Check(range>0 && float.IsFinite(range),"Invalid posed root-bed range.");
            return range;
        }

        // Real growth under the two new shoulders. Place a known dock
        // and depot only in the supplied view. The same rooted matrices
        // must survive a change of viewer without phantom shadow casters.
        private static void RelayCover(RidgeMap chart,ShoreSite berth,ValleyMesh growth,Material surface,Plane[] box)
        {
            var dock=new Contact { Id=21,Seat=0,Kind=Hull.Dock,Health=1,X=berth.X,Y=berth.Y,Heading=berth.Heading };
            var report=new DuelView { Seat=0,Map=Arena.Ridge,Layout=chart,Units=new[]{dock} }.PairedView();
            var quay=RidgeSiting.Site(chart,dock.Id,dock.Seat,Hull.Dock,dock.X,dock.Y,dock.Heading);
            Check(chart.Fits(quay),"The test pier is not supported by the surveyed shelf.");
            Check(ValleyScene.InstalledApron(report,dock,out var site),"Missing relay apron.");
            Check(RidgeFootingCuts.TryService(chart,site,out float reach,out float bend),"Missing relay drive.");
            bool Lane(Vector3 p)
            {
                double x=RidgeLayout.OriginX+1000d*p.x,y=chart.MainY-1000d*p.z;
                float d=(float)(-site.Along(x,y)-site.Pier.DryLength)*.001f;
                float across=(float)site.Across(x,y)*.001f;
                float margin=2*RidgePlanting.WindMargin;
                float half=RidgeSettlements.DriveHalfWidth;
                if (d<half || d>reach) return false;
                float t=Mathf.InverseLerp(half,reach,d);
                return Mathf.Abs(across-bend*t*t*(3-2*t))<=half-margin;
            }
            // A reported depot hides only plants at a supported dry site.
            // Find it from actual regrowth without relying on a fixed coast.
            var occupied=chart.WithSites(new[]{quay});
            RidgeSite Pad()
            {
                foreach(var (_,pose) in growth.Plants!)
                {
                    var root=(Vector3)pose.GetColumn(3);
                    int x=RidgeLayout.OriginX+Mathf.RoundToInt(root.x*1000);
                    int y=chart.MainY-Mathf.RoundToInt(root.z*1000);
                    long dx=x-dock.X,dy=y-dock.Y,gap=2L*site.Pier.DockHalf;
                    if(x>=chart.MainCourse(y) || dx*dx+dy*dy<gap*gap || Lane(root)) continue;
                    var trial=new RidgeSite(22,0,Hull.Depot,x,y,scale:chart.Scale);
                    if(y-trial.HalfY>chart.Coast.ShelfTop && Mathf.Abs(x-RidgeLayout.OriginX)+trial.HalfX<chart.Coast.SideStart)
                        continue;
                    if(occupied.Fits(trial)) return trial;
                }
                throw new InvalidOperationException("No rooted coastal depot control on "+chart.Code);
            }
            var pad=Pad();
            var depot=new Contact { Id=pad.Id,Seat=0,Kind=Hull.Depot,Health=1,X=pad.X,Y=pad.Y };
            var centre=RidgeField.World(pad.X,pad.Y,chart.Station);
            bool Inside(Vector3 p)=>Mathf.Abs(p.x-centre.x)<pad.HalfX*.001f &&
                Mathf.Abs(p.z-centre.z)<pad.HalfY*.001f;
            var root=new GameObject("Shore relay cover");
            try
            {
                var waterfront=root.AddComponent<RidgeWaterfront>();
                var field=new RidgePlanting(surface,8);
                field.Add(growth,root.transform);
                var eye=centre+Vector3.up*20;
                float original=chart.Margin*.001f,near=0,far=float.PositiveInfinity;
                var kits=new Dictionary<string,(LODGroup Group,RidgeLod.Profile Profile,Mesh[] Levels)>();
                var closeMeshes=new HashSet<Mesh>();
                var distantMeshes=new HashSet<Mesh>();
                var expected=new Dictionary<(Matrix4x4,Mesh),int>();
                int nearCount=0;
                foreach(var (key,placement) in growth.Plants!)
                {
                    if(!kits.TryGetValue(key,out var kit))
                    {
                        var group=RidgeKit.RequirePrefab(key).GetComponent<LODGroup>();
                        var profile=RidgeLod.For(key);
                        var tiers=group.GetLODs();
                        Check(!profile.Pixels && tiers.Length==profile.Count && tiers.Length>=2 &&
                            profile.thresholds[tiers.Length-1]==0 && profile.thresholds[tiers.Length-2]>0,
                            $"Invalid relay profile for {key}.");
                        var models=new Mesh[tiers.Length];
                        for(int i=0;i<tiers.Length;i++)
                        {
                            models[i]=MeshAt(key,i);
                            Check(models[i]!=null && Array.IndexOf(models,models[i])==i &&
                                Mathf.Approximately(tiers[i].screenRelativeTransitionHeight,profile.thresholds[i]),
                                $"Mismatched relay mesh or transition for {key}/{i}.");
                        }
                        kits[key]=kit=(group,profile,models);
                        closeMeshes.Add(models[0]);
                        distantMeshes.Add(models[models.Length-1]);
                    }
                    var pose=placement*Matrix4x4.Scale(kit.Group.transform.localScale);
                    float range=HerbRange(kit.Group,pose,eye);
                    near=Mathf.Max(near,2*range*kit.Profile.thresholds[0]);
                    far=Mathf.Min(far,.5f*range*kit.Profile.thresholds[kit.Profile.Count-2]);
                    int tier=kit.Profile.Select(original/range);
                    if(tier==0) nearCount++;
                    var sample=(pose,kit.Levels[tier]);
                    expected.TryGetValue(sample,out int copies);
                    expected[sample]=copies+1;
                }

                HashSet<Vector3> Read(float scale,HashSet<Mesh>? endpoint)
                {
                    var spots=new HashSet<Vector3>();
                    field.Inspect(eye,scale,box,(settings,mesh,poses,first,count)=>{
                        var mode=closeMeshes.Contains(mesh) ? ShadowCastingMode.On : ShadowCastingMode.Off;
                        if(!settings.receiveShadows || settings.shadowCastingMode!=mode ||
                            endpoint!=null && !endpoint.Contains(mesh))
                            throw new InvalidOperationException($"Relay {mesh.name} at {scale} " +
                                $"cast {settings.shadowCastingMode} instead of {mode}, or missed the requested tier.");
                        for(int i=first;i<first+count;i++)
                        {
                            if(endpoint==null)
                            {
                                var sample=(poses[i],mesh);
                                if(!expected.TryGetValue(sample,out int copies))
                                    throw new InvalidOperationException($"Unexpected relay tier or duplicate {mesh.name} " +
                                        $"at {poses[i].GetColumn(3)} with projection {scale}.");
                                if(copies==1) expected.Remove(sample);
                                else expected[sample]=copies-1;
                            }
                            spots.Add(poses[i].GetColumn(3));
                        }
                    });
                    return spots;
                }
                // Preserve the original full-shelf view, including the
                // distant non-casting herbs. Separately demand that every
                // close mesh cast and the same occupied far roots do not.
                var sampled=Read(original,null);
                Check(expected.Count==0,"Missing relay poses in the mixed-distance projection.");
                var open=Read(near,closeMeshes);
                Check(open.SetEquals(sampled),"The close relay view changed the public root set.");
                Check(open.Any(Inside),"Missing public plants at the supported relay depot.");
                // The shelf may already have a bare drive. Keep the entire
                // generated set above. Exercise a planted lane and an exposed
                // shoulder with a separate, explicit pair of native roots on
                // the actual grade, outside both reserved dock rectangles.
                bool ClearOf(Vector3 p,(int L,int T,int R,int B) rect)
                {
                    double x=RidgeLayout.OriginX+1000d*p.x,y=chart.MainY-1000d*p.z;
                    double clearance=1000d*ValleyTerrain.ReturnCrown;
                    return x<rect.L-clearance || x>rect.R+clearance ||
                           y<rect.T-clearance || y>rect.B+clearance;
                }
                Vector3 Witness(float shift)
                {
                    float d=reach-RidgeSettlements.DriveHalfWidth*.5f;
                    float t=Mathf.InverseLerp(RidgeSettlements.DriveHalfWidth,reach,d);
                    var p=site.At(-site.Pier.DryLength-Mathf.RoundToInt(1000*d),
                        Mathf.RoundToInt(1000*(bend*t*t*(3-2*t)+shift)));
                    var at=RidgeField.World(p.X,p.Y,chart.Station);
                    at.y=.001f*chart.Grade(p.X,p.Y);
                    return at;
                }
                bool Free(Vector3 p)=>ClearOf(p,site.DockBounds) && ClearOf(p,RidgeFootingCuts.FirmBounds(site))
                    && !Inside(p) && !open.Contains(p);
                var track=Witness(0);
                float shoulder=2*RidgeSettlements.DriveHalfWidth;
                var verge=Witness(shoulder);
                if(!Free(verge)) verge=Witness(-shoulder);
                Check(Free(track) && Free(verge) && Lane(track) && !Lane(verge),
                    "The relay lane control overlaps an apron, a depot or an existing root.");
                var staged=new ValleyMesh();
                var green=kits["NurseryGreen"];
                foreach(var position in new[]{track,verge})
                {
                    var pose=Matrix4x4.Translate(position);
                    staged.AddStand("NurseryGreen",pose);
                    float range=HerbRange(green.Group,pose*Matrix4x4.Scale(green.Group.transform.localScale),eye);
                    near=Mathf.Max(near,2*range*green.Profile.thresholds[0]);
                    far=Mathf.Min(far,.5f*range*green.Profile.thresholds[green.Profile.Count-2]);
                }
                field.Add(staged,root.transform);
                int natural=open.Count,naturalLane=open.Count(Lane);
                open.Add(track);
                open.Add(verge);
                Check(open.SetEquals(Read(near,closeMeshes)),"Staging disturbed the surveyed relay growth.");
                waterfront.ObserveStrand(chart,report,field);
                var approach=Read(near,closeMeshes);
                Check(!approach.Any(Lane) && approach.Contains(verge) && approach.Any(Inside) &&
                    approach.IsProperSubsetOf(open),
                    "Dock missed the drive or hid the unreported depot.");
                report.Units=new[]{dock,depot};
                waterfront.ObserveStrand(chart,report,field);
                var built=Read(near,closeMeshes);
                Check(!built.Any(Inside) && built.Count>0 && built.IsProperSubsetOf(approach) &&
                    built.SetEquals(Read(far,distantMeshes)),"The occupied shelf leaked or lost plants at a tier change.");
                waterfront.ObserveStrand(chart,null,field);
                Check(open.SetEquals(Read(near,closeMeshes)),"Hidden construction persisted in the public shoulder.");
                Debug.Log($"Relay cover {chart.Code} near={nearCount}/{growth.Plants!.Count} natural={natural} " +
                    $"inLane={naturalLane} staged=2 dock={approach.Count} depot={built.Count}");
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }

        // Decorative recruits share kits with solid stems, but don't appear
        // in TrimRoots. Exercise the actual placement and batch masks when
        // a report changes without a single change to the solid stem set.
        private static void CheckNurseTrees(RidgeMap map,Material surface,Transform root,Plane[] box)
        {
            // A public proposal does not imply either an occupant or a nearby
            // tree. Choose the control by actual trunk clearance and proximity.
            (RidgeSite Site,(int X,int Y) Neighbour) OpenEdge()
            {
                var cut=new HashSet<(int,int)>();
                foreach(int pad in map.Homelands)
                {
                    var home=map.Pad(pad);
                    var plate=new RidgeSite(1,0,Hull.Base,home.X,home.Y,scale:map.Scale);
                    cut.Clear();
                    map.TrimRoots(plate,cut);
                    if(cut.Count!=0) continue;
                    foreach(var stem in map.HighlandForest())
                        if(plate.Distance(stem.X,stem.Y)<plate.LocalHalfX*2)
                            return (plate,(stem.X,stem.Y));
                }
                throw new InvalidOperationException("Need an open home with solid neighbours.");
            }
            var (site,neighbour)=OpenEdge();
            Check(map.HighlandRoot(neighbour.X,neighbour.Y) && !map.HighlandRoot(neighbour.X+1,neighbour.Y),
                "The public stem lookup must match the exact planting socket.");
            var floor=RidgeField.World(site.X,site.Y,map.Station)+Vector3.up*(.001f*map.Grade(site.X,site.Y));
            float edge=site.LocalHalfX*.001f;
            var retained=RidgeField.World(neighbour.X,neighbour.Y,map.Station);
            retained.y=floor.y;
            var field=new RidgePlanting(surface,0,false);
            var tiles=new ValleyMesh();
            tiles.AddStand("FirWide",Matrix4x4.Translate(floor));
            tiles.AddStand("LarchSlim",Matrix4x4.Translate(floor+Vector3.left*(edge*.5f)));
            tiles.AddStand("Fir",Matrix4x4.Translate(retained));
            // The root stands clear. Only the wind-expanded crown envelope
            // can reach the plate. Keep both parts together through removal.
            var outside=Matrix4x4.Translate(floor+Vector3.right*(edge+RidgePlanting.WindMargin*.5f));
            tiles.AddStand("QuayTierWood",outside);
            tiles.AddStand("QuayTierLeaf",outside);
            field.Add(tiles,root);
            var building=new Contact{Id=site.Id,Seat=site.Seat,Kind=site.Kind,X=site.X,Y=site.Y,Health=1};
            var occupied=map.WithSites(new[]{site});
            var seen=new DuelView{Seat=0,Layout=occupied,Units=new[]{building}}.PairedView();
            var hidden=new DuelView{Seat=1,Layout=occupied,Units=Array.Empty<Contact>()}.PairedView();
            void AssertTrees(DuelView? view,int count)
            {
                if(view==null) field.ClearOccupied();
                else field.Occupied(view,Span<float>.Empty);
                int all=0,solid=0;
                field.Inspect(Vector3.zero,map.Margin*.001f,box,(_,_,poses,start,n)=>{
                    all+=n;
                    for(int i=start;i<start+n;i++)
                        if(poses[i].MultiplyPoint3x4(Vector3.zero)==retained) solid++;
                });
                Check(all==count && solid==1,$"Expected {count} tree parts with one solid neighbour, got {all}/{solid}.");
            }
            AssertTrees(hidden,5);
            AssertTrees(seen,1);
            var late=new ValleyMesh();
            late.AddStand("LarchWide",Matrix4x4.Translate(floor+Vector3.forward));
            field.Add(late,root);
            AssertTrees(seen,1);
            AssertTrees(hidden,6);
            AssertTrees(seen,1);
            AssertTrees(null,6);

            // A public nurse pair in the actual first flank rank may yield
            // only to a reported HQ. A retained or restored hidden reader
            // must get both pieces and the original physical neighbour.
            var socket=site.Muster(0);
            Check(!map.HighlandRoot(socket.X,socket.Y),"Need a decorative flank root.");
            var flank=RidgeField.World(socket.X,socket.Y,map.Station);
            flank.y=floor.y;
            var rank=new ValleyMesh();
            rank.AddStand("QuayTierWood",Matrix4x4.Translate(flank));
            rank.AddStand("QuayTierLeaf",Matrix4x4.Translate(flank));
            field.Add(rank,root);
            AssertTrees(hidden,8);
            AssertTrees(seen,1);
            AssertTrees(hidden,8);
            AssertTrees(seen,1);
            AssertTrees(null,8);
        }

        // A split crown can reach the wall without the stem entering it.
        // Stage that overlap on an actual survey root. Check the drawn
        // wood, leaf, public probe and restored viewer in the same pass.
        private static void CheckCrownWall(RidgeMap map,Material surface,Transform root)
        {
            var tree=map.HighlandForest().First(p=>Math.Abs(p.X-RidgeLayout.OriginX)<map.Margin/2);
            int half=map.Scale.Site(Hull.Base).HalfX;
            const int gap=3000;
            var site=new RidgeSite(1,0,Hull.Base,tree.X-half-gap,tree.Y,scale:map.Scale);
            var cut=new HashSet<(int,int)>();
            map.TrimRoots(site,cut);
            Check(!cut.Contains((tree.X,tree.Y)),"Wall control cut the tree itself.");
            var foot=RidgeField.World(tree.X,tree.Y,map.Station);
            foot.y=.001f*map.Grade(site.X,site.Y);
            // The 41.1 degree wall admitted a corner after both survey
            // axes rounded outwards. Check the actual near-tier envelope.
            var local=new RidgeSite(1,0,Hull.Base,0,0,411,map.Scale);
            var offset=local.ToWorld(half+gap,340);
            var rotated=new RidgeSite(1,0,Hull.Base,tree.X-offset.X,tree.Y-offset.Y,411,map.Scale);
            var wall=new RidgePlanting.TreePlate(map,rotated);
            var pivot=foot;
            pivot.y=.001f*map.Grade(rotated.X,rotated.Y);
            var shape=Resources.Load<Mesh>("Valley/Kits/QuayTierLeaf_LOD0").bounds;
            Bounds Envelope(Vector2 fit)
            {
                var span=new Vector3(fit.x,1,fit.y);
                var wind=Vector3.one*RidgePlanting.WindMargin;
                var envelope=new Bounds();
                envelope.SetMinMax(pivot+Vector3.Scale(shape.min,span)-wind,
                    pivot+Vector3.Scale(shape.max,span)+wind);
                return envelope;
            }
            var conflict=Envelope(Vector2.one);
            Check(wall.Intersects(conflict) && !wall.Intersects(Envelope(wall.Fit(pivot,conflict))),
                "A diagonal wall still intersects the fitted crown.");
            var original=Matrix4x4.Translate(foot);
            var field=new RidgePlanting(surface,0);
            var crop=new ValleyMesh();
            crop.AddStand("QuayTierWood",original);
            crop.AddStand("QuayTierLeaf",original);
            field.Add(crop,root);
            var hq=new Contact{Id=site.Id,Seat=0,Kind=site.Kind,Health=1,X=site.X,Y=site.Y};
            var chart=map.WithSites(new[]{site});
            var seen=new DuelView{Seat=0,Layout=chart,Units=new[]{hq}}.PairedView();
            var hidden=new DuelView{Seat=1,Layout=chart,Units=Array.Empty<Contact>()}.PairedView();
            var eye=new GameObject("Wall contact control");
            var draws=new RidgePlanting.Submissions(surface,surface,false);
            try
            {
                var camera=eye.AddComponent<Camera>();
                camera.enabled=false;
                camera.transform.position=foot+Vector3.up*18;
                camera.transform.LookAt(foot,Vector3.right);
                var origins=new[]{foot+Vector3.up*5};
                int count=0;
                bool occupied=false,penetrated=false;
                Matrix4x4 first=default;
                draws.InspectPublic=draws.InspectSubmission=(settings,mesh,poses,start,n)=>{
                    bool adjust=occupied && settings.layer!=RidgePlanting.SurveyLayer;
                    for(int i=start;i<start+n;i++)
                    {
                        var m=poses[i];
                        if(count++==0) first=m;
                        Check(m.Equals(first) && m.MultiplyPoint3x4(Vector3.zero)==foot &&
                            m.m11==1 && m.m22==1 && m.m00>0,"Detached or displaced retained crown.");
                        float face=gap*.001f+m.m00*mesh.bounds.min.x;
                        if(adjust) Check(face>=RidgePlanting.WindMargin && m.m00<1,
                            "An observed building retained a penetrating branch.");
                        else
                        {
                            Check(m.Equals(original),"A private wall altered the hidden or public tree.");
                            penetrated|=face<0;
                        }
                    }
                };
                void Read(DuelView? view,bool expect)
                {
                    if(view==null) field.ClearOccupied();
                    else field.Occupied(view,Span<float>.Empty);
                    count=0;
                    penetrated=false;
                    occupied=expect;
                    draws.Begin(camera,false,true);
                    draws.AddGround(field);
                    draws.SubmitSurvey(RidgeField.SurveyMask,origins);
                    Check(count==2 && penetrated && !draws.SurveyStarted && !draws.ViewerComplete,
                        "Missing original public branch crossing or a CPU observer acquired a live frame.");
                    count=0;
                    draws.RestoreAndSubmitViewer();
                    Check(count==2 && !draws.Deferred && !draws.ViewerComplete,
                        "A surviving root lost its trunk or foliage, or inspection earned a live receipt.");
                }
                Read(hidden,false);
                Read(seen,true);
                Read(seen,true);
                Read(hidden,false);
                Read(seen,true);
                Read(null,false);
            }
            finally
            {
                draws.Clear();
                UnityEngine.Object.DestroyImmediate(eye);
            }
        }

        // A proposed footing or forgotten contact cannot cut a public tree.
        // Exercise current occupancy on the real stem list and count both
        // submitted broadleaf parts after an observer change and release.
        private static void CheckRootOccupancy(RidgeMap map,Material surface,Transform root,Plane[] box)
        {
            var tree=map.HighlandForest().First(p=>
                map.Fits(new RidgeSite(1,0,Hull.Tower,p.X,p.Y,437,map.Scale)));
            var site=new RidgeSite(1,0,Hull.Tower,tree.X,tree.Y,437,map.Scale);
            var neighbour=map.HighlandForest().First(p=>
                map.StandingTree(p.X,p.Y) &&
                site.Distance(p.X,p.Y)>RidgeMap.MaxFlare+1);
            RidgePlanting Pair(int x,int y)
            {
                var tile=new ValleyMesh();
                foreach(var p in new[]{(x,y),(neighbour.X,neighbour.Y)})
                {
                    var pose=Matrix4x4.Translate(RidgeField.World(p.Item1,p.Item2,map.Station));
                    tile.AddStand("QuayTierWood",pose);
                    tile.AddStand("QuayTierLeaf",pose);
                }
                var field=new RidgePlanting(surface,8,false);
                field.Add(tile,root);
                return field;
            }
            var target=RidgeField.World(tree.X,tree.Y,map.Station);
            var plants=Pair(tree.X,tree.Y);
            var building=new Contact {Id=1,Seat=0,Kind=Hull.Tower,Heading=site.Heading,
                X=site.X,Y=site.Y,Health=1};
            var occupied=map.WithSites(new[]{site});
            var known=new DuelView {Layout=occupied,Seat=0,Units=new[]{building}}.PairedView();
            var memory=new DuelView {Layout=occupied,Seat=1,Units=Array.Empty<Contact>()}.PairedView();
            void CheckParts(DuelView? report,int expected)
            {
                if(report==null) plants.ClearOccupied();
                else plants.Occupied(report,Span<float>.Empty);
                int self=0,outside=0;
                plants.Inspect(Vector3.zero,map.Margin*.001f,box,(_,_,poses,first,count)=>{
                    for(int j=first;j<first+count;j++)
                    {
                        var p=poses[j].MultiplyPoint3x4(Vector3.zero);
                        if(p==target) self++;
                        else outside++;
                    }
                });
                Check(self==expected && outside==2,
                    $"Visible tree parts {self} and neighbour {outside}, expected {expected} and 2.");
            }
            CheckParts(memory,2);
            CheckParts(known,0);
            CheckParts(known,0);
            CheckParts(memory,2);
            CheckParts(known,0);
            CheckParts(null,2);

            // The deck alone can change, with no structures or meadow
            // reservations. Never pull the physical span into the other seat.
            // Select a real rooted footing shared by the complete deck and
            // its surviving ramp. A legal map may offer no field work here.
            (RidgeMap Map,int Slot,(int X,int Y) Root) Bearing(RidgeMap ground)
            {
                var first=Enumerable.Range(0,ground.SpanCount).Select(ground.SpanNearY).ToArray();
                var second=Enumerable.Range(0,ground.SpanCount).Select(ground.SpanFarY).ToArray();
                for(int i=0;i<ground.SpanCount;i++)
                {
                    if(!ground.IsField(i))continue;
                    foreach(var pair in ground.BridgeRanges(i).Select(r=>(Y:r.Min,Far:r.Min))
                        .Prepend((Y:ground.SpanNearY(i),Far:ground.SpanFarY(i))))
                    {
                        if(!ground.CanBridge(i,pair.Y,pair.Far))continue;
                        first[i]=pair.Y;
                        second[i]=pair.Far;
                        var field=ground.WithWorks(ground.OpenMask.With(i),first,
                            ground.BuiltMask.With(i),ground.ClearedMask,farSites:second);
                        first[i]=ground.SpanNearY(i);
                        second[i]=ground.SpanFarY(i);
                        var cut=field.WithPassages(ground.OpenMask);
                        var roots=new HashSet<(int X,int Y)>();
                        cut.TrimDeckRoots(i,roots);
                        foreach(var foot in roots)
                        {
                            if(!ground.StandingTree(foot.X,foot.Y))continue;
                            foreach(var arm in cut.TidalSpans)
                            {
                                if(cut.DeckSection(arm)!=i)continue;
                                double x=arm.TX-arm.X,y=arm.TY-arm.Y;
                                double rx=foot.X-arm.X,ry=foot.Y-arm.Y;
                                double dot=x*rx+y*ry,square=x*x+y*y;
                                if(dot<0 || dot>square ||
                                    Math.Abs(x*ry-y*rx)>Math.Sqrt(square)*field.FullHalfWidth(i))continue;
                                return (field,i,foot);
                            }
                        }
                    }
                }
                return (ground,-1,default);
            }
            var (deck,span,ramp)=Bearing(map);
            foreach(int seed in new[]{615,116658273,4})
            {
                if(span>=0)break;
                if(!RidgeMap.TryRollBoard(seed,false,RidgeConfig.Standard.CoverCount,null,out var alternate))continue;
                map=alternate.WithSites(Array.Empty<RidgeSite>());
                (deck,span,ramp)=Bearing(map);
            }
            Check(span>=0,"No independently rooted field-bearing control in the survey sample.");
            neighbour=map.HighlandForest().First(p=>deck.StandingTree(p.X,p.Y));
            target=RidgeField.World(ramp.X,ramp.Y,map.Station);
            plants=Pair(ramp.X,ramp.Y);
            var hidden=new DuelView{Seat=1,Layout=deck}.PairedView();
            DuelView Seen(RidgeMap survey)
            {
                var rows=new RidgePassage[survey.SpanCount];
                rows[span]=new RidgePassage{Built=true,Seen=true,Open=survey.Open(span),
                    Y=survey.SpanNearY(span),FarY=survey.SpanFarY(span)};
                return new DuelView{Seat=0,Layout=survey,Passages=rows}.PairedView();
            }
            CheckParts(hidden,2);
            CheckParts(Seen(deck),0);
            CheckParts(Seen(deck.WithPassages(map.OpenMask)),0);
            CheckParts(hidden,2);
            CheckParts(Seen(deck),0);
            CheckParts(null,2);
        }

        // Place two staged saplings under genuinely disjoint legal views.
        // The failing control is the unfiltered draw: its overhanging boughs
        // can survive the pixel mask when their foot is hidden. A new terrain
        // layout or a change to per-site batching must retain both decisions.
        private static void CheckKnownRoots(RidgeMap map,Material surface,Transform root,Plane[] box)
        {
            // A nearest-cell test leaks foliage at a diagonal blind corner.
            // One unknown tap contributes exactly a quarter at the corner
            // and zero at the visible centre. Both padded edges must clamp.
            byte[] current={255,0,0,0},seen={0,255,255,0};
            float Blind(float x,float y)=>RidgeSurveyMask.UnknownWeight(current,seen,2,2,x,y);
            Check(Blind(.5f,.5f)==0 && Blind(1,1)==.25f && Blind(2,2)==1 &&
                Blind(0,0)==0 && Blind(2,.5f)==0 && Blind(.5f,2)==0 &&
                Blind(1.5f,.875f)==.375f && Blind(.75f,1.5f)==.25f,
                "Root visibility ignored filtered, current, remembered or clamped survey coverage.");
            var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,survey:map.Survey);
            using var record=game.Record();
            for (int i=0;i<game.SeatCount;i++)
                Check(game.Apply(i,new Directive(Maneuver.Commit,1)),"Root sight deployment rejected.");
            var west=game.View(0);
            var east=game.View(1);
            Vector3 Position(DuelView here,DuelView there)
            {
                Check(here.Exploration!=null && there.Exploration!=null &&
                    RidgeShroud.Required(here,false) && !RidgeShroud.Required(here,true),
                    "Missing private woodland survey.");
                var site=here.Units.First(unit=>unit.Seat==here.Seat &&
                    here.Exploration!.Explored(unit.X,unit.Y) && !there.Exploration!.Explored(unit.X,unit.Y));
                return RidgeField.World(site.X,site.Y,here.Layout.Station);
            }
            var a=Position(west,east);
            var b=Position(east,west);
            var field=new RidgePlanting(surface,8);
            var tile=new ValleyMesh();
            tile.AddStand("FirWide",Matrix4x4.Translate(a));
            tile.AddStand("FirWide",Matrix4x4.Translate(b));
            field.Add(tile,root);
            // Round-trip the actual transport. An in-process view alone
            // cannot expose a client relying on an omitted replay plane.
            static DuelView Packet(DuelView seat)
            {
                using var bytes=new System.IO.MemoryStream();
                using (var writer=new System.IO.BinaryWriter(bytes,System.Text.Encoding.UTF8,true))
                    DuelWire.WriteView(writer,seat);
                bytes.Position=0;
                using var reader=new System.IO.BinaryReader(bytes);
                Check(reader.ReadByte()==DuelWire.Playing,"Unexpected woodland packet.");
                // Match the local receiver's first publication. Only immutable
                // terrain is prepared. Sight and occupancy come from the wire.
                // Let the compiler bind optional transport arguments.
                var parsed=DuelWire.ReadView(reader,scale:seat.Layout.Scale,preparedSurvey:seat.Layout.Survey);
                Check(bytes.Position==bytes.Length && parsed.Seat==seat.Seat && parsed.Tick==seat.Tick &&
                    parsed.Layout.SameSurvey(seat.Layout) && parsed.Layout.SameDeposits(seat.Layout) &&
                    parsed.Exploration==null && RidgeShroud.Required(parsed,false),
                    "Live coverage control no longer exercises a report without replay history.");
                return parsed;
            }
            using var shroud=new RidgeShroud();
            void Expect(DuelView? seat,int mask,bool full=false)
            {
                var frame=shroud.BeginFrame(seat,full);
                field.RootSurvey(frame);
                int shown=0;
                field.Inspect(Vector3.zero,map.Margin*.001f,box,(_,_,poses,first,count)=>{
                    for(int i=first;i<first+count;i++)
                    {
                        var foot=poses[i].MultiplyPoint3x4(Vector3.zero);
                        int bit=foot==a ? 1 : foot==b ? 2 : 0;
                        Check(bit!=0 && (shown&bit)==0,"Unknown or duplicate shoreline crown.");
                        shown|=bit;
                    }
                });
                Check(shown==mask,$"Shoreline crown mask {shown}, expected {mask}.");
                shroud.Prepare(frame);
            }
            var packetWest=Packet(west);
            var packetEast=Packet(east);
            Expect(null,3);
            Expect(packetWest,1);
            Expect(packetWest,1);
            Expect(packetEast,2);
            Expect(packetEast,3,true);
            Expect(packetWest,1);
            Expect(null,3);
            Expect(west,1);
            Expect(east,2);
            Expect(east,2);
            var cut=new List<Rect> { new Rect(b.x-.5f,b.z-.5f,1,1) };
            field.ClearGround(cut,true);
            Expect(east,0);
            Expect(null,1);
            Expect(west,1);
            cut.Clear();
            field.ClearGround(cut,true);
            Expect(west,1);
            Expect(null,3);

            // Use the real inland and removable-lot submission route. One
            // unknown root supports both a public tree and a cuttable plant.
            // A cube must contain only the former, regardless of the seat.
            var inland=new RidgePlanting(surface,0);
            var lot=RidgePlanting.StandingGrove(surface);
            var tree=new ValleyMesh();
            var herb=new ValleyMesh();
            tree.AddStand("FirWide",Matrix4x4.Translate(b));
            herb.AddStand("NurseryGreen",Matrix4x4.Translate(b));
            inland.AddVerges(tree,root,null);
            lot.Add(herb,root);
            int feature=RidgeFeature.Grove(1,0);
            var viewer=new GameObject("Woodland observer");
            var draws=new RidgePlanting.Submissions(surface,surface,false);
            try
            {
                var camera=viewer.AddComponent<Camera>();
                camera.enabled=false;
                camera.transform.position=b+Vector3.up*12;
                camera.transform.LookAt(b,Vector3.right);
                var origins=new[]{b+Vector3.up};
                int visible=0,publicTrees=0;
                draws.InspectPublic=(settings,_,poses,start,count)=>{
                    Check(settings.layer==RidgePlanting.SurveyLayer && count==1 &&
                        poses[start].MultiplyPoint3x4(Vector3.zero)==b,"Private lot reached the public survey.");
                    publicTrees+=count;
                };
                draws.InspectSubmission=(settings,_,poses,start,count)=>{
                    int bit=settings.layer==0 ? 1 : settings.layer==8 ? 2 : 0;
                    Check(bit!=0 && (bit&visible)==0 && count==1 &&
                        poses[start].MultiplyPoint3x4(Vector3.zero)==b,"Duplicated or displaced woodland root.");
                    visible|=bit;
                };
                void Observe(DuelView seat,int expected,bool capture)
                {
                    var ground=shroud.BeginFrame(seat,false);
                    Check(ground.Roots.Active,"Lost the private root control.");
                    visible=publicTrees=0;
                    draws.Begin(camera,false,capture);
                    ValleyScene.DrawRooted(draws,ground,lot,feature);
                    ValleyScene.DrawRooted(draws,ground,inland);
                    if(capture)
                    {
                        draws.SubmitSurvey(RidgeField.SurveyMask,origins);
                        Check(publicTrees==1 && visible==0,"Private visibility changed the public cube.");
                        draws.RestoreAndSubmitViewer();
                    }
                    else draws.Submit();
                    Check(visible==expected,$"Woodland viewer submitted {visible}, expected {expected}.");
                    shroud.Prepare(ground);
                }
                Observe(packetWest,0,true);
                Observe(packetEast,3,false);
                Observe(packetEast,3,true);
                // Staged sight of a whole woodlot must not reveal even a
                // coincident public neighbour or survive loss of contact.
                DuelView Report(bool seen)
                {
                    var rows=new RidgeFeature[RidgeFeature.Limit];
                    rows[feature]=new RidgeFeature{Seen=seen,Health=RidgeFeature.Strength(west.Config,feature)};
                    return new DuelView{Seat=0,Map=Arena.Ridge,Layout=map,Config=west.Config,Features=rows}.PairedView();
                }
                Observe(Report(true),2,true);
                Observe(Report(false),0,false);
                Observe(packetWest,0,true);
                bool refused=false;
                try { inland.Inspect(Vector3.zero,1,box,(_,_,_,_,_)=>{}); }
                catch(InvalidOperationException e) when(e.Message.StartsWith("Missing plant survey")) { refused=true; }
                Check(refused,"A consumed private mask survived its viewer.");
            }
            finally
            {
                draws.Clear();
                UnityEngine.Object.DestroyImmediate(viewer);
            }
        }

        // Stage three stems at a supported shoulder and two on an actual
        // turn. Compare live, public probe and restored submissions in order.
        private static void CheckLoadingEdge(RidgeMap chart,ShoreSite berth,Material leaves,string species,bool turn)
        {
            const int seat=0; // Exercise both owners below, independently of the landing.
            var dock=new Contact { Id=21,Seat=seat,Kind=Hull.Dock,Health=1,X=berth.X,Y=berth.Y,Heading=berth.Heading };
            var report=new DuelView { Seat=seat,Map=Arena.Ridge,Layout=chart,Units=new[]{dock} }.PairedView();
            Check(ValleyScene.InstalledApron(report,dock,out var site),"Missing installed loading edge.");
            var pier=site.Pier;
            Vector3 Bed(int beyond)
            {
                var p=site.At(-pier.DryLength-1750,-pier.DockHalf-beyond);
                var world=RidgeField.World(p.X,p.Y,chart.Station);
                world.y=chart.Grade(p.X,p.Y)*.001f;
                return world;
            }
            var lip=Bed(1050);
            var brush=Bed(4000);
            var outside=Bed(8050);
            float reach=0,bend=0;
            if(turn)
                Check(RidgeFootingCuts.TryService(chart,site,out reach,out bend) && bend!=0,
                    "Missing service curve.");
            Vector3 Drive(float t,float across)
            {
                float d=Mathf.Lerp(RidgeSettlements.DriveHalfWidth,reach,t);
                var p=site.At(-pier.DryLength-Mathf.RoundToInt(d*1000),Mathf.RoundToInt(across*1000));
                var world=RidgeField.World(p.X,p.Y,chart.Station);
                world.y=chart.Grade(p.X,p.Y)*.001f;
                return world;
            }
            Vector3 track=default,verge=default;
            if(turn)
            {
                // Verify both padded boundaries at half travel. The lane
                // and chord can still overlap here, so measure independent
                // on- and off-track roots farther along the real turn.
                var lane=new RidgePlanting.ServiceLane(chart,site);
                const float margin=2*RidgePlanting.WindMargin;
                const float half=RidgeSettlements.DriveHalfWidth+margin;
                const float inset=RidgePlanting.WindMargin/4;
                bool Inside(Vector3 p)=>lane.Contains(new Vector2(p.x,p.z),margin);
                foreach(int sign in new[]{-1,1})
                    Check(Inside(Drive(.5f,.5f*bend+sign*(half-inset))) &&
                        !Inside(Drive(.5f,.5f*bend+sign*(half+inset))),"Wrong half-bend boundary.");
                bool Outside(Vector3 p,(int L,int T,int R,int B) b)
                {
                    double x=RidgeLayout.OriginX+p.x*1000d,y=chart.MainY-p.z*1000d;
                    double pad=ValleyTerrain.ReturnCrown*1000d;
                    return x<b.L-pad || x>b.R+pad || y<b.T-pad || y>b.B+pad;
                }
                bool Clear(Vector3 p)=>Outside(p,site.DockBounds) && Outside(p,RidgeFootingCuts.FirmBounds(site));
                const float t=ValleyMeshDataTests.ServiceVergeFraction;
                track=Drive(t,bend*t*t*(3-2*t));
                verge=Drive(t,0);
                Check(Clear(track) && Clear(verge) && Inside(track) && !Inside(verge),
                    "Apron overlap or missing arc would invalidate the verge control.");
            }
            var root=new GameObject("Observed loading edge");
            var viewer=new GameObject("Loading edge observer");
            var camera=viewer.AddComponent<Camera>();
            var draws=new RidgePlanting.Submissions(leaves,leaves,false);
            try
            {
                camera.enabled=false;
                camera.aspect=1.8f;
                var centre=turn ? (verge+track)*.5f : (lip+outside)*.5f;
                camera.transform.position=centre+Vector3.up*24;
                camera.transform.LookAt(centre,Vector3.right);
                var waterfront=root.AddComponent<RidgeWaterfront>();
                // This is public ground. Layer 8 is intentionally excluded from probes.
                var plants=new RidgePlanting(leaves,0);
                var tile=new ValleyMesh();
                foreach (var p in turn ? new[] { track,verge } : new[] { lip,brush,outside })
                    tile.AddStand(species,Matrix4x4.Translate(p));
                plants.Add(tile,root.transform);
                // An unfinished hull reserves its own footprint. The installed
                // apron clears the shoulder and the actual arc, never its chord.
                int all=turn ? 24 : 7,boat=turn ? 24 : 6,firm=turn ? 16 : 4;
                int shown=0;
                bool publicPass=false;
                draws.InspectPublic=draws.InspectSubmission=(settings,mesh,poses,start,count)=>{
                    Check(settings.camera==(publicPass ? null : camera) &&
                        settings.layer==(publicPass ? RidgePlanting.SurveyLayer : 0),
                        "Apron submissions mixed survey and viewer layers.");
                    for (int k=start;k<start+count;k++)
                    {
                        var p=poses[k].MultiplyPoint3x4(Vector3.zero);
                        int bit=p==lip ? 1 : p==brush ? 2 : p==outside ? 4 : p==track ? 8 : p==verge ? 16 : 0;
                        Check(bit!=0 && (shown&bit)==0,"An apron root moved or submitted twice.");
                        shown|=bit;
                    }
                };
                var origins=new[] { centre+Vector3.up };
                void Expect(DuelView? audience,int expected)
                {
                    waterfront.ObserveStrand(chart,audience,plants);
                    shown=0;
                    draws.Begin(camera,false,false);
                    draws.AddGround(plants);
                    Check(shown==0,"Loading edge emitted before whole-view admission.");
                    draws.Submit();
                    void RejectReplay()
                    {
                        try { draws.Submit(); }
                        catch(InvalidOperationException error) when(error.Message.StartsWith("Viewer submission requires")) { return; }
                        throw new InvalidOperationException("A consumed viewer admission was replayed.");
                    }
                    RejectReplay();
                    Check(shown==expected,$"Observed loading edge {shown}, expected {expected}.");
                    shown=0;
                    publicPass=true;
                    draws.Begin(camera,false,true);
                    draws.AddGround(plants);
                    draws.SubmitSurvey(RidgeField.SurveyMask,origins);
                    Check(!draws.SurveyStarted && shown==all,"Public lighting lost plants under a private dock.");
                    publicPass=false;
                    shown=0;
                    draws.RestoreAndSubmitViewer();
                    RejectReplay();
                    Check(shown==expected,$"Restored loading edge {shown}, expected {expected}.");
                }
                Expect(null,all);
                dock.BuildTotal=10;
                dock.BuildTicks=6;
                Expect(report,boat);
                dock.BuildTicks=1;
                Expect(report,boat);
                Expect(report,boat);
                report.SwitchPairedViewer(1-seat);
                Expect(report,boat);
                dock.BuildTicks=0;
                Expect(report,firm);
                dock.Seat=1-seat;
                Expect(report,firm);
                dock.Seat=seat;
                dock.Health=0;
                Expect(report,all);
                dock.Health=1;
                Expect(report,firm);
                report.Units=Array.Empty<Contact>();
                Expect(report,all);
            }
            finally
            {
                draws.Clear();
                UnityEngine.Object.DestroyImmediate(viewer);
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        // The first upper tile spans the closed shoulder west of the first
        // gate. A second, render-only rise used to lift the tree bed here
        // even while every road and lip probe still matched the survey.
        private static void CheckFeederBed(RidgeMap chart)
        {
            var tile=ValleyTerrain.Hinterland(chart).First();
            var mesh=tile.Stone.Bake(tile.Name,true);
            try
            {
                var tags=new List<Vector4>();
                mesh.GetUVs(0,tags);
                var vertices=mesh.vertices;
                int checkedPoints=0;
                for (int i=0;i<vertices.Length;i++)
                {
                    if (tags[i].w!=-2 && tags[i].w!=-1) continue;
                    var p=vertices[i];
                    int r=Mathf.RoundToInt(-p.x*1000),n=Mathf.RoundToInt(p.z*1000)+chart.Station;
                    if (r<RidgeMap.ShelfNear || r>=chart.GateRadius(0)-RidgeMap.GateHalf ||
                        n<=RidgeMap.OldNorth || n>=RidgeMap.ShelfEntry) continue;
                    int h=chart.Grade(RidgeLayout.OriginX-r,RidgeLayout.SouthY-n);
                    if (tags[i].w!=-2 || Mathf.RoundToInt(p.y*1000)!=h)
                        throw new InvalidOperationException($"Feeder floor {r},{n} expected {h} mm, got {p.y*1000}.");
                    checkedPoints++;
                }
                Check(checkedPoints>0,"No closed feeder bed sampled.");
            }
            finally { UnityEngine.Object.DestroyImmediate(mesh); }
        }

        // A pre-cut escarpment trunk can be high above the water and
        // still have no face beneath it. Check both generated batches in
        // survey mm, before camera culling. Genuine return planting south
        // of the cut remains part of the hillside, even outside the margin.
        private static void CheckTidalHillside(RidgeMap chart)
        {
            bool Supported(int across,int y) => y>=chart.ShelfTop &&
                (y>=chart.Bottom || across<=chart.LandMargin);
            int outside=chart.LandMargin+RidgeMap.ReliefPitch;
            Check(!Supported(outside,chart.MainY) &&
                Supported(outside,chart.Bottom+RidgeMap.ReliefPitch) &&
                !Supported(chart.LandMargin,chart.ShelfTop-RidgeMap.ReliefPitch),
                "Missing tidal cut and dry return controls.");
            int rear=0;
            void Inspect(ValleyMesh batch)
            {
                if (batch.Plants==null) return;
                foreach (var (key,pose) in batch.Plants)
                {
                    int across=Mathf.RoundToInt(Mathf.Abs(pose.m03)*1000);
                    int y=chart.MainY-Mathf.RoundToInt(pose.m23*1000);
                    if (!Supported(across,y))
                        throw new InvalidOperationException($"Unsupported hillside {key} on {chart.Code} at {pose.GetColumn(3)}.");
                    if (across>chart.LandMargin) rear++;
                }
            }
            foreach (var tile in ValleyTerrain.Hinterland(chart))
            {
                Inspect(tile.Canopy);
                Inspect(tile.Stone);
            }
            Check(rear>0,"Tidal clipping erased the dry rear planting on "+chart.Code);
        }

        // Inspect the entire centre line against actual grade on every
        // native level. The measured contact is below grade by the socket
        // inset and at most two bed deviations. Never infer a kit from tilt.
        private static bool DeadwoodSeated(RidgeMap chart,Matrix4x4 m,
            (Bounds[] boxes,Vector3 factor) timber)
        {
            var pose=RidgePlanting.PlantPose(m,timber.factor);
            // The two scans run down +Y with the outer bark facing -X.
            // Rolling either scan over leaves the support line unchanged.
            if (pose.m10>=0) return false;
            foreach (var box in timber.boxes)
            for (int j=0;j<=8;j++)
            {
                var p=pose.MultiplyPoint3x4(Vector3.up*(box.size.y*j*.125f));
                int x=RidgeLayout.OriginX+Mathf.RoundToInt(1000*p.x);
                int y=chart.MainY-Mathf.RoundToInt(1000*p.z);
                int depth=chart.Grade(x,y)-Mathf.RoundToInt(1000*p.y);
                // Millimetre sampling of the support tangent admits rounding
                // on either side of a survey edge, never a raised sleeper.
                if (depth<60 || depth>235 || chart.RiverWet(x,y)) return false;
            }
            return true;
        }

        // A branch may overhang the neighbouring soil. Its root must
        // belong to the actual surveyed stand, outside any open inlet.
        private static void CheckEstuaryWoods(RidgeMap chart,Material foliage,Transform root,
            Func<string,(Bounds[] boxes,Vector3 factor)> native)
        {
            float stock=Math.Min(RidgeScale.For(Side.Custodians,Hull.Patrol).HeightM,
                RidgeScale.For(Side.FarShore,Hull.Patrol).HeightM);
            Check(!EmbeddedChips(Matrix4x4.identity,.065f,stock,native("BeachcombOre")),
                "An unscaled cargo mound passed as embedded woodland scree.");
            bool Fits(Matrix4x4 m,int bank,int index)
            {
                int x=RidgeLayout.OriginX+Mathf.RoundToInt(m.m03*1000);
                int y=chart.MainY-Mathf.RoundToInt(m.m23*1000);
                if (chart.SurveyedDrainage(y) &&
                    (chart.RiverWet(x,y) || chart.Grade(x,y)<=RidgeCoast.Water+65)) return false;
                foreach (var b in chart.GroveBodies(bank,index))
                    if (Math.Abs(x-b.X)<=b.Width && Math.Abs(y-b.Y)<=b.Depth) return true;
                return false;
            }
            for (int bank=0;bank<RidgeMap.Banks;bank++)
            {
                int parents=0,saplings=0,ferns=0,clusters=0,rejected=0;
                int gravel=0,fallen=0;
                bool alternate=false;
                var forms=new HashSet<string>();
                int terminal=0;
                float span=Math.Max(chart.Margin,Math.Max(Math.Abs(chart.Top),chart.Bottom))*.002f;
                var box=GeometryUtility.CalculateFrustumPlanes(Matrix4x4.Ortho(-span,span,-span,span,-span,span));
                for (int id=0;id<chart.GroveCount;id++)
                {
                    var wood=new ValleyMesh();
                    var leaves=ValleyTerrain.Woodlot(chart,bank,id,wood);
                    var trunks=wood.Plants ?? new List<(string,Matrix4x4)>();
                    var plants=leaves.Plants ?? new List<(string,Matrix4x4)>();
                    var again=new ValleyMesh();
                    var next=ValleyTerrain.Woodlot(chart.Survey,bank,id,again);
                    Check(trunks.SequenceEqual(again.Plants ?? new List<(string,Matrix4x4)>()) &&
                        plants.SequenceEqual(next.Plants ?? new List<(string,Matrix4x4)>()),
                        "A public stand changed on regeneration.");
                    Check(plants.Count>=trunks.Count,"A canopy is missing the matching foliage.");
                    if(!alternate && trunks.Count>0)
                    {
                        // Deliberate local re-seed. A subsequent public draw
                        // must reproduce the original stem and foliage poses.
                        var trial=ValleyTerrain.Woodlot(chart,bank,id,new ValleyMesh(),714239);
                        Check(trial.Plants is { Count:>0 } && !plants.SequenceEqual(trial.Plants),
                            "A changed local seed failed to change the occupied canopy.");
                        var replay=ValleyTerrain.Woodlot(chart,bank,id,new ValleyMesh(),714239);
                        Check(replay.Plants!=null && replay.Plants.SequenceEqual(trial.Plants!),
                            "A local canopy seed failed to repeat.");
                        var original=ValleyTerrain.Woodlot(chart,bank,id,new ValleyMesh());
                        Check(plants.SequenceEqual(original.Plants!),"Local preview mutated the public draw.");
                        alternate=true;
                    }
                    var outer=chart.Grove(bank,id);
                    if (chart.GroveBodies(bank,id).Length>1) clusters++;
                    Vector3? windfall=null;
                    int deadwood=0;
                    for (int i=0;i<trunks.Count;i++)
                    {
                        var (key,m)=trunks[i];
                        var (leaf,pose)=plants[i];
                        Check(leaf==key.Replace("Wood","Leaf") && pose.Equals(m) && Fits(m,bank,id),
                            "Wood and crown became separated.");
                        parents++;
                    }
                    foreach (var (key,m) in plants)
                    {
                        int x=RidgeLayout.OriginX+Mathf.RoundToInt(m.m03*1000);
                        int y=chart.MainY-Mathf.RoundToInt(m.m23*1000);
                        int sink=chart.Grade(x,y)-Mathf.RoundToInt(m.m13*1000);
                        bool canopy=key.EndsWith("Leaf",StringComparison.Ordinal) || key is "FirWide" or "LarchWide" or "Fir";
                        bool sleeper=key is "FallenTrunk" or "RootCluster";
                        Check(m.determinant>0 && (canopy ? sink is >=65 and <=549 : sleeper ? sink is >=65 and <=148 : sink==65) &&
                            Fits(m,bank,id),$"Estuary {chart.Code} unsupported {key} at {x},{y}.");
                        Check(key is not ("Larch" or "LarchSlim" or "FirSlim"),
                            "Coarse conifer returned to a playable Estuary clearing.");
                        if (key=="BeachcombOre")
                        {
                            Check(EmbeddedChips(m,.065f,stock,native(key)),"Loose or buried woodland scree.");
                            gravel++;
                        }
                        else if (sleeper)
                        {
                            Check(DeadwoodSeated(chart,m,native(key)),$"A {key} missed its grade at {x},{y}.");
                            deadwood++;
                            windfall=(Vector3)m.GetColumn(3);
                            if (fallen++==0)
                            {
                                var raised=m;
                                raised.m13+=.3f;
                                Check(!DeadwoodSeated(chart,raised,native(key)),"An airborne windfall passed as seated.");
                                var buried=m;
                                buried.m13-=.3f;
                                Check(!DeadwoodSeated(chart,buried,native(key)),"A buried windfall passed as seated.");
                            }
                        }
                        else if (key is "LarchWide" or "FirWide" or "Fir")
                        {
                            Check(Mathf.Abs(m.m11)>.4f*m.GetColumn(1).magnitude,
                                "A living conifer returned as a windfall.");
                            forms.Add(key);
                            saplings++;
                        }
                        if (key=="NurseryGreen") ferns++;
                    }
                    var field=RidgePlanting.StandingGrove(foliage);
                    field.Add(wood,root);
                    if (trunks.Count>0)
                    {
                        var socket=(Vector3)trunks[0].Item2.GetColumn(3);
                        Check(field.TryTrunk(socket,true,out var cut,out float height) &&
                            cut==socket && height>0,"Missing real clearing socket.");
                    }
                    else Check(!field.TryTrunk(Vector3.zero,true,out _,out _),
                        "A canopy gap supplied an imaginary cutting socket.");
                    // At the terminal tier the broadleaf proxy carries both
                    // trunk and leaves. Only dedicated deadwood has a
                    // positive cutoff among the remaining single draws.
                    field.Add(leaves,root);
                    if (trunks.Count>0 && windfall is Vector3 near)
                        Check(field.TryTrunk(near,true,out var standing,out _) &&
                            trunks.Any(t=>(Vector3)t.Item2.GetColumn(3)==standing),
                            "A fallen tree intercepted the cutting socket.");
                    var proxies=new HashSet<Mesh>();
                    foreach (var (key,_) in trunks)
                    {
                        var prefab=RidgeKit.RequirePrefab(key.Replace("Wood","Leaf"));
                        var levels=prefab.GetComponent<LODGroup>().GetLODs();
                        proxies.Add(levels[levels.Length-1].renderers[0].GetComponent<MeshFilter>().sharedMesh);
                    }
                    int submitted=0,casting=0;
                    field.Inspect(Vector3.up*span,.0001f,box,(settings,mesh,_,_,count)=>{
                        bool paired=proxies.Contains(mesh);
                        Check(settings.shadowCastingMode==(paired ? ShadowCastingMode.On : ShadowCastingMode.Off),
                            "Lost mature shade or promoted distant ground cover.");
                        if (paired) casting+=count;
                        submitted+=count;
                    });
                    Check(submitted==plants.Count-deadwood && casting==trunks.Count,
                        "Terminal tier lost or duplicated a woodlot crown or caster.");
                    // Camera bounds alone cannot prove that a shadow misses
                    // all receivers. Keep only the paired distant casters.
                    var away=(Plane[])box.Clone();
                    away[0]=new Plane(Vector3.right,-span*3);
                    int remote=0;
                    field.Inspect(Vector3.up*span,.0001f,away,(settings,mesh,_,_,count)=>{
                        Check(proxies.Contains(mesh) && settings.shadowCastingMode==ShadowCastingMode.On,
                            $"A remote non-caster escaped clipping ({mesh.name}, {settings.shadowCastingMode}).");
                        remote+=count;
                    });
                    Check(remote==casting,$"Distant shadows lost without receiver proof ({remote}/{casting}).");
                    terminal+=submitted;
                    // Deliberately put a stem inside the enclosing rectangle
                    // at a corner that misses the union of the true bodies.
                    foreach (int dx in new[]{-outer.Width,outer.Width})
                    foreach (int dy in new[]{-outer.Depth,outer.Depth})
                    {
                        int x=outer.X+dx,y=outer.Y+dy;
                        bool inside=false;
                        foreach (var body in chart.GroveBodies(bank,id))
                            inside|=Math.Abs(x-body.X)<=body.Width && Math.Abs(y-body.Y)<=body.Depth;
                        if (inside) continue;
                        var bad=Matrix4x4.identity;
                        bad.m03=(x-RidgeLayout.OriginX)*.001f;
                        bad.m23=(chart.MainY-y)*.001f;
                        Check(!Fits(bad,bank,id),"Accepted a tree in an open inlet.");
                        rejected++;
                    }
                }
                Check(gravel>0 && fallen>0,$"Missing woodland scree or windfall on {chart.Code}/{bank}.");
                Check(alternate && parents>0 && forms.Count>1 && ferns>0 && clusters>0 && rejected>0,
                    "Missing mixed canopy, understory or open inlet on "+chart.Code);
                Debug.Log($"Estuary {chart.Code}/{bank} clusters={clusters} parents={parents} "+
                    $"saplings={saplings} forms={forms.Count} ferns={ferns} gravel={gravel} fallen={fallen} "+
                    $"terminal={terminal} invalidCorners={rejected}");
            }
        }

        // Reuse both production widths. A dry tile can discard only reflected
        // colour or receiver work. Any unresolved water edge must stay active.
        private static void CheckReturnReceivers(RidgeMap chart)
        {
            const int pitch=RidgeMap.ReliefPitch/1000,tile=8*pitch,half=tile/2;
            int join=RidgeMap.TidalJoin/1000;
            int margin=chart.LandMargin/1000;
            for(int sign=-1;sign<=1;sign+=2)
            {
                int first=sign*(margin+half+1);
                Check(!RidgePlanting.OnReturn(chart,sign*(margin+half),join+tile,tile) &&
                    !RidgePlanting.OnReturn(chart,first,join+half,tile) &&
                    RidgePlanting.OnReturn(chart,first,join+tile,tile) &&
                    !RidgePlanting.DryCoast(chart,sign*(chart.Margin/1000+1),join+tile,pitch),
                    "A displaced return touched the mainland sheet, wake or unsurveyed water.");
                bool dry=false,wet=false;
                for(int z=half;z<(chart.MainY-chart.ShelfTop)/1000 && !(dry && wet);z+=tile)
                for(int x=margin/tile*tile+half;x<chart.Margin/1000;x+=tile)
                {
                    int u=RidgeLayout.OriginX+sign*x*1000,v=chart.MainY-z*1000;
                    if(!RidgePlanting.OnReturn(chart,sign*x,z,tile))continue;
                    bool rejected=RidgePlanting.DryCoast(chart,sign*x,z,tile);
                    if(chart.Coast.Wet(u,v))
                    {
                        Check(!rejected,"Discarded an open-water return.");
                        wet=true;
                    }
                    else if(rejected) dry=true;
                }
                Check(dry && wet,"Missing wet and dry return controls on "+chart.Code);
            }
            int edges=0;
            foreach(var cut in chart.Coast.Cuts)
            {
                int x=((cut.X+cut.EndX)/2-RidgeLayout.OriginX)/1000;
                int z=(chart.MainY-(cut.Y+cut.EndY)/2)/1000;
                if(!RidgePlanting.OnReturn(chart,x,z,pitch))continue;
                Check(!RidgePlanting.DryCoast(chart,x,z,pitch),"Lost a sloping waterline.");
                edges++;
            }
            Check(edges>0,"No diagonal return shoreline on "+chart.Code);
            // TributarySurface covers all four neighbours of each flooded
            // station. A dry chart alone cannot certify a drainage or pond tile.
            foreach(var arm in chart.Tributaries)
            {
                int y=(arm.Low+arm.High)/2;
                if(!chart.SurveyedDrainage(y))continue;
                int x=(arm.X-RidgeLayout.OriginX)/1000,z=(chart.MainY-y)/1000;
                Check(!RidgePlanting.DryCoast(chart,x,z,pitch),"Lost a drainage or pond receiver.");
            }
        }

        // Check both mainland returns after generation. Verify that
        // observed occupation never changes the public planting sequence.
        private static void CheckReturnGrowth(RidgeMap chart)
        {
            var coast=chart.Coast!;
            var cover=new ValleyMesh();
            ValleyTerrain.Riparian(chart,coast,cover);
            int[] herbs=new int[RidgeMap.Banks];
            foreach (var (key,pose) in cover.Plants!)
            {
                int u=RidgeLayout.OriginX+Mathf.RoundToInt(pose.m03*1000);
                int v=chart.MainY-Mathf.RoundToInt(pose.m23*1000);
                if (v<coast.ShelfTop || Mathf.Abs(u-RidgeLayout.OriginX)<coast.SideStart ||
                    key is not ("NurseryGreen" or "NurseryBloom" or "StrandSedge" or "FieldBarley")) continue;
                Check(coast.Dry(u,v,0,0) && pose.m13<=chart.Grade(u,v)*.001f,
                    $"Detached return growth {key} at {u},{v}.");
                herbs[u<RidgeLayout.OriginX ? 0 : 1]++;
            }
            Check(herbs[0]>0 && herbs[1]>0,"Lost the return ground cover.");
            var baseline=new ValleyMesh();
            ValleyTerrain.PlantShore(chart,coast,baseline);
            var canopy=baseline.Plants!.Where(tree=>tree.Item1 is "FirWide" or "LarchWide")
                .Where(tree=>chart.MainY-tree.Item2.m23*1000>coast.ShelfTop+RidgeCoast.Slope)
                .Where(tree=>Mathf.Abs(tree.Item2.m03*1000)>coast.SideStart).ToList();
            Check(canopy.Count>1,"Missing seeded return controls.");
            var repeated=new ValleyMesh();
            ValleyTerrain.PlantShore(chart.DepositGround(),coast,repeated);
            Check(baseline.Plants!.SequenceEqual(repeated.Plants!),
                "Occupation changed the shoreline planting on the same disclosed layer.");
            Debug.Log($"Return growth {chart.Code} west={herbs[0]} east={herbs[1]}");
        }

        // Highest detached foot over all three native BeachcombOre levels.
        // Recheck with any mesh or pivot change. A normal cargo mound must
        // fail, and every LOD must retain visible tips above the root bed.
        private static bool EmbeddedChips(Matrix4x4 pose,float sink,float stock,
            (Bounds[] boxes,Vector3 factor) stones)
        {
            var axis=RidgePlanting.PlantPose(pose,stones.factor).GetColumn(1);
            foreach (var b in stones.boxes)
                if (axis.y*b.max.y<=sink || axis.y*b.max.y-sink>stock*.1f) return false;
            return axis.magnitude*.387f<sink;
        }

        private static void CheckSeamShoulders(RidgeMap chart)
        {
            var beds=ValleyTerrain.SeamBeds(chart).Where(b=>b.Home.HasValue).ToArray();
            Check(beds.Any(b=>b.Heart==1 && b.Run.sqrMagnitude>0),"No rooted opening shoulder.");
            var home=beds[0].Home.GetValueOrDefault();
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                var occupied=chart.WithSites(new[]{new RidgeSite(901,seat,Hull.Base,home.X,home.Y,scale:chart.Scale)});
                Check(ValleyTerrain.SeamBeds(occupied).Where(b=>b.Home.HasValue).SequenceEqual(beds),
                    "A private choice changed public bedding or exposed an occupied receiver.");
            }
            foreach(var bed in beds)
            {
                var pad=bed.Home.GetValueOrDefault();
                int reach=bed.Heart==1 ? 2*RidgeMap.ReliefPitch : ValleyTerrain.GroveApron;
                int x=bed.X+Mathf.RoundToInt(1000*bed.Run.x),y=bed.Y-Mathf.RoundToInt(1000*bed.Run.y);
                Check(pad.Distance(bed.X,bed.Y)>=reach && ValleyTerrain.OpenSeam(chart,bed.X,bed.Y,reach)
                    && pad.Distance(x,y)>=ValleyTerrain.GroveApron &&
                    ValleyTerrain.OpenSeam(chart,x,y,ValleyTerrain.GroveApron),
                    $"A tree or its soil tongue entered the receiver or haul at {bed.X},{bed.Y}.");
            }
            // Staged off-axis pickups on either face. A fixed offset
            // from the deposit can end inside the wall on the near side.
            int step=RidgeMap.ReliefPitch;
            foreach(int face in new[]{-1,1})
            foreach(int side in new[]{-1,1})
            {
                int u=home.X-side*home.HalfX,v=home.Y-face*3*home.HalfY;
                var first=(u+step,v);
                var last=(u-step,v);
                var rim=ValleyTerrain.RimShoulder(home,first,last,side,1,3*step);
                var reversed=ValleyTerrain.RimShoulder(home,last,first,side,1,3*step);
                Check(rim==reversed && (rim.X-home.X)*side==home.HalfX+3*step &&
                    (rim.Y-home.Y)*face==home.HalfY && home.Distance(rim.X,rim.Y)>=2*step &&
                    home.Distance(u+side*home.HalfX,home.Y)<2*step,
                    "A skewed load put the crown on the pad or changed side with socket order.");
            }
        }

        private static void CheckEstuaryMantle(RidgeMap chart,ValleyMesh extras,float ceiling,
            Func<string,(Bounds[] boxes,Vector3 factor)> native)
        {
            CheckSeamShoulders(chart);
            // A lateral root can land far from its original seed. Both
            // signs of a working apron must still reject the outermost
            // loaded worker and its wind-padded fringe, even after pruning
            // distant sites. Check the exact sweep anywhere boxes overlap.
            var limits=ValleyTerrain.LoadingBounds(chart);
            const int skirt=ValleyTerrain.GroveApron;
            int apron=2*RidgeLayout.Clearance+chart.Scale.Wall(Hull.Worker)+skirt;
            for(int id=0;id<chart.DrySites;id++)
            {
                if(chart.CoastNode(id)) continue;
                var site=chart.Site(id);
                for(int slot=0;slot<RidgeLayout.SlotCount;slot++)
                {
                    var load=chart.PickupAt(id,slot);
                    int end=load.Y+Math.Sign(load.Y-site.Y)*apron;
                    Check(limits[id].Contains(new Vector2Int(load.X,end)) &&
                        !ValleyTerrain.OpenSeam(chart,load.X,end,skirt,limits),
                        $"Moved herbs reached a public work face at {id}/{slot}.");
                    int distant=end+Math.Sign(load.Y-site.Y)*apron;
                    Check(ValleyTerrain.OpenSeam(chart,load.X,distant,skirt,limits)==
                        ValleyTerrain.OpenSeam(chart,load.X,distant,skirt),
                        $"Loading bounds displaced a neighbouring shoulder at {id}/{slot}.");
                }
            }
            var floor=ValleyTerrain.Verges(chart,default);
            // The broad tidal reserve also covers dry ground. Reject wet
            // roots through the actual water test, retaining dry shoulders.
            bool Dry(int x,int y)=>!chart.TributaryWet(x,y);
            int rejectedWet=0;
            foreach (var arm in chart.Tributaries)
                if (!Dry(arm.X,(arm.Low+arm.High)/2)) rejectedWet++;
            Check(chart.Tributaries.IsEmpty || rejectedWet>0,"The tributary test never rejected a wet bed.");
            var counts=new int[RidgeMap.Banks];
            var sedges=new int[RidgeMap.Banks];
            var ferns=new int[RidgeMap.Banks];
            int flowers=0,gravel=0,plates=0,sleepers=0;
            bool rootedSlope=false;
            var highland=new HashSet<(int x,int y)>();
            var slopes=new int[RidgeMap.Banks];
            foreach (var (x,y,_,_) in chart.HighlandForest())
            {
                Check(highland.Add((x,y)),"A highland stem was surveyed twice.");
                slopes[x<RidgeLayout.OriginX ? 0 : 1]++;
            }
            // A legal inland cell can be bare on one survey. Require a
            // populated patch on each survey before comparing its plants
            // with the independently generated full pass.
            List<(string,Matrix4x4)>? patch=null;
            foreach(var (bank,column,row) in new[]{(0,2,5),(1,2,5),(0,4,5),(1,4,5),(0,10,10),(1,10,10)})
            {
                patch=ValleyTerrain.Verges(chart,default,(bank,column,row,0)).Plants;
                if(patch is { Count:>0 }) break;
            }
            Check(patch is { Count:>0 },$"No seeded interior patch on {chart.Code}.");
            var pending=new HashSet<(string,Matrix4x4)>(patch!);
            foreach (var (key,m) in floor.Plants!)
            {
                int x=RidgeLayout.OriginX+Mathf.RoundToInt(m.m03*1000);
                int y=chart.MainY-Mathf.RoundToInt(m.m23*1000);
                int sink=chart.Grade(x,y)-Mathf.RoundToInt(m.m13*1000);
                Check(m.determinant>0,$"Degenerate planting {key} on {chart.Code}.");
                pending.Remove((key,m));
                if (key is "RootCluster" or "FallenTrunk")
                {
                    Check(DeadwoodSeated(chart,m,native(key)),$"A {key} missed its highland bed at {x},{y}.");
                    if (key=="RootCluster")
                    {
                        plates++;
                        // A loose fragment is not evidence of an attached
                        // buttress. Require a surveyed living socket and a
                        // fall greater than the bed's full seating tolerance.
                        if (!rootedSlope && chart.HighlandRoot(x,y) &&
                            Mathf.Abs(m.m11)*native(key).boxes[0].size.y>.235f)
                        {
                            var rolled=m*Matrix4x4.Scale(new Vector3(-1,1,-1));
                            Check(rolled.determinant>0 && !DeadwoodSeated(chart,rolled,native(key)),
                                "A rolled root plate exposed its planted face.");
                            rootedSlope=true;
                        }
                    }
                    else sleepers++;
                    continue;
                }
                if(key.EndsWith("Wood",StringComparison.Ordinal) || key is "Fir" or "FirWide" or "LarchWide")
                {
                    Check(sink is >=65 and <=549 && !chart.RiverWet(x,y),
                        $"A highland root missed its slope at {x},{y}.");
                    highland.Remove((x,y));
                }
                int bank=x<RidgeLayout.OriginX ? 0 : 1;
                if(key=="BeachcombOre")
                {
                    // Test the physical bed under the chip centre. The
                    // visible root can move sideways on an inclined patch.
                    var up=((Vector3)m.GetColumn(1)).normalized;
                    var bed=(Vector3)m.GetColumn(3)+up*(.387f*m.GetColumn(1).magnitude+.02244f);
                    int bx=RidgeLayout.OriginX+Mathf.RoundToInt(1000*bed.x);
                    int by=chart.MainY-Mathf.RoundToInt(1000*bed.z);
                    bool Planted(Vector3 p)=>Mathf.Abs(1000*p.y-chart.Grade(bx,by))<1;
                    Check(Planted(bed) && !Planted(bed+Vector3.up) && !chart.RiverWet(bx,by),
                        "A meadow chip missed its bed or entered open water.");
                    gravel++;
                    continue;
                }
                // Highland trees and their associated fringe occupy the
                // same batch. Their footings have separate coverage below.
                if(key is not ("NurseryGreen" or "StrandSedge" or "NurseryBloom") || sink==35) continue;
                Check(sink==44 && !chart.RiverWet(x,y) && chart.Grade(x,y)>RidgeCoast.Water+44,
                    $"Submerged or detached meadow plant {key} at {x},{y}.");
                var (bounds,factor)=native(key);
                var pose=RidgePlanting.PlantPose(m,factor);
                foreach (var b in bounds)
                for (int j=0;j<8;j++)
                {
                    var p=pose.MultiplyVector(b.center+Vector3.Scale(b.extents,
                        new Vector3((j&1)==0 ? -1:1,(j&2)==0 ? -1:1,(j&4)==0 ? -1:1)));
                    Check(p.y<=ceiling+.001f,$"Meadow {key} overtopped a patrol at {x},{y}.");
                }
                counts[bank]++;
                if(key=="NurseryBloom") flowers++;
                if(key=="NurseryGreen") ferns[bank]++;
                if(key=="StrandSedge") sedges[bank]++;
                extras.AddStand(key,m);
            }
            for(int bank=0;bank<RidgeMap.Banks;bank++)
                Check(slopes[bank]>0 && sedges[bank]>0 && ferns[bank]>0,"Missing highland or mixed sward on bank "+bank);
            Check(highland.Count==0 && pending.Count==0,$"Missing {highland.Count} highland roots or {pending.Count} seeded plants.");
            Check(plates>0 && sleepers>0,"Missing exposed roots or highland deadwood on "+chart.Code);
            Check(rootedSlope,"No root plate followed a highland stem down a dry bank on "+chart.Code);
            Check(flowers>0 && gravel>0,"No flowering margin or settled meadow chips on "+chart.Code);
            Debug.Log($"Field mantle {chart.Code} plates={plates} sleepers={sleepers} west={counts[0]} east={counts[1]} gravel={gravel} wetChecks={rejectedWet} "+
                $"sedges={sedges[0]}/{sedges[1]} ferns={ferns[0]}/{ferns[1]} blooms={flowers}.");
        }

        // Probe rotated, opposite working wings, the untouched ground
        // beyond them and a sheltered wood without a service clearing.
#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void FirstAssemblyWingsAndWoodlandLayersFollowTheirSockets()
        {
            var map=RidgeMap.Reference;
            Check(map.Homelands.Length>=RidgeCapacity.PairedSeats,"Missing assembly controls.");
            foreach(int pad in map.Homelands)
            foreach(int heading in new[]{0,411,900})
            {
                var home=map.Pad(pad);
                var site=new RidgeSite(1,0,Hull.Base,home.X,home.Y,heading,map.Scale);
                var plate=new RidgePlanting.TreePlate(map,site);
                Vector3 Point((int X,int Y) p)
                {
                    var result=RidgeField.World(p.X,p.Y,map.Station);
                    result.y=.001f*map.Grade(site.X,site.Y);
                    return result;
                }
                foreach(int i in new[]{0,1,4,5,8,9})
                {
                    var foot=Point(site.Muster(i));
                    var fit=plate.MusterFit(foot,new Bounds(foot,Vector3.one*4));
                    Check(plate.WorkFace(foot) && fit.x>0 && fit.x<1 && fit.x==fit.y,
                        $"Assembly {pad}/{heading}/{i} missed the paired stem or crown.");
                }
                int margin=Mathf.CeilToInt(2*RidgeFootingCuts.ApronReach(site)*1000);
                var far=Point(site.ToWorld(site.LocalHalfX+margin,0));
                Check(!plate.WorkFace(far) && plate.MusterFit(far,new Bounds(far,Vector3.one*4))==Vector2.one,
                    "A decorative flank crossing spread onto undisturbed soil.");
            }
            var old=RidgeGrove.ShelterTier(true,true,1,.65f,.25f,.75f,.24f,.64f);
            var fringe=RidgeGrove.ShelterTier(true,false,.55f,.20f,.80f,.25f,.60f,.75f);
            var covered=RidgeGrove.ShelterTier(true,false,.55f,1,0,1,.10f,.75f);
            var single=RidgeGrove.ShelterTier(false,true,1,.65f,.25f,.75f,.24f,.64f);
            Check(old.Leader>0 && old.Under==0 && old.Window==0 && fringe.Leader==0 && fringe.Under>0 &&
                fringe.Window>covered.Window && covered.Window==0 && covered.Under>0 &&
                single.Leader==0 && single.Under==0 && single.Window==0,
                "The shelter rule consumed a solitary tree or opened the shaded interior like a sunny fringe.");
        }

        // Hold the private ore draw fixed for both the planting and order
        // checks. Compare actual assigned homes, since an infeasible request
        // can be reassigned by the authoritative joint deployment search.
        internal static (Duel Game,Duel Other,RidgeMap Host) MatchedOpenings()
        {
            // Reuse just the private survey from the archived, pre-order
            // reference setup. Its validated proposals put the pickup beyond
            // the delivery line. A live draw can instead require a side trip.
            var path=System.IO.Path.Combine(Application.dataPath,"..","Tests","Fixtures",
                "Situations","roster-combat-withdrawal-control","original.rcm");
            var origin=RecordedMatch.Decode(System.IO.File.ReadAllBytes(path));
            Check(!origin.Staged && origin.StartTick==0 && origin.EndTick==0 && origin.InputCount==0,
                "The disclosure control must be a synthetic opening before orders.");
            var host=origin.Fork(0,0).Deployment?.Map ??
                throw new InvalidOperationException("The opening has no recorded deployment.");
            Check(host.SameSurvey(RidgeMap.Reference),"The disclosure survey changed.");
            Duel Open(int draw)
            {
                var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,solo:true,survey:host,deployments:draw);
                for(int seat=0;seat<game.SeatCount;seat++)
                    Check(game.Apply(seat,new Directive(Maneuver.Commit,1)),"Ground disclosure opening rejected.");
                game.Step();
                return game;
            }
            var first=Open(0);
            int observer=first.View(0).HomePad,rival=first.View(1).HomePad;
            for(int draw=1;draw<host.PairedDrawCount;draw++)
            {
                var pair=host.PairedHomes(draw);
                if(pair.First!=observer || pair.Second==rival) continue;
                var other=Open(draw);
                if(other.View(0).HomePad==observer && other.View(1).HomePad!=rival)
                    return (first,other,host);
            }
            throw new InvalidOperationException("Need two legal Solo openings with the same observer and different rivals.");
        }

        // A gap, a roadside mark and a pickup exclusion can each disclose
        // the same unseen resource. Use two normal Solo openings and retain
        // the first publication across a change of sight at the same tick.
#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void PlantingFollowsDisclosedDeposits()
        {
            var (game,other,_)=MatchedOpenings();
            var held=game.View(0);
            var twin=other.View(0);
            var east=game.View(1);
            var hidden=held.Layout;
            int rival=RidgeLayout.HomeNode(east.HomePad);
            int second=RidgeLayout.HomeNode(other.View(1).HomePad);
            Check(rival!=second && hidden.SameSurvey(twin.Layout) && held.HomePad==twin.HomePad &&
                hidden.ProspectArea(rival)==twin.Layout.ProspectArea(rival),
                "Need separate rival choices under the same public terrain.");
            var before=ValleyTerrain.LoadingBounds(hidden);
            var beds=ValleyTerrain.SeamBeds(hidden).ToArray();
            Check(beds.All(p=>p.Home is not RidgeSite site ||
                hidden.TrySite(RidgeLayout.HomeNode(site.Id),out _)),"Undisclosed starter grew a planted rim.");

            DuelView Fog(int value)
            {
                Check(game.Apply(0,new Directive(Maneuver.Tune,RidgeConfig.IndexOf("fog"),value,game.ConfigRevision)),
                    "Solo fog control rejected.");
                return game.View(0);
            }
            var seen=Fog(0);
            var dated=Fog(1);
            var known=seen.Layout;
            var ground=known.DepositGround();
            Check(held.Tick==seen.Tick && seen.Tick==dated.Tick &&
                !ValleyScene.RiverChanged(hidden,known) && ValleyScene.NeedsShelf(hidden,known,false,true) &&
                ValleyScene.NeedsShelf(known,hidden,false,true) && ValleyScene.NeedsShelf(hidden,east.Layout,false,true) &&
                !ValleyScene.NeedsShelf(ground,known,false,true) && !ValleyScene.NeedsShelf(ground,dated.Layout,false,true),
                "A disclosure skipped its bind or a date-only change rebuilt the shelf.");
            // The same public bank can survive either disclosure direction.
            // Its disclosed planting, the editable cutter and the placement
            // mode must never be inferred from the river identity alone.
            Check(ValleyScene.KeepTerrain(hidden,known,true,true) &&
                ValleyScene.KeepTerrain(ground,hidden,true,true) &&
                ValleyScene.KeepTerrain(hidden,east.Layout,true,true) &&
                !ValleyScene.KeepTerrain(null,known,true,true) &&
                !ValleyScene.KeepTerrain(hidden,known,false,true) &&
                !ValleyScene.KeepTerrain(hidden,known,true,false) &&
                !ValleyScene.KeepTerrain(hidden,known.Survey,true,true) &&
                !ValleyScene.KeepTerrain(ground,dated.Layout,true,true),
                "Public shelf retention skipped a real reset or discarded stable geography on disclosure.");
            var limits=ValleyTerrain.LoadingBounds(ground);
            const int skirt=ValleyTerrain.GroveApron;
            foreach(int id in new[]{rival,second})
            {
                Check(!hidden.TrySite(id,out _) && !twin.Layout.TrySite(id,out _) &&
                    known.TrySite(id,out _) && dated.Layout.TrySite(id,out _),
                    "Need hidden, measured and remembered faces.");
                var start=known.PickupAt(id,RidgeLayout.SlotCount/2);
                Check(before[id].width==0 && ValleyTerrain.OpenSeam(hidden,start.X,start.Y,skirt,before) &&
                    ValleyTerrain.OpenSeam(twin.Layout,start.X,start.Y,skirt) &&
                    !ValleyTerrain.OpenSeam(known,start.X,start.Y,skirt,limits) &&
                    !ValleyTerrain.OpenSeam(dated.Layout,start.X,start.Y,skirt),
                    "Pickup clearance exposed an unknown face or lost a measured one.");
                bool rejected=false;
                try { ValleyTerrain.OpenSeam(known,start.X,start.Y,skirt,before); }
                catch(InvalidOperationException){ rejected=true; }
                Check(rejected,"Stale empty bounds skipped a newly learned loading face.");
            }
            var hq=new RidgeSite(RidgeHomestead.FoundingHQ(seen,1)!);
            var pickup=ground.PickupAt(rival,RidgeLayout.SlotCount/2);
            int side=Math.Sign(ground.Site(rival).Y-hq.Y);
            var drop=hq.Delivery(RidgeLayout.SlotCount/2,side<0);
            Check(hq.Heading==0 && (hq.X,hq.Y)==ground.Pad(east.HomePad) &&
                (pickup.Y-drop.Y)*side>0,"The disclosed control needs an outward service lane.");
            var visible=new RidgePlanting.TreePlate(ground,hq).Bay;
            Check(visible.Run>0 && visible.Source==rival,"Missing disclosed headquarters lane.");
            Check(new RidgePlanting.TreePlate(hidden.DepositGround(),hq).Bay.Run==0,
                "A retained planting reader acquired a future road.");
            Check(ValleyTerrain.SeamBeds(hidden).SequenceEqual(beds),
                "A retained planting reader lost its original understory.");
            var turned=new RidgeSite(hq.Id,hq.Seat,hq.Kind,hq.X,hq.Y,900,hq.Scale);
            Check(new RidgePlanting.TreePlate(ground,turned).Bay.Run==0,
                "Disclosed ore created a straight road on a turned headquarters.");
            CheckParcelDisclosure(hidden,twin.Layout,known,dated.Layout,rival);
        }

        // Inspect the actual CPU texture in a short strip through the
        // opponent's home seam. Paint into the same slots on each change.
        private static void CheckParcelDisclosure(RidgeMap hidden,RidgeMap twin,RidgeMap seen,RidgeMap dated,int id)
        {
            const int step=ValleyTerrain.ParcelStep, rows=16;
            var site=seen.Site(id);
            int dx=site.X-RidgeLayout.OriginX;
            int width=2*((Math.Abs(dx)+step-1)/step+rows);
            int south=rows/2+(site.Y-seen.MainY)/step;
            int column=width/2+Mathf.FloorToInt((float)dx/step);
            var stone=new Material(Resources.Load<Shader>("Valley/ValleySurface"));
            var owned=new List<UnityEngine.Object>();
            Texture2D? parcels=null,soil=null;
            Color32 Read(RidgeMap map)
            {
                ValleyTerrain.BindParcels(map.DepositGround(),width,rows,south,stone,ref parcels,ref soil,owned);
                return parcels!.GetPixelData<Color32>(0)[width*(rows/2)+column];
            }
            try
            {
                var before=Read(hidden);
                var other=Read(twin);
                var after=Read(seen);
                Check(before.Equals(other) && after.b>before.b && Read(dated).Equals(after) &&
                    Read(hidden).Equals(before),"A hidden, remembered or retired seam left the wrong field trace.");
            }
            finally
            {
                foreach(var item in owned) UnityEngine.Object.DestroyImmediate(item);
                UnityEngine.Object.DestroyImmediate(stone);
            }
        }

        private static RidgeMap WoodlandSurvey()=>RidgeMap.Generate(68231).WithSites(Array.Empty<RidgeSite>());

        private static Plane[] SurveyBox(RidgeMap map)
        {
            float side=Math.Max(map.Margin,Math.Max(Math.Abs(map.Top),map.Bottom))*.002f;
            return GeometryUtility.CalculateFrustumPlanes(Matrix4x4.Ortho(-side,side,-side,side,-side,side));
        }

        private static ValleyMesh ShoreGrowth(RidgeMap map,Func<string,Matrix4x4,bool> include)
        {
            var fringe=new ValleyMesh();
            ValleyTerrain.Riparian(map,map.Coast,fringe);
            var selected=new ValleyMesh();
            foreach(var (key,pose) in fringe.Plants!)
                if(include(key,pose)) selected.AddStand(key,pose);
            Check(selected.Plants is { Count:>0 },"Empty windward understory on "+map.Code);
            return selected;
        }

        // The bearing is intentional. A pier can fit the opposite bank
        // without licensing a higher shelf at the original position.
#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void NorthDockClearsOnlyObservedShoulders()
        {
            var map=WoodlandSurvey();
            var berth=ValleyMeshDataTests.Berth(map,null,0);
            var surface=new Material(Resources.Load<Shader>("Valley/ValleySurface"));
            try
            {
                foreach(var species in new[]{"NurseryGreen","FieldBarley","BeachcombOre"})
                    CheckLoadingEdge(map,berth,surface,species,false);
            }
            finally { UnityEngine.Object.DestroyImmediate(surface); }
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void SurveyedDockRestoresObservedWoodlandCover()
        {
            var map=WoodlandSurvey();
            var berth=ValleyMeshDataTests.Berth(map,0,null,p=>
                RidgeFootingCuts.TryService(map,p,out float run,out float bend) &&
                bend==0 && run>=2*RidgeSettlements.DriveReach);
            var (blockedMap,blocked)=ValleyMeshDataTests.BlockedService();
            void CheckLane(RidgeMap chart,ShoreSite site,bool clear)
            {
                var point=site.At(-site.Pier.DryLength-(int)(RidgeSettlements.DriveReach*1000));
                var root=RidgeField.World(point.X,point.Y,chart.Station);
                var lane=new RidgePlanting.ServiceLane(chart,site);
                Check(lane.Contains(new Vector2(root.x,root.z),0)==clear,
                    "A blocked service lane cleared plants or an open lane kept them.");
            }
            CheckLane(map,berth,true);
            CheckLane(blockedMap,blocked,false);
            var surface=new Material(Resources.Load<Shader>("Valley/ValleySurface"));
            try
            {
                var opening=ShoreGrowth(map,(key,_)=>key is "NurseryGreen" or "NurseryBloom" or "FieldBarley" or "StrandSedge");
                RelayCover(map,berth,opening,surface,SurveyBox(map));
            }
            finally { UnityEngine.Object.DestroyImmediate(surface); }
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void CurvedDockKeepsTheStraightVerge()
        {
            // The legal survey fixture has an actual facing grove close
            // enough for a turned loading lane.
            var (map,berth)=ValleyMeshDataTests.CurvedService();
            var surface=new Material(Resources.Load<Shader>("Valley/ValleySurface"));
            try
            {
                foreach(var species in new[]{"NurseryGreen","FieldBarley","BeachcombOre"})
                    CheckLoadingEdge(map,berth,surface,species,true);
            }
            finally { UnityEngine.Object.DestroyImmediate(surface); }
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void SurveyWoodlotsKeepTheirGroundAndCover()
        {
            FreshForestsFollowTheirOwnGround();
            // The low population may move a whole clump onto a dry or
            // shaded shoulder. It must not pile up on a homogeneous field,
            // exposed stone or worked tread. Keep these Habitat channels
            // paired with FieldPlan.Soil if its encoding changes.
            var shoulder=new Color(.44f,.23f,.28f,.57f);
            var spur=new Color(.19f,.10f,.85f,.13f);
            var rut=new Color(.57f,.31f,.17f,.24f);
            Check(ValleyTerrain.MarginBed(spur,shoulder,1) &&
                ValleyTerrain.MarginBed(shoulder,shoulder,.5f) &&
                !ValleyTerrain.MarginBed(shoulder,shoulder,1) &&
                !ValleyTerrain.MarginBed(shoulder,spur,.5f) &&
                !ValleyTerrain.MarginBed(shoulder,rut,.5f),
                "An upland runner ignored its soil or the edge of the wood.");
            var map=WoodlandSurvey();
            var root=new GameObject("Woodlot inspection");
            var surface=new Material(Resources.Load<Shader>("Valley/ValleySurface"));
            try
            {
                // Use neutral LOD bias and an open box
                // to count the full lot, including offscreen trees. This is a
                // submission check, not a player timing or occlusion claim.
                float side=Math.Max(map.Margin,Math.Max(Math.Abs(map.Top),map.Bottom))*.002f;
                var box=SurveyBox(map);
                var library=new Dictionary<string,(Bounds[] boxes,Vector3 factor)>();
                (Bounds[] boxes,Vector3 factor) Native(string name)
                {
                    if (library.TryGetValue(name,out var cached)) return cached;
                    var model=RidgeKit.RequirePrefab(name);
                    var lods=model.GetComponent<LODGroup>().GetLODs();
                    var bounds=Array.ConvertAll(lods,l=>l.renderers[0].GetComponent<MeshFilter>().sharedMesh.bounds);
                    return library[name]=(bounds,RidgePlanting.PlantFactor(name,model.transform.localScale,map.Scale));
                }
                // Low meadow sprays previously overtopped the smaller patrol.
                // Check native bounds independently of the production envelope
                // and retain a sheltered peak, slender fringe and small shoots.
                float stock=Math.Min(RidgeScale.For(Side.Custodians,Hull.Patrol).HeightM,
                    RidgeScale.For(Side.FarShore,Hull.Patrol).HeightM);
                float Height(string key,float scale)
                {
                    var (boxes,factor)=Native(key);
                    float top=0;
                    foreach (var b in boxes) top=Math.Max(top,b.max.y);
                    return top*factor.y*scale;
                }
                foreach (string key in new[] { "FieldBarley","NurseryBloom","NurseryGreen","StrandSedge" })
                {
                    var tall=new Vector3(1.8f,key=="FieldBarley" ? 1.06f : 2f,1.5f);
                    var rim=ValleyTerrain.MeadowCrown(key,tall,0);
                    var peak=ValleyTerrain.MeadowCrown(key,tall,1);
                    var small=tall*.08f;
                    Check(Height(key,tall.y)>stock && Height(key,peak.y)<stock &&
                        Height(key,peak.y)>stock*.5f && rim.y<peak.y && 0<rim.y &&
                        rim.x<peak.x && peak.x<tall.x && rim.z<peak.z && peak.z<tall.z &&
                        ValleyTerrain.MeadowCrown(key,small,0)==small,
                        $"Lost open-ground height or taper control for {key}.");
                }
                CheckRootOccupancy(map,surface,root.transform,box);
                CheckCrownWall(map,surface,root.transform);
                CheckNurseTrees(map,surface,root.transform,box);
                CheckKnownRoots(map,surface,root.transform,box);
                var rootBeds=ShoreGrowth(map,(key,pose)=>key=="NurseryGreen" && Mathf.Abs(pose.m03)>5);
                var bough=(Vector3)rootBeds.Plants![0].Item2.GetColumn(3);
                // These low fans are neither cuttable trees nor detachable
                // cover. Check both ends of the LOD chain with the actual
                // posed beds, then clear and restore the occupied patch.
                var beds=new RidgePlanting(surface,8);
                beds.Add(rootBeds,root.transform);
                Check(!beds.TryTrunk(bough,true,out _,out _),"Understory became a trunk.");
                CheckDistantRootBounds(surface,root.transform);
                int allRoots=rootBeds.Plants!.Count;
                // The current watershed can put two beds kilometres apart.
                // A fixed projection of 100 no longer puts every slope,
                // scale and bank inside the first tier. Use the authored
                // reference point and independent kit profile for that view.
                const string fan="NurseryGreen";
                var prefab=RidgeKit.RequirePrefab(fan);
                var group=prefab.GetComponent<LODGroup>();
                var tiers=group.GetLODs();
                var detail=RidgeLod.For(fan);
                Check(!detail.Pixels && detail.Count==3 && detail.Count==tiers.Length &&
                    detail.thresholds[0]>detail.thresholds[1] && detail.thresholds[1]>0 &&
                    detail.thresholds[2]==0 && group.size>0,"Root-bed near, middle or far profile is missing.");
                var models=new Mesh[tiers.Length];
                for(int i=0;i<tiers.Length;i++)
                {
                    models[i]=MeshAt(fan,i);
                    Check(models[i]!=null && Array.IndexOf(models,models[i])==i &&
                        Mathf.Approximately(tiers[i].screenRelativeTransitionHeight,detail.thresholds[i]),
                        $"Root-bed mesh or transition differs from the kit profile at {i}.");
                }

                const float originalView=100;
                float nearest=float.PositiveInfinity,farthest=0;
                var remaining=new Dictionary<Matrix4x4,(int Copies,int Tier)>();
                foreach(var (_,m) in rootBeds.Plants!)
                {
                    var pose=m*Matrix4x4.Scale(prefab.transform.localScale);
                    float range=HerbRange(group,pose,bough);
                    nearest=Mathf.Min(nearest,range);
                    farthest=Mathf.Max(farthest,range);
                    remaining.TryGetValue(pose,out var before);
                    remaining[pose]=(before.Copies+1,detail.Select(originalView/range));
                }
                // Keep a clear margin from transitions. Every actual root
                // must cast close up, even offscreen. No far caster may
                // survive outside the frustum or under a cleared patch.
                float close=2*detail.thresholds[0]*farthest;
                float distant=.5f*detail.thresholds[1]*nearest;
                void BedDraw(float scale,Plane[] planes,int? lod,int expected)
                {
                    int drawn=0;
                    beds.Inspect(bough,scale,planes,(settings,mesh,poses,start,count)=>{
                        int tier=Array.IndexOf(models,mesh);
                        var shadow=tier==0 ? ShadowCastingMode.On : ShadowCastingMode.Off;
                        if(tier<0 || lod.HasValue && tier!=lod.Value || settings.shadowCastingMode!=shadow)
                            throw new InvalidOperationException($"Root bed at {scale}: got {mesh.name} tier {tier} " +
                                $"with {settings.shadowCastingMode}, expected {lod?.ToString()??"projected"} and {shadow}.");
                        for (int k=start;k<start+count;k++)
                        {
                            if(!lod.HasValue)
                            {
                                var pose=poses[k];
                                Check(remaining.TryGetValue(pose,out var wanted),
                                    "Unexpected root-bed placement or duplicate draw.");
                                if(tier!=wanted.Tier)
                                    throw new InvalidOperationException($"Root bed at {pose.GetColumn(3)} drew tier " +
                                        $"{tier} instead of projected {wanted.Tier}.");
                                if(wanted.Copies==1) remaining.Remove(pose);
                                else remaining[pose]=(wanted.Copies-1,wanted.Tier);
                            }
                            for (int corner=0;corner<8;corner++)
                            {
                                var b=mesh.bounds;
                                var p=poses[k].MultiplyPoint3x4(new Vector3((corner&1)==0 ? b.min.x : b.max.x,
                                    (corner&2)==0 ? b.min.y : b.max.y,(corner&4)==0 ? b.min.z : b.max.z));
                                var wind=Vector3.one*RidgePlanting.WindMargin;
                                if(!settings.worldBounds.Contains(p-wind) || !settings.worldBounds.Contains(p+wind))
                                    throw new InvalidOperationException($"Wind margin at {mesh.name}/{corner} " +
                                        $"{p.ToString("F6")} outside {settings.worldBounds.min.ToString("F6")} " +
                                        $"to {settings.worldBounds.max.ToString("F6")} at projection {scale}.");
                            }
                        }
                        drawn+=count;
                    });
                    Check(drawn==expected,$"Root bed submitted {drawn}, expected {expected}.");
                }
                BedDraw(originalView,box,null,allRoots);
                Check(remaining.Count==0,"Lost an authored root from the mixed-distance view.");
                BedDraw(close,box,0,allRoots);
                BedDraw(close,Box(-1,1),0,allRoots);
                BedDraw(distant,Box(-1,1),2,0);
                beds.Damage(1);
                BedDraw(distant,box,2,allRoots);
                beds.ClearGround(new List<Rect>{Rect.MinMaxRect(-side,-side,side,side)},true);
                BedDraw(distant,box,2,0);
                beds.ClearOccupied();
                BedDraw(close,box,0,allRoots);
                void CheckOccupied(ValleyMesh plants,bool all)
                {
                    var cover=new RidgePlanting(surface,8);
                    cover.Add(plants,root.transform);
                    Check(!cover.TryTrunk(Vector3.zero,true,out _,out _),"Regrowth became a cutting socket.");
                    int Submitted()
                    {
                        int n=0;
                        cover.Inspect(Vector3.zero,100,box,(_,_,_,_,count)=>n+=count);
                        return n;
                    }
                    int count=plants.Plants!.Count;
                    Check(Submitted()==count,"Lost understory submissions.");
                    cover.ClearGround(new List<Rect>{Rect.MinMaxRect(-side,-side,side,side)},all);
                    Check(Submitted()==0,"Occupied ground retained understory.");
                    cover.ClearOccupied();
                    Check(Submitted()==count,"Understory failed to return.");
                }
                // Both widths and both banks use the same current production
                // construction. Survey-only regeneration must preserve roots.
                foreach (var (seed,compact) in new[]{(68231,false),(615,true)})
                {
                    Check(RidgeMap.TryRollBoard(seed,compact,RidgeConfig.Standard.CoverCount,null,out var fresh)
                        && fresh.Tributaries.Length>0,
                        "Fresh boards lost tidal woodland coverage.");
                    var estuary=fresh.WithSites(Array.Empty<RidgeSite>());
                    CheckFeederBed(estuary);
                    CheckTidalHillside(estuary);
                    CheckReturnReceivers(estuary);
                    CheckReturnGrowth(estuary);
                    CheckEstuaryWoods(estuary,surface,root.transform,Native);
                    var mantle=new ValleyMesh();
                    CheckEstuaryMantle(estuary,mantle,stock,Native);
                    CheckOccupied(mantle,false);
                    CheckOccupied(mantle,true);
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(surface);
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        // Three same-sector roots formerly moved the west end inward
        // 0.244 mm. The test probes the actual mesh support, independently
        // of the cached bounds, and repeats through a held view and a cut.
        private static void CheckDistantRootBounds(Material surface,Transform parent)
        {
            const string key="NurseryGreen";
            var plants=new RidgePlanting(surface,8,false);
            var tile=new ValleyMesh();
            foreach(float x in new[]{564.5f,1589.7f,1687.4f})
                tile.AddStand(key,Matrix4x4.Translate(new Vector3(x,0,2)));
            plants.Add(tile,parent);
            var box=Box(550,1700);
            var eye=new Vector3(565,3,2);
            var mesh=MeshAt(key,0);
            var wind=Vector3.one*RidgePlanting.WindMargin;
            var west=tile.Plants![0].Item2.MultiplyPoint3x4(mesh.bounds.min)-wind;
            var east=tile.Plants![2].Item2.MultiplyPoint3x4(mesh.bounds.max)+wind;
            var edge=Box(560,BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(west.x)+1));
            var clipped=new Bounds();
            clipped.SetMinMax(west+Vector3.right*.002f,east);
            Check(!clipped.Contains(west) && !GeometryUtility.TestPlanesAABB(edge,clipped),
                "Shortened wind bound passed the west-frustum control.");
            Bounds first=default;
            void Draw(bool cut,bool reused)
            {
                int batches=0;
                bool held=plants.Inspect(eye,100,box,(settings,drawn,poses,start,count)=>{
                    var b=settings.worldBounds;
                    if(++batches!=1 || mesh!=drawn || count!=(cut ? 2 : 3) || !b.Contains(east) ||
                        b.Contains(west)==cut || GeometryUtility.TestPlanesAABB(edge,b)==cut)
                        throw new InvalidOperationException($"Wind support {drawn.name} ×{count} cut={cut} " +
                            $"held={reused} west={b.Contains(west)} east={b.Contains(east)} " +
                            $"contact={GeometryUtility.TestPlanesAABB(edge,b)}.");
                    if(cut) return;
                    if(reused) Check(first.Equals(b),"Held reader changed a conservative bound.");
                    else first=b;
                });
                Check(held==reused && batches==1,"Root bound reuse ignored a clearing or restoration.");
            }
            Draw(false,false); // Cold capture.
            Draw(false,false); // First viewer selection.
            Draw(false,true);  // Held reader.
            plants.ClearGround(new List<Rect>{Rect.MinMaxRect(560,0,570,4)},true);
            Draw(true,false);
            plants.ClearOccupied();
            Draw(false,false);
            Draw(false,true);
        }

        private static Plane[] Box(float left,float right) => new[] {
            new Plane(Vector3.right,-left),new Plane(Vector3.left,right),
            new Plane(Vector3.up,3),new Plane(Vector3.down,24),
            new Plane(Vector3.forward,3),new Plane(Vector3.back,8)
        };

        private static Mesh MeshAt(string key,int index) => RidgeKit.RequirePrefab(key)
            .GetComponent<LODGroup>().GetLODs()[index].renderers[0].GetComponent<MeshFilter>().sharedMesh;

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void PlantSubmissionsRespectVisibilityMaterialsAndCapacity()
        {
            var root=new GameObject("Plant command boundaries");
            var lens=new GameObject("Plant test view").AddComponent<Camera>();
            lens.enabled=false;
            lens.transform.SetPositionAndRotation(new Vector3(0,20,-65),Quaternion.Euler(18,0,0));
            lens.fieldOfView=60;
            lens.aspect=1.6f;
            var leaves=new Material(Resources.Load<Shader>("Valley/ValleySurface"));
            var works=new Material(leaves);
            var other=new Material(leaves);
            leaves.SetFloat("_Surface",3);
            works.SetFloat("_Surface",2);
            try
            {
                RidgePlanting Plant(Material material,int n,int layer=8,bool shadows=false,float x=1)
                {
                    var tile=new ValleyMesh();
                    for(int i=0;i<n;i++)
                        tile.AddStand("NurseryGreen",Matrix4x4.TRS(
                            new Vector3(x,0,1+i*.001f),Quaternion.Euler(0,i,0),new Vector3(3,shadows?32:6,4)));
                    var field=new RidgePlanting(material,layer,shadows);
                    field.Add(tile,root.transform);
                    return field;
                }
                var calls=new RidgePlanting.Submissions(works,leaves,true);
                // Bind the CPU witness before admission. This test consumes
                // the grouped stream in Inspect, never a draw or probe.
                calls.InspectSubmission=calls.InspectPublic=(_,_,_,_,_)=>
                    throw new InvalidOperationException("Inspection unexpectedly drew a plant.");
                var commandSizes=new List<int>();
                var poses=new List<Matrix4x4>();
                var batches=new List<RenderParams>();
                void Run(params RidgePlanting[] fields)
                {
                    commandSizes.Clear();poses.Clear();batches.Clear();
                    calls.Begin(lens,false,false);
                    foreach(var field in fields) calls.Add(field);
                    calls.Inspect((settings,mesh,list,start,count)=>{
                        Check(count>0 && count<=RidgePlanting.Capacity,"An invalid command reached Unity.");
                        commandSizes.Add(count);batches.Add(settings);
                        for(int i=0;i<count;i++) poses.Add(list[start+i]);
                    });
                }
                int limit=RidgePlanting.Capacity;
                var large=Plant(leaves,limit-1);
                var next=Plant(leaves,1,x:2);
                var tail=Plant(leaves,1,x:3);
                Run(large,next,tail);
                Check(commandSizes.Count==2 && commandSizes[0]==limit && commandSizes[1]==1 &&
                    calls.Retained==limit+1,"Boundary row split or excess inspection storage.");
                var expected=poses.ToArray();
                Run(large,next,tail);
                Check(poses.Count==expected.Length,"First camera selection lost an authorized pose.");
                for(int i=0;i<poses.Count;i++)Check(poses[i].Equals(expected[i]),"Pose or ordering changed in aggregation.");
                Check(poses[limit-1].m03==2 && poses[limit].m03==3,"Last valid pose or first overflow was misplaced.");
                Check(batches[0].worldBounds.Contains(poses[limit-1].MultiplyPoint3x4(Vector3.zero)),
                    "Union excluded the final plant.");
                Run(large,next);
                Check(poses.Count==limit && commandSizes.Count==1,"A retired owner remained selectable.");
                Run(large,tail);
                Check(poses.Count==limit && poses[limit-1].m03==3,"A replacement owner reused stale poses.");
                var hardwood=Plant(works,1);
                var otherLayer=Plant(leaves,1,7);
                var extra=Plant(other,1);
                var caster=Plant(leaves,1,shadows:true);
                Run(next,hardwood,otherLayer,extra,Plant(other,1),caster,Plant(leaves,1,shadows:true));
                Check(commandSizes.Count==7 && commandSizes.TrueForAll(size=>size==1),"Material, layer, caster or custom owner was merged.");
                Check(batches[5].shadowCastingMode==ShadowCastingMode.On,"Caster control did not select a casting LOD.");
                Run(hardwood,Plant(works,1));
                Check(commandSizes.Count==1 && poses.Count==2 && batches[0].material==works,"Field works did not combine.");
                Run(Plant(leaves,1,x:500),Plant(leaves,1,x:501));
                Check(commandSizes.Count==0,"First-view offscreen noncasters reached the camera.");
                Run(large,next);
                next.ClearGround(new List<Rect>{new Rect(1.9f,.5f,.2f,1)},true);
                Run(large,next);
                Check(poses.Count==limit-1 && commandSizes.Count==1,"Covered location survived the cached submit list.");
                next.ClearGround(new List<Rect>(),true);
                Run(large,next);
                Check(poses.Count==limit && commandSizes.Count==1 && poses[limit-1].m03==2,"A cleared plant failed to return.");
                calls.Begin(lens,false,true);
                Check(!calls.Combining && calls.Retained==0,"Static probe sectors were combined.");
                Run(large,next);
                calls.Begin(lens,true,false);
                Check(!calls.Combining && calls.Retained==0,"Pressure did not release pose storage.");
                Run(large,next);
                Check(calls.Combining && poses.Count==limit,"Pressure recovery failed.");
                calls.Clear();
                Check(calls.Retained==0,"Field teardown retained joined rows.");
                var unsupported=new RidgePlanting.Submissions(works,leaves,false);
                unsupported.InspectSubmission=calls.InspectSubmission;
                unsupported.Begin(lens,false,false);
                Check(!unsupported.Combining,"Unsupported renderer enabled aggregation.");
                if(RidgePlanting.Submissions.CensusOnly)
                {
                    // Losing the sink must never let a Null observer dispatch.
                    unsupported.Add(next);
                    unsupported.InspectSubmission=null;
                    bool denied=false;
                    try { unsupported.Submit(); }
                    catch(InvalidOperationException e) when(e.Message=="Unbound viewer plant inspector.") { denied=true; }
                    Check(denied && !unsupported.ViewerComplete,"Lost observer became a drawable.");
                    unsupported.Clear();

                    unsupported.InspectPublic=unsupported.InspectSubmission=calls.InspectSubmission;
                    unsupported.Begin(lens,false,true);
                    unsupported.Add(Plant(leaves,1,0));
                    unsupported.InspectPublic=null;
                    denied=false;
                    try { unsupported.SubmitSurvey(RidgeField.SurveyMask,new[]{Vector3.up}); }
                    catch(InvalidOperationException e) when(e.Message=="Unbound public plant inspector.") { denied=true; }
                    Check(denied && unsupported.Deferred && !unsupported.SurveyStarted,
                        "Lost public observer acquired a static probe.");
                    unsupported.InspectSubmission=null;
                    unsupported.Clear();

                    // The unbound Null path can still count a public stand.
                    // It rejects direct admission, omits layer 8 and cannot
                    // publish a probe or restore an ordinary viewer.
                    denied=false;
                    try { unsupported.Begin(lens,false,false); }
                    catch(InvalidOperationException e) when(e.Message.Contains("fresh static survey")) { denied=true; }
                    Check(denied && unsupported.Deferred,"Unbound Null device opened a viewer.");
                    unsupported.BeginCensus(true);
                    unsupported.Add(Plant(leaves,1,0));
                    unsupported.Add(next);
                    bool counted=false;
                    try { unsupported.SubmitSurvey(RidgeField.SurveyMask,new[]{Vector3.up}); }
                    catch(RidgePlanting.Submissions.CensusRefused e)
                    {
                        counted=e.Count.Owners==1 && e.Count.Rows==1;
                    }
                    unsupported.RestoreAndSubmitViewer();
                    Check(counted && unsupported.CensusActive && unsupported.Deferred &&
                        !unsupported.SurveyStarted && !unsupported.ViewerComplete,
                        "Private census leaked a viewer, a hidden row or public capture.");
                }
                unsupported.Clear();
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(other);
                UnityEngine.Object.DestroyImmediate(works);
                UnityEngine.Object.DestroyImmediate(leaves);
                UnityEngine.Object.DestroyImmediate(lens.gameObject);
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void WideRiverRetainsGuardBandOnlyPlantsAcrossCameraCuts()
        {
            var root=new GameObject("River guard plants");
            var lens=new GameObject("River source lens").AddComponent<Camera>();
            lens.enabled=false;
            var surface=new Material(Resources.Load<Shader>("Valley/ValleySurface"));
            try
            {
                const string key="NurseryGreen";
                const float aspect=1.6f, bias=2;
                var eye=new Vector3(0,46.6555341f,-95.2627944f);
                lens.transform.SetPositionAndRotation(eye,Quaternion.Euler(30,0,0));
                lens.fieldOfView=39;
                lens.aspect=aspect;
                lens.nearClipPlane=.15f;
                lens.farClipPlane=4300;
                var direct=GeometryUtility.CalculateFrustumPlanes(lens);
                var mesh=MeshAt(key,2);
                var guard=new Vector3(63.8749304f,0,.029000506f);
                var area=new Bounds(guard+mesh.bounds.center,mesh.bounds.size+Vector3.one*(2*RidgePlanting.WindMargin));
                var reflected=area;
                reflected.center=new Vector3(area.center.x,2*ValleyFall.Water-area.center.y,area.center.z);
                Check(!GeometryUtility.TestPlanesAABB(direct,area) &&
                    !GeometryUtility.TestPlanesAABB(direct,reflected),"Fixture entered the narrow view.");
                // The actual mirrored centre is inside ValleyRiver's full-weight
                // UV region even though the narrow view misses the entire box.
                var camera=lens.worldToCameraMatrix.MultiplyPoint3x4(reflected.center);
                float ndc=camera.x/(-camera.z*aspect*Mathf.Tan(.5f*Mathf.Deg2Rad*
                    RiverMirror.WideFieldOfView(lens.fieldOfView)));
                Check(Mathf.Abs(ndc-.93853f)<.0001f && .5f*(1-ndc)>.028f,"Fixture lost the guard band.");

                var tile=new ValleyMesh();
                // The first run is fully in the wide mirror. The mixed tail
                // must use the individual wind-expanded boxes.
                for (int i=0;i<32;i++)
                    tile.AddStand(key,Matrix4x4.Translate(guard+Vector3.right*(.5f+.01f*i)));
                tile.AddStand(key,Matrix4x4.Translate(guard));
                tile.AddStand(key,Matrix4x4.Translate(guard+Vector3.right*12));
                var field=new RidgePlanting(surface,8);
                field.Add(tile,root.transform);
                var shadows=new RidgePlanting.ShadowEnvelope();
                void Verify(int expected,bool held)
                {
                    // Recompute membership independently. The mirror alone
                    // widens, even when the source projection is held fixed.
                    var narrow=GeometryUtility.CalculateFrustumPlanes(lens);
                    var wide=lens.projectionMatrix;
                    wide.m11=1f/(1.09f*Mathf.Tan(.5f*Mathf.Deg2Rad*lens.fieldOfView));
                    wide.m00=wide.m11/lens.aspect;
                    var mirror=GeometryUtility.CalculateFrustumPlanes(wide*lens.worldToCameraMatrix);
                    int countMirror=0;
                    foreach(var (_,pose) in tile.Plants!)
                    {
                        var box=new Bounds(pose.MultiplyPoint3x4(mesh.bounds.center),area.size);
                        Check(!GeometryUtility.TestPlanesAABB(narrow,box),"Guard plant entered the direct lens.");
                        var center=box.center;
                        center.y=2*ValleyFall.Water-center.y;
                        box.center=center;
                        if(GeometryUtility.TestPlanesAABB(mirror,box)) countMirror++;
                    }
                    Check(countMirror==expected,"Mirror-only witness lost the intended guard cells.");
                    // A live receiver proof must be refreshed even when the
                    // camera holds still. Only the static case can reuse it.
                    shadows.Capture(lens);
                    int total=0;
                    bool hit=field.Inspect(lens,bias,(settings,submitted,poses,start,count)=>{
                        Check(submitted==mesh && settings.shadowCastingMode==ShadowCastingMode.Off,
                            "Guard-band fixture must use the distant noncaster.");
                        for (int i=0;i<count;i++)
                            Check(poses[start+i].Equals(tile.Plants![total++].Item2),"Wrong river plant survived.");
                    });
                    Check(total==expected && hit==(held && !shadows.Active),
                        $"Wrong guard view. Expected {expected}, saw {total}, reused {hit}, held {held}, dynamic {shadows.Active}.");
                }
                Verify(33,false); // Both real frusta apply on the first viewer frame.
                Verify(33,false);
                Check(field.SpanSites==32 && field.IndividualSites==2,"Guard run or partial tail misclassified.");
                Verify(33,true);
                lens.transform.position=eye+Vector3.left*18;
                Verify(0,false);
                Verify(0,true);
                lens.transform.position=eye;
                Verify(33,false);
                // Hold the direct projection fixed while only the mirror
                // envelope narrows. Its planes must participate in the key.
                var projection=lens.projectionMatrix;
                lens.aspect=1.35f;
                lens.projectionMatrix=projection;
                Verify(0,false);
                lens.aspect=aspect;
                lens.ResetProjectionMatrix();
                Verify(33,false);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(surface);
                UnityEngine.Object.DestroyImmediate(lens.gameObject);
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void MovingViewsRetainOnlyProvenSpans()
        {
            var root=new GameObject("Plant pan");
            var surface=new Material(Resources.Load<Shader>("Valley/ValleySurface"));
            try
            {
                const string key="NurseryGreen";
                var group=RidgeKit.RequirePrefab(key).GetComponent<LODGroup>();
                var levels=group.GetLODs();
                var field=new RidgePlanting(surface,8);
                field.TrackDecisions(true);
                var tile=new ValleyMesh();
                foreach (int x in new[]{10,28,75,92,110})
                for (int i=0;i<32;i++)
                    tile.AddStand(key,Matrix4x4.Translate(new Vector3(x+i*.05f,x==110?2*ValleyFall.Water:0,2)));
                field.Add(tile,root.transform);

                // Independent scalar oracle for translated mesh corners.
                // Preserve exact ordered prefixes, rounding out to the
                // smallest half-span containing both endpoints.
                static Bounds Tight(Vector3 low,Vector3 high)
                {
                    var b=new Bounds();
                    b.SetMinMax(low,high);
                    var radii=b.extents;
                    for(int axis=0;axis<3;axis++)
                    {
                        float c=b.center[axis];
                        float r=(float)Math.Max((double)c-low[axis],(double)high[axis]-c);
                        while(c-r>low[axis] || c+r<high[axis])
                            r=BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(r)+1);
                        radii[axis]=r;
                    }
                    b.extents=radii;
                    return b;
                }
                var clearings=new List<Rect>();
                List<int>? previous=null;
                void Compare(float x,float scale,Plane[] planes,Cause cause,int? changes=null,float foliage=1)
                {
                    var eye=new Vector3(x,0,2);
                    var decisions=new List<int>();
                    var expected=new List<Matrix4x4>[levels.Length];
                    var boxes=new Bounds[levels.Length];
                    for (int i=0;i<expected.Length;i++) expected[i]=new List<Matrix4x4>();
                    foreach (var (_,m) in tile.Plants!)
                    {
                        decisions.Add(-1);
                        if (clearings.Count>0 && clearings[0].Contains(new Vector2(m.m03,m.m23))) continue;
                        float projected=group.size*scale;
                        float distance=(eye-m.MultiplyPoint3x4(group.localReferencePoint)).sqrMagnitude;
                        for (int i=0;i<levels.Length;i++)
                        {
                            float t=levels[i].screenRelativeTransitionHeight;
                            if (projected*projected<t*t*distance) continue;
                            var b=levels[i].renderers[0].GetComponent<MeshFilter>().sharedMesh.bounds;
                            var wind=Vector3.one*RidgePlanting.WindMargin;
                            b=Tight(m.MultiplyPoint3x4(b.min)-wind,m.MultiplyPoint3x4(b.max)+wind);
                            var reflected=b;
                            reflected.center=new Vector3(b.center.x,2*ValleyFall.Water-b.center.y,b.center.z);
                            if (i!=0 && !GeometryUtility.TestPlanesAABB(planes,b) &&
                                !GeometryUtility.TestPlanesAABB(planes,reflected)) break;
                            if (expected[i].Count==0) boxes[i]=b;
                            else if(!boxes[i].Contains(b.min) || !boxes[i].Contains(b.max))
                                boxes[i]=Tight(Vector3.Min(boxes[i].min,b.min),Vector3.Max(boxes[i].max,b.max));
                            expected[i].Add(m);
                            decisions[decisions.Count-1]=i;
                            break;
                        }
                    }
                    int next=0;
                    bool held=field.Inspect(eye,scale,planes,(settings,mesh,poses,start,count)=>{
                        while (next<expected.Length && expected[next].Count==0) next++;
                        Check(next<expected.Length && mesh==MeshAt(key,next) && count==expected[next].Count,
                            "Moving span changed level or count.");
                        if(!settings.worldBounds.Equals(boxes[next]))
                            throw new InvalidOperationException($"Moving span {cause}/{next} got " +
                                $"{settings.worldBounds.min.ToString("F8")} to {settings.worldBounds.max.ToString("F8")}, " +
                                $"expected {boxes[next].min.ToString("F8")} to {boxes[next].max.ToString("F8")}.");
                        for (int i=0;i<count;i++)
                            Check(poses[start+i].Equals(expected[next][i]),"Moving span changed site order.");
                        next++;
                    },foliage);
                    for (;next<expected.Length;next++) Check(expected[next].Count==0,"Missing moving span.");
                    Check(held==(cause==Cause.None) && field.LastCause==cause,
                        $"Expected plant trigger {cause}, got {field.LastCause}, held={held}.");
                    if (held) Check(field.SpanSites==0 && field.IndividualSites==0,
                        "Frozen view repeated plant classification.");
                    int seen=previous?.Count ?? 0,same=0;
                    for (int i=0;i<seen;i++) if (previous![i]==decisions[i]) same++;
                    Check(field.UnseenSites==decisions.Count-seen && field.SameSites==same &&
                        field.ChangedSites==seen-same && (!changes.HasValue || changes==seen-same),
                        $"Wrong site decisions for {cause}, expected {same} same and {seen-same} changed.");
                    previous=decisions;
                }

                var wide=Box(-20,150);
                Compare(0,1,wide,Cause.Cube|Cause.Planted);
                Compare(0,1,wide,Cause.FirstView);
                Check(field.SpanSites==160 && field.IndividualSites==0,"Did not classify complete visible runs.");
                Compare(0,1,wide,Cause.None,0);
                Compare(.1f,1,wide,Cause.Eye,0);
                Check(field.ReusedSites==160 && field.IndividualSites==0,"Lost unchanged spans on pan.");
                var rotated=Box(-20,150);
                for (int i=0;i<rotated.Length;i++)
                {
                    var n=rotated[i].normal;
                    rotated[i]=new Plane(new Vector3(n.x-.01f*n.z,n.y,n.z+.01f*n.x).normalized,rotated[i].distance);
                }
                Compare(.1f,1,rotated,Cause.Frustum,0);
                // Distant sites already use the final level in this view.
                Compare(.1f,1,rotated,Cause.Foliage,0,.5f);
                Compare(.1f,1,rotated,Cause.Foliage,0);
                Compare(.1f,1.01f,rotated,Cause.Scale,0);
                Compare(.2f,1,Box(85,150),Cause.Eye|Cause.Frustum|Cause.Scale); // A preceding LOD2 run disappears.
                Compare(.3f,1,Box(92.9f,150),Cause.Eye|Cause.Frustum);
                Check(field.IndividualSites>=32,"Partly clipped run bypassed site checks.");
                float crossing=levels[0].screenRelativeTransitionHeight*10.7f/group.size;
                Compare(0,crossing,wide,Cause.Eye|Cause.Scale|Cause.Frustum);
                Check(field.IndividualSites>=32,"Mixed LOD run bypassed site checks.");
                Compare(93,1,Box(80,120),Cause.Eye|Cause.Scale|Cause.Frustum);
                Compare(0,1,wide,Cause.Eye|Cause.Frustum);
                clearings.Add(new Rect(75,1,.02f,2)); // Exactly one site.
                field.ClearGround(clearings);
                Compare(0,1,wide,Cause.Ground,1);
                Compare(0,1,wide,Cause.None,0);
                clearings[0]=new Rect(76,1,.02f,2); // Same visible count, different members.
                field.ClearGround(clearings);
                Compare(0,1,wide,Cause.Ground,2);
                clearings.Clear();
                field.ClearOccupied();
                Compare(0,1,wide,Cause.Ground,1);
                field.Damage(1); // Understory is unaffected by canopy loss.
                Compare(0,1,wide,Cause.Damage,0);
                field.Damage(1);
                Compare(0,1,wide,Cause.None,0);
                Check(field.RetireDrawCache(),"Failed to release plant poses.");
                Compare(0,1,wide,Cause.Retired,0);
                clearings.Add(new Rect(75,1,.6f,2));
                field.ClearGround(clearings);
                Compare(.01f,1,wide,Cause.Eye|Cause.Ground);
                clearings.Clear();
                field.ClearOccupied();
                Compare(.02f,1,wide,Cause.Eye|Cause.Ground);
                field.TrackDecisions(false);
                field.TrackDecisions(true);
                previous=null;
                Compare(.02f,1,wide,Cause.None);
                previous=null;
                Compare(0,1,wide,Cause.Eye);
                // The originally mixed runs now all use the near mesh.
                // Force a cut inside the group, then grow its partial tail
                // after the ordered bounds have already been retained.
                float close=levels[0].screenRelativeTransitionHeight*256/group.size;
                Compare(0,close,wide,Cause.Scale);
                Check(field.GroupedSites>=128,"Adjacent visible runs repeated individual LOD tests.");
                Compare(.1f,close,wide,Cause.Eye,0);
                Check(field.ReusedSites==160,"Grouped bounds did not survive a pan.");
                // The entire grove lies outside both lenses. Its near mesh
                // must still cast, even while the whole group shares a test.
                Compare(.1f,close,Box(400,500),Cause.Frustum,0);
                Check(field.GroupedSites>=128,"Offscreen casters lost the group proof.");
                Compare(.1f,close,wide,Cause.Frustum,0);
                clearings.Add(new Rect(75,1,.02f,2));
                field.ClearGround(clearings);
                Compare(.1f,close,wide,Cause.Ground,1);
                clearings.Clear();
                field.ClearOccupied();
                Compare(.1f,close,wide,Cause.Ground,1);
                var extra=new ValleyMesh();
                for (int i=0;i<33;i++)
                {
                    var pose=Matrix4x4.Translate(new Vector3(111+i*.05f,0,2));
                    extra.AddStand(key,pose);
                    tile.AddStand(key,pose);
                }
                field.Add(extra,root.transform);
                Compare(.1f,close,wide,Cause.Planted,0);
                Check(field.GroupedSites==tile.Plants!.Count,"Appended run lost its neighbors.");
                Compare(0,1,wide,Cause.Eye|Cause.Scale);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(surface);
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void SubmissionsFollowTheCurrentObserver()
        {
            var root=new GameObject("Plant submissions");
            var surface=new Material(Resources.Load<Shader>("Valley/ValleySurface"));
            try
            {
                const string key="NurseryGreen";
                var field=new RidgePlanting(surface,8);
                field.TrackDecisions(true);
                var tile=new ValleyMesh();
                var close=new List<Matrix4x4>();
                var distant=new List<Matrix4x4>();
                var mirror=new List<Matrix4x4>();
                var hidden=new List<Matrix4x4>();
                void Plant(List<Matrix4x4> list,float x,float y,float size)
                {
                    var pose=Matrix4x4.TRS(new Vector3(x,y,2),Quaternion.Euler(0,17,0),
                        new Vector3(size*.8f,size,size*.9f));
                    tile.AddStand(key,pose);
                    list.Add(pose);
                }

                // LOD2 fills first, then LOD0. The tail must flush in LOD
                // order, even on a hit and with a nonzero instance offset.
                for (int i=0;i<513;i++)
                {
                    Plant(distant,1+i*.001f,0,.1f);
                    Plant(close,1+i*.001f,0,2);
                }
                for (int i=0;i<64;i++) Plant(hidden,70+i*.01f,0,.1f);
                for (int i=0;i<64;i++) Plant(mirror,3+i*.01f,2*ValleyFall.Water,.1f);
                Plant(close,45,0,5); // Offscreen, but casts.
                field.Add(tile,root.transform);

                var eye=new Vector3(0,0,-8);
                var planes=Box(0,5);
                var nearMesh=MeshAt(key,0);
                var farMesh=MeshAt(key,2);
                Matrix4x4[]? retained=null;
                void Verify(bool hit,Matrix4x4[] near,Matrix4x4[] far,float scale=1)
                {
                    var order=new List<(Mesh mesh,Matrix4x4[] expected,int offset,int count)>();
                    void Expect(Mesh mesh,Matrix4x4[] expected,int start,int count)
                    {
                        if (count>0) order.Add((mesh,expected,start,count));
                    }
                    if (far.Length>=511) Expect(farMesh,far,0,511);
                    if (near.Length>=511) Expect(nearMesh,near,0,511);
                    Expect(nearMesh,near,near.Length/511*511,near.Length%511);
                    Expect(farMesh,far,far.Length/511*511,far.Length%511);
                    int next=0;
                    bool reused=field.Inspect(eye,scale,planes,(settings,mesh,poses,start,count)=>{
                        if (hit) Check(ReferenceEquals(retained,poses),"Held poses reallocated.");
                        retained=poses;
                        var batch=order[next++];
                        Check(mesh==batch.mesh && count==batch.count,"Wrong mesh, order or count.");
                        Check(settings.layer==8 && settings.material==surface && settings.receiveShadows &&
                            settings.lightProbeUsage==LightProbeUsage.Off &&
                            settings.shadowCastingMode==(mesh==nearMesh ? ShadowCastingMode.On : ShadowCastingMode.Off),
                            "Lost plant render settings.");
                        for (int i=0;i<count;i++)
                        {
                            var m=poses[start+i];
                            Check(m.Equals(batch.expected[batch.offset+i]),"Wrong site pose.");
                            var b=mesh.bounds;
                            // Independently transform all eight corners and include wind.
                            for (int corner=0;corner<8;corner++)
                            {
                                var p=m.MultiplyPoint3x4(new Vector3((corner&1)==0?b.min.x:b.max.x,
                                    (corner&2)==0?b.min.y:b.max.y,(corner&4)==0?b.min.z:b.max.z));
                                var wind=Vector3.one*RidgePlanting.WindMargin;
                                Check(settings.worldBounds.Contains(p-wind) && settings.worldBounds.Contains(p+wind),
                                    "Lost wind-expanded bound.");
                            }
                        }
                    });
                    Check(hit==reused && next==order.Count,"Stale or missing plant batch.");
                }

                Matrix4x4[] Far()
                {
                    var list=new List<Matrix4x4>(distant);
                    list.AddRange(mirror);
                    return list.ToArray();
                }
                var outside=new[] { close[close.Count-1] };
                var none=Array.Empty<Matrix4x4>();
                Verify(false,close.ToArray(),Far());
                Verify(false,close.ToArray(),Far());
                Verify(true,close.ToArray(),Far());
                eye.x=.000001f; // Vector3.operator== would treat these as equal.
                Verify(false,close.ToArray(),Far());
                planes[0]=new Plane(Vector3.left,0);
                Verify(false,close.ToArray(),none);
                planes=Box(0,5);
                Verify(false,close.ToArray(),Far());
                planes=Box(60,80);
                Verify(false,close.ToArray(),hidden.ToArray());
                Verify(false,none,hidden.ToArray(),.001f);
                eye.x=75;
                Verify(false,outside,hidden.ToArray());
                eye.x=0;
                planes=Box(0,5);
                Verify(false,close.ToArray(),Far());

                var clearing=new List<Rect>{new Rect(.5f,1,2,2)};
                field.ClearGround(clearing);
                clearing.Clear();
                Verify(false,outside,mirror.ToArray());
                tile=new ValleyMesh();
                Plant(close,1.8f,0,2);
                Plant(mirror,3.8f,0,.1f);
                field.Add(tile,root.transform);
                Verify(false,outside,mirror.ToArray());
                Check(field.LastCause==Cause.Planted && field.UnseenSites==tile.Plants!.Count &&
                    field.ChangedSites==0,"Appending sites shifted previous decisions.");
                field.ClearOccupied();
                Verify(false,close.ToArray(),Far());
                var layout=RidgeMap.Reference.WithSites(Array.Empty<RidgeSite>());
                var view=new DuelView { Layout=layout,Units=new[]{
                    new Contact { Id=1,Seat=0,Kind=Hull.Depot,Health=1,
                        X=RidgeLayout.OriginX+2000,Y=layout.MainY-2000 }
                }}.PairedView();
                field.Occupied(view,Span<float>.Empty);
                Verify(false,outside,none);
                view.Stock++;
                field.Occupied(view,Span<float>.Empty);
                Verify(true,outside,none);
                Check(field.LastCause==Cause.None && field.ChangedSites==0 && field.SameSites>0,
                    "Unrelated stock change invalidated occupancy.");
                field.ClearOccupied();
                Verify(false,close.ToArray(),Far());

                var grove=new RidgePlanting(surface,8,false);
                grove.TrackDecisions(true);
                tile=new ValleyMesh();
                var point=new Vector3(2,0,2);
                tile.AddStand("QuayTierWood",Matrix4x4.Translate(point));
                tile.AddStand("QuayTierLeaf",Matrix4x4.Translate(point));
                // A crown-only shadow left a gap across the road as the
                // camera pulled back. Check the real paired kits between
                // transitions, then the single distant silhouette.
                var lit=new RidgePlanting(surface,8);
                lit.Add(tile,root.transform);
                var prefab=RidgeKit.RequirePrefab("QuayTierLeaf");
                var group=prefab.GetComponent<LODGroup>();
                var tiers=group.GetLODs();
                var factor=RidgePlanting.PlantFactor("QuayTierLeaf",prefab.transform.localScale);
                var centre=point+Vector3.Scale(group.localReferencePoint,factor);
                float extent=group.size*Mathf.Max(factor.x,Mathf.Max(factor.y,factor.z));
                void Pair(float fraction,bool distantProxy)
                {
                    var expected=distantProxy ? new HashSet<Mesh>{MeshAt("QuayTierLeaf",2)} :
                        new HashSet<Mesh>{MeshAt("QuayTierLeaf",1),MeshAt("QuayTierWood",1)};
                    lit.Inspect(eye,fraction*Vector3.Distance(eye,centre)/extent,planes,
                        (settings,mesh,_,_,count)=>{
                            Check(count==1 && expected.Remove(mesh) && settings.shadowCastingMode==
                                (distantProxy ? ShadowCastingMode.Off : ShadowCastingMode.On),
                                "Detached middle crown shadow or duplicate distant caster.");
                        });
                    Check(expected.Count==0,"Missing wood or leaf tier at a camera transition.");
                }
                Pair(.5f*(tiers[0].screenRelativeTransitionHeight+tiers[1].screenRelativeTransitionHeight),false);
                Pair(.5f*tiers[1].screenRelativeTransitionHeight,true);
                grove.Add(tile,root.transform);
                void Crown(Mesh? expected)
                {
                    int total=0;
                    grove.Inspect(eye,.0001f,planes,(settings,mesh,poses,start,count)=>{
                        Check(mesh==expected && settings.shadowCastingMode==ShadowCastingMode.Off,"Wrong crown.");
                        total+=count;
                    });
                    Check(total==(expected==null ? 0 : 1),"Stale grove visibility.");
                    Check(grove.TryTrunk(point,true,out var foot,out float height) && foot==point && height>0,
                        "Lost standing trunk after damage.");
                }
                var leaf=MeshAt("QuayTierLeaf",2);
                var wood=MeshAt("QuayTierWood",1);
                Crown(leaf);
                Crown(leaf);
                grove.Damage(1);
                Crown(wood);
                Check(grove.LastCause==Cause.Damage && grove.ChangedSites==2 && grove.SameSites==0,
                    "Switching the visible stand lost the hidden choice.");
                grove.ClearGround(new List<Rect>{new Rect(1,1,2,2)},all:true);
                Crown(null);
                grove.ClearOccupied();
                Crown(wood);
                grove.Damage(0);
                Crown(leaf);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(surface);
                UnityEngine.Object.DestroyImmediate(root);
            }
        }
    }
}
