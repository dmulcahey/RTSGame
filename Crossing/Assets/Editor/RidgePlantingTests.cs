#nullable enable
using System;
using System.Collections.Generic;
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

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void SignalStylesFollowPublicBanksAcrossViewerChanges()
        {
            var pair=new DuelView().PairedView();
            pair.SwitchPairedViewer(1);
            Check(ValleyScene.SignalStyle(pair,0)==Side.Custodians &&
                ValleyScene.SignalStyle(pair,1)==Side.FarShore &&
                pair.Controls(1) && !pair.Controls(0) && pair.Hostile(0) && !pair.Hostile(1),
                "Changing viewer changed the paired bank styles or kept the old grants.");
            var roster=new RidgeRoster(
                new RidgeParticipant(0,0,Side.Custodians,RidgeController.Human,1),
                new RidgeParticipant(1,1,Side.FarShore,RidgeController.Human,1),
                new RidgeParticipant(2,0,Side.FarShore,RidgeController.Computer,0));
            for (int seat=0;seat<roster.Count;seat++)
            {
                var report=new DuelView { Seat=seat }.WithRoster(roster);
                Check(ValleyScene.SignalStyle(report,0)==Side.FarShore &&
                    ValleyScene.SignalStyle(report,1)==Side.Custodians,
                    "Signal style followed the observer or a seat index instead of the surveyed bank.");
            }
        }

        // A staged flat row must fail the same separation check that a
        // competing row passes. Preserve the isolated leader and the
        // native, paired mature tree even where their roots coincide.
        private static void CheckShelter()
        {
            var row=new ValleyMesh();
            void Add(string key,float x,float height)=>row.AddStand(key,
                Matrix4x4.TRS(new Vector3(x,0,0),Quaternion.identity,new Vector3(1,height,1)));
            Add("Fir",0,1);
            Add("Fir",.1f,1);
            Add("Fir",4,1);
            Add("NurseryGreen",0,.6f);
            Add("NurseryGreen",2,.6f);
            Add("QuayTierLeaf",0,1);
            float Height(int k)=>row.Plants![k].Item2.m11;
            bool Layered()=>Height(1)<Height(0) && Height(3)<Height(4);
            Check(!Layered(),"Unmodified row should expose the flat control.");
            RidgeGrove.LayerWoodlot(row,"Fir",ValleyTerrain.PlantRadius("Fir"));
            Check(Layered() && Height(0)==1 && Height(2)==1 && Height(5)==1,
                "Lost sheltered growth, isolated leader or fixed crown.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void SurveyWoodlotsKeepTheirGroundAndCover()
        {
            CheckShelter();
            var survey=RidgeMap.Generate(68231,false).WithFrontier(true,true).WithWilds().WithCoast();
            var map=survey.WithRelief().AtScale().WithSites(Array.Empty<RidgeSite>());
            int planted=0,leaders=0,low=0,high=0,leaning=0,sloped=0;
            float area=0,dressed=0;
            var root=new GameObject("Woodlot inspection");
            var surface=new Material(Resources.Load<Shader>("Valley/ValleySurface"));
            try
            {
                // Same DDCAF301 toe eyes, neutral LOD bias and an open box
                // to count the full lot, including offscreen trees. This is a
                // submission check, not a player timing or occlusion claim.
                float side=Math.Max(map.Margin,Math.Max(Math.Abs(map.Top),map.Bottom))*.002f;
                var box=GeometryUtility.CalculateFrustumPlanes(Matrix4x4.Ortho(-side,side,-side,side,-side,side));
                float projection=.5f/Mathf.Tan(39*Mathf.Deg2Rad*.5f);
                var near=new Vector3(133,22.33992f,260.448f);
                var command=new Vector3(133,41.239307f,251.73627f);
                var library=new Dictionary<string,(Bounds[] boxes,Vector3 factor)>();
                (Bounds[] boxes,Vector3 factor) Native(string name)
                {
                    if (library.TryGetValue(name,out var cached)) return cached;
                    var model=RidgeKit.RequirePrefab(name);
                    var lods=model.GetComponent<LODGroup>().GetLODs();
                    var bounds=Array.ConvertAll(lods,l=>l.renderers[0].GetComponent<MeshFilter>().sharedMesh.bounds);
                    return library[name]=(bounds,RidgePlanting.PlantFactor(name,model.transform.localScale,map.Scale));
                }
                // DDCAF301 at t15600. A conservative broadleaf box, before
                // cutout and wind, must clear the patrol's upper body at the
                // two recorded poses. Actual visibility needs the player.
                bool Obstructs(ValleyMesh leaves,Vector3 eye)
                {
                    int x=RidgeLayout.OriginX+133000,y=map.MainY-294000;
                    var target=new Vector3(133,.001f*map.Grade(x,y)+.85f,294);
                    foreach (var (key,m) in leaves.Plants!)
                    {
                        if (!key.EndsWith("Leaf",StringComparison.Ordinal)) continue;
                        var (bounds,factor)=Native(key);
                        var inv=RidgePlanting.PlantPose(m,factor).inverse;
                        var start=inv.MultiplyPoint3x4(eye);
                        var delta=inv.MultiplyPoint3x4(target)-start;
                        foreach (var bound in bounds)
                            if (bound.IntersectRay(new Ray(start,delta),out float t) && t<delta.magnitude) return true;
                    }
                    return false;
                }
                void Inside(string key,Matrix4x4 m,int seat,int index)
                {
                    var g=map.Grove(seat,index);
                    var (bounds,factor)=Native(key);
                    var pose=RidgePlanting.PlantPose(m,factor);
                    foreach (var box0 in bounds)
                    for (int j=0;j<8;j++)
                    {
                        var p=pose.MultiplyPoint3x4(box0.center+Vector3.Scale(box0.extents,
                            new Vector3((j&1)==0 ? -1:1,(j&2)==0 ? -1:1,(j&4)==0 ? -1:1)));
                        float dx=Mathf.Abs(p.x-.001f*(g.X-RidgeLayout.OriginX));
                        float dz=Mathf.Abs(p.z-.001f*(map.MainY-g.Y));
                        if (Mathf.Min(g.Width*.001f-dx,g.Depth*.001f-dz)<RidgePlanting.WindMargin-.001f)
                            throw new InvalidOperationException($"{key} crossed grove {seat}/{index} at {p}.");
                    }
                }
                string Cost(ValleyMesh leaves,ValleyMesh wood)
                {
                    var field=new RidgePlanting(surface,8);
                    field.Add(leaves,root.transform);
                    field.Add(wood,root.transform);
                    string At(Vector3 eye)
                    {
                        int calls=0,total=0;
                        long triangles=0;
                        field.Inspect(eye,projection,box,(_,mesh,poses,start,count)=>{
                            total+=count; calls++;
                            triangles+=mesh.GetIndexCount(0)/3*(long)count;
                        });
                        return $"{total}/{calls}/{triangles}";
                    }
                    return At(near)+" "+At(command);
                }

                for (int bank=0;bank<RidgeMap.Banks;bank++)
                for (int id=0;id<map.GroveCount;id++)
                {
                    var prior=new ValleyMesh();
                    var raw=ValleyTerrain.WoodlotSites(map,bank,id,prior,0);
                    var trunks=new ValleyMesh();
                    var stand=ValleyTerrain.Woodlot(map,bank,id,trunks);
                    var a=raw.Leaves.Plants!;
                    var b=stand.Plants!;
                    string lot=$"{map.Code} bank {bank} grove {id}";
                    Check(a.Count==b.Count && prior.Plants!.Count==trunks.Plants!.Count,lot+" changed cover count.");
                    float peak=0,top=0;
                    for (int k=0;k<b.Count;k++)
                    {
                        var (name,pose)=b[k];
                        var (key,original)=a[k];
                        var sizes=pose.lossyScale;
                        var oldSize=original.lossyScale;
                        Check(key==name && original.GetColumn(3).Equals(pose.GetColumn(3)) && pose.determinant>0,
                            lot+" moved a root, changed a species or inverted a plant.");
                        int x=RidgeLayout.OriginX+Mathf.RoundToInt(1000*pose.m03);
                        int y=map.MainY-Mathf.RoundToInt(1000*pose.m23);
                        Check(pose.m13<=.001f*map.Grade(x,y),lot+" floating root.");
                        Inside(name,pose,bank,id);
                        if (name==raw.Pine)
                        {
                            peak=Mathf.Max(peak,oldSize.y);
                            top=Mathf.Max(top,sizes.y);
                            if (sizes.y<oldSize.y-.001f) leaders++;
                            if (Mathf.Abs(pose.m01)+Mathf.Abs(pose.m21)>.001f) leaning++;
                            Check(Mathf.Abs(sizes.x-oldSize.x)+Mathf.Abs(sizes.z-oldSize.z)<.001f,
                                lot+" changed the native ridge of boughs.");
                        }
                        else if (name is "NurseryGreen" or "NurseryBloom")
                        {
                            if (sizes.y<oldSize.y-.001f) low++;
                            if (sizes.y>oldSize.y+.001f) high++;
                            Check(sizes.x+.001f>=oldSize.x && sizes.z+.001f>=oldSize.z,lot+" lost ground cover.");
                            area+=oldSize.x*oldSize.z;
                            dressed+=sizes.x*sizes.z;
                            if (Mathf.Abs(pose.m01)+Mathf.Abs(pose.m21)>.001f) sloped++;
                        }
                        else
                        {
                            var (bark,stem)=trunks.Plants![k];
                            var (priorKey,priorStem)=prior.Plants![k];
                            var fixedStem=priorStem;
                            fixedStem.m11=stem.m11;
                            Check(bark==priorKey && fixedStem.Equals(stem) && pose.Equals(stem)
                                && stem.m11<=priorStem.m11,lot+" separated or moved the clearing target.");
                            Inside(bark,stem,bank,id);
                        }
                    }
                    Check(Mathf.Abs(peak-top)<.001f,lot+" lost its longest conifer.");
                    planted+=b.Count+trunks.Plants!.Count;
                    if (bank==1 && id is 6 or 7 or 25 or 26)
                    {
                        RidgeGrove.LayerWoodlot(raw.Leaves,raw.Pine,raw.Radius);
                        if (id==6)
                            Check(Obstructs(raw.Leaves,near) && !Obstructs(stand,near) && !Obstructs(stand,command),
                                lot+" did not reproduce and clear the eastern broadleaf obstruction.");
                        Debug.Log($"{lot} sites/batches/triangles (inspection command) {Cost(raw.Leaves,prior)} -> {Cost(stand,trunks)}");
                    }
                }
                Check(leaders>0 && low>0 && high>0 && sloped>0 && leaning>0 && dressed>area,
                    "Standing woodlots lacked canopy or ground variation.");
                Debug.Log($"Woodlots {map.Code} sites={planted} added=0 shorter={leaders} sheltered={low} open={high} leaning={leaning} sloped={sloped} understory scale area={area:F1}->{dressed:F1}");
                var legacy=survey.WithBights().AtScale();
                var old=ValleyTerrain.WoodlotSites(legacy,1,0,new ValleyMesh(),0).Leaves.Plants!;
                var historical=ValleyTerrain.Woodlot(legacy,1,0,new ValleyMesh()).Plants!;
                Check(old.Count==historical.Count,"Legacy planting count changed.");
                for (int i=0;i<old.Count;i++) Check(old[i].Equals(historical[i]),"Legacy pose changed.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(surface);
                UnityEngine.Object.DestroyImmediate(root);
            }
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
                Check(commandSizes.Count==2,"Offscreen cube batches must stay independent.");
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
                unsupported.Begin(lens,false,false);
                Check(!unsupported.Combining,"Unsupported renderer enabled aggregation.");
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
                void Verify(int expected,bool held)
                {
                    int total=0;
                    bool hit=field.Inspect(lens,bias,(settings,submitted,poses,start,count)=>{
                        Check(submitted==mesh && settings.shadowCastingMode==ShadowCastingMode.Off,
                            "Guard-band fixture must use the distant noncaster.");
                        for (int i=0;i<count;i++)
                            Check(poses[start+i].Equals(tile.Plants![total++].Item2),"Wrong river plant survived.");
                    });
                    Check(total==expected && held==hit,"Wrong river guard submission or stale view.");
                }
                Verify(34,false); // Unculled cube.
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

                // Independent scalar oracle for one sector, identity scale,
                // no split batches. Preserve ordered float bounds exactly.
                bool cube=true;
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
                            b=new Bounds(m.MultiplyPoint3x4(b.center),b.size+Vector3.one*(2*RidgePlanting.WindMargin));
                            var reflected=b;
                            reflected.center=new Vector3(b.center.x,2*ValleyFall.Water-b.center.y,b.center.z);
                            if (!cube && i!=0 && !GeometryUtility.TestPlanesAABB(planes,b) &&
                                !GeometryUtility.TestPlanesAABB(planes,reflected)) break;
                            if (expected[i].Count==0) boxes[i]=b;
                            else boxes[i].Encapsulate(b);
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
                        Check(settings.worldBounds.Equals(boxes[next]),"Moving span reused another prefix.");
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
                    cube=false;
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
                                var wind=Vector3.one*(RidgePlanting.WindMargin-.0002f);
                                Check(settings.worldBounds.Contains(p-wind) && settings.worldBounds.Contains(p+wind),
                                    "Lost wind-expanded bound.");
                            }
                        }
                    });
                    Check(hit==reused && next==order.Count,"Stale or missing plant batch.");
                }

                Matrix4x4[] Far(bool cube=false)
                {
                    var list=new List<Matrix4x4>(distant);
                    if (cube) list.AddRange(hidden);
                    list.AddRange(mirror);
                    return list.ToArray();
                }
                var outside=new[] { close[close.Count-1] };
                var none=Array.Empty<Matrix4x4>();
                Verify(false,close.ToArray(),Far(true));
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
                var view=new DuelView().PairedView();
                var drive=new Vector4(0,2,20,1);
                field.Occupied(view,Span<float>.Empty,drive);
                Verify(false,outside,none);
                view.Stock++;
                field.Occupied(view,Span<float>.Empty,drive);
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
