#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Serialization;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Crossing.Editor
{
    // Watch cannot command a seat. Exercise the real command and picking paths
    // against the three passes of ValleySurface in an isolated Metal Editor.
    public static class RidgeApertureTests
    {
        private const int Size=257; // One row of pixel centres on the optical axis.
        private const string Count="_RidgeApertureCount", Data="_RidgeApertures";
        private const string Crew="_RidgePlantCrew", CrewCount="_RidgePlantCount", CrewBounds="_RidgePlantBounds";
        private const string Plants="_RidgePlantAperture", Clearance="_RidgePlantClearance";

        private static void Check(bool valid,string message)
        {
            if (!valid) throw new InvalidOperationException("Aperture: "+message);
        }

        // Omit the full valley build, global quality changes and live lens subscriptions.
        // An empty landscape returns level ground outside the origin. Bind only the
        // command camera and its storage, then invoke the same per-camera callbacks.
        private static T Empty<T>() where T:class => (T)FormatterServices.GetUninitializedObject(typeof(T));

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void VerifyIndex()
        {
            VerifyHomeRoof();
            const int capacity=RidgeCapacity.Render.Apertures;
            var areas=new Vector4[capacity];
            int storage=ViewRig.ApertureIndex.Storage(capacity);
            var data=new Vector4[storage];
            bool rejected=false;
            try { ViewRig.ApertureIndex.Storage(capacity+1); }
            catch (ArgumentOutOfRangeException) { rejected=true; }
            Check(rejected,"The first unsupported selection passed.");
            rejected=false;
            try { ViewRig.ApertureIndex.Pack(areas,data.AsSpan(0,storage-1)); }
            catch (ArgumentException) { rejected=true; }
            Check(rejected,"An undersized texture passed.");

            var rig=Empty<ViewRig>();
            var slots=new Vector4[ViewRig.CrewLimit];
            rig.PublishCrew(slots,slots.Length);
            bool BadCrew(int length,int count)
            {
                try { rig.PublishCrew(new Vector4[length],count); }
                catch (ArgumentOutOfRangeException) { return true; }
                return false;
            }
            Check(rig.CrewCount==slots.Length && BadCrew(slots.Length,slots.Length+1) &&
                BadCrew(slots.Length-1,slots.Length-1) && BadCrew(slots.Length,0),
                "The crew aperture bank accepted overflow or an incomplete upload.");

            // A close free-pan patrol covers about 30% of frame height.
            // The incidental limit cleared its hub but not its shoulders.
            const float close=.15f,command=.03f,vertical=2;
            float passing=RidgeCamera.CrewRadius(close,vertical,0,false);
            float centred=RidgeCamera.CrewRadius(close,vertical,0,true);
            float edge=RidgeCamera.CrewRadius(close,vertical,.5f*close*close,true);
            Check(passing<close && centred>=close && edge>passing && edge<centred &&
                Mathf.Approximately(RidgeCamera.CrewRadius(close,vertical,close*close,true),passing) &&
                RidgeCamera.CrewRadius(command,vertical,0,true)==RidgeCamera.CrewRadius(command,vertical,0,false) &&
                RidgeCamera.CrewRadius(1,vertical,0,true)*vertical<=.44f,
                "Free inspection lost the shoulders, widened an incidental or command view, or exceeded Follow.");

            // Decode the actual GPU layout independently. Compare broad
            // rejection with the original linear picking predicate.
            bool Search(Vector3 hit,int end,out int tested)
            {
                tested=0;
                int next=0;
                while (next<end)
                {
                    var bounds=data[next++];
                    var node=data[next++];
                    int after=(int)node.z;
                    Check(after>next && after<=end,"Invalid subtree extent.");
                    float d=hit.z;
                    float x=Mathf.Max(0,Mathf.Max(bounds.x*d-hit.x,hit.x-bounds.z*d));
                    float y=Mathf.Max(0,Mathf.Max(bounds.y*d-hit.y,hit.y-bounds.w*d));
                    if (d>=node.x || x*x+y*y>node.y*d*d) { next=after; continue; }
                    for (int i=0;i<node.w;i++)
                    {
                        tested++;
                        if (RidgeSelection.InAperture(hit,data[next++])) return true;
                    }
                }
                Check(next==end,"Leaf overrun.");
                return false;
            }

            // Identical centres must terminate, and an earlier, shallower
            // circle must never hide the only hit in the last physical slot.
            Array.Fill(areas,new Vector4(0,0,1,.25f));
            areas[capacity-1]=new Vector4(0,0,2,.25f);
            int used=ViewRig.ApertureIndex.Pack(areas,data);
            Check(data[1].z==used && data[used-1]==areas[capacity-1] &&
                Search(Vector3.forward,used,out int seen) && seen<=ViewRig.ApertureIndex.Leaf,
                "The final circle was unreachable or another leaf was scanned.");
            Check(!Search(new Vector3(.5f,0,1),used,out _) &&
                !Search(new Vector3(0,0,2),used,out _) &&
                !Search(new Vector3(1,0,1),used,out int miss) && miss==0,
                "Changed a strict tangent, near plane or disjoint cut.");

            var random=new System.Random(1821);
            float Unit()=>(float)random.NextDouble();
            for (int i=0;i<capacity;i++)
                areas[i]=new Vector4(2*Unit()-1,2*Unit()-1,1+4*Unit(),.001f*Unit());
            var reference=(Vector4[])areas.Clone();
            used=ViewRig.ApertureIndex.Pack(areas,data);
            for (int i=0;i<128;i++)
            {
                var hit=new Vector3(2*Unit()-1,2*Unit()-1,1+4*Unit());
                bool expected=Array.Exists(reference,a=>RidgeSelection.InAperture(hit,a));
                Check(Search(hit,used,out _)==expected,"Spatial rejection changed the exact pick at "+hit);
            }
        }

        // Measured in metres local to the unscaled CU-K02 terrace, from the
        // occupied east opening. Both rays cross the catalogue bounding box.
        // Only the middle worker is behind a solid part of the curved roof.
        private static void VerifyHomeRoof()
        {
            var host=new GameObject("Home roof");
            try
            {
                var terrace=RidgeKit.Place(host.transform,"CampusTerrace",Vector3.zero,Resources.Load<Material>("RiverLit"));
                var kit=new RidgeIndustry.PickKit(terrace,new Dictionary<Mesh,RidgeIndustry.PickMesh>());
                var eye=new Vector3(29.339f,45.147f,26.484f);
                var centre=new Vector3(29.7f,.776f,-13.4f);
                var edge=new Vector3(31.5f,.756f,-13.4f);
                float focal=.5f/Mathf.Tan(39*.5f*Mathf.Deg2Rad);
                bool Hidden(Vector3 from,Vector3 target)=>
                    kit.Obstructs(new Ray(from,target-from),Vector3.Distance(from,target),focal);
                Check(Hidden(eye,centre) && !Hidden(eye,edge) && !Hidden(eye,Vector3.Lerp(eye,centre,.25f)),
                    "A solid working roof, its open edge and a short sightline were indistinguishable.");
                var clear=new Vector3(30,.229f,-25.05f)+Quaternion.Euler(41,225,0)*Vector3.back*65;
                Check(!Hidden(clear,centre),"The open side of the yard was rejected.");
                host.SetActive(false);
                Check(!Hidden(eye,centre),"An inactive district still moved the lens.");
            }
            finally { Object.DestroyImmediate(host); }
        }

        private static void Exercise(Camera lens,Camera mirror,RenderTexture target,Material surface,Mesh quad)
        {
            const BindingFlags instance=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
            var rig=Empty<ViewRig>();
            using var index=new ViewRig.ApertureIndex();
            typeof(ViewRig).GetField("apertureIndex",instance)!.SetValue(rig,index);
            typeof(ViewRig).GetField(nameof(ViewRig.Tactical),instance)!.SetValue(rig,lens);
            typeof(ViewRig).GetField("apertures",instance)!.SetValue(rig,new Vector4[RidgeCapacity.Render.Apertures]);
            Action<ScriptableRenderContext,Camera> Callback(string name) =>
                (Action<ScriptableRenderContext,Camera>)Delegate.CreateDelegate(
                    typeof(Action<ScriptableRenderContext,Camera>),rig,typeof(ViewRig).GetMethod(name,instance)!);
            var begin=Callback("BeginApertures");
            var end=Callback("EndApertures");
            var valley=Empty<ValleyScene>();
            var motion=new RidgeMotion();
            var camera=new RidgeCamera(rig,lens.transform,mirror.transform,motion);
            var map=RidgeMap.Reference;
            int x=RidgeLayout.OriginX+3*RidgeLayout.Bank;
            Contact Worker(int id,int offset) => new() { Id=id,Kind=Hull.Worker,X=x+offset,
                Y=map.MainY-12000,Health=10 };
            var pad=new Contact { Id=1,Kind=Hull.Tower,X=x,Y=map.MainY,Health=10 };
            var actor=Worker(2,0);
            var clear=Worker(3,20000);
            var view=new DuelView { Map=Arena.Ridge,Layout=map,
                Units=new[]{pad,actor,clear} }.PairedView();
            void Observe(DuelView report)
            {
                motion.Advance(report,valley,0,0,true);
                camera.SwitchObserver(report);
            }
            Observe(view);

            // Look through the centre of the actual fallback plate at the worker.
            // Offset the aim horizontally to catch an incorrect centre or sign.
            Vector3 ground=motion[pad.Id].Position;
            Vector3 plate=ground+Vector3.up*(RidgeIndustry.PadHeight-.5f*RidgeIndustry.PlateDepth);
            Vector3 centre=motion[actor.Id].Position+Vector3.up*motion[actor.Id].Height;
            var forward=centre-plate;
            lens.transform.SetPositionAndRotation(plate-3*forward,Quaternion.LookRotation(forward)*Quaternion.Euler(0,5,0));
            mirror.CopyFrom(lens);
            mirror.transform.SetPositionAndRotation(lens.transform.position,lens.transform.rotation);
            Vector3 pixel=lens.WorldToScreenPoint(centre);
            Check(lens.pixelRect.Contains(lens.WorldToScreenPoint(motion[clear.Id].Position+Vector3.up*motion[clear.Id].Height)),
                "Clear control is offscreen.");
            var selection=new HashSet<int>{actor.Id,clear.Id};
            camera.Cutaway(view,selection);
            Check(camera.Covered(view,actor.Id) && !camera.Covered(view,clear.Id) && rig.Apertures==1,
                "Expected only the occluded selected worker to open a cutaway.");

            int middle=Mathf.FloorToInt(pixel.x);
            Vector3 Sample(int column,float depth) => new(column+.5f,Size*.5f,depth);
            Ray RayAt(int column) => lens.ScreenPointToRay(Sample(column,0));
            bool Pick(DuelView report,int column,float depth)
            {
                Ray ray=RayAt(column);
                var hit=lens.ScreenToWorldPoint(Sample(column,depth));
                return camera.CutThrough(report,ray,Vector3.Distance(ray.origin,hit));
            }
            float front=lens.WorldToScreenPoint(plate).z;
            float near=pixel.z-Mathf.Max(motion[actor.Id].Height,motion[actor.Id].Radius);
            // This distant worker uses the minimum ten-pixel radius. Test the
            // two adjacent sample centres straddling the left edge of the hole.
            int inside=Mathf.CeilToInt(pixel.x-10-.5f),outside=inside-1;
            foreach (int column in new[]{outside,inside,middle})
            {
                Ray ray=RayAt(column);
                Check(camera.StructureHit(view,pad,ground,ray,out float distance) &&
                    camera.CutThrough(view,ray,distance)==(column!=outside),$"Wrong actual plate pick at {column}.");
            }
            using var commands=new CommandBuffer { name="Command cutaway" };
            var passes=new[]{"Valley","DepthOnly","DepthNormals"};
            foreach (string name in passes)
            {
                int pass=surface.FindPass(name);
                Check(pass>=0,"Missing "+name);
                ShaderUtil.CompilePass(surface,pass,true);
                Check(!ShaderUtil.ShaderHasError(surface.shader),"Compilation failed for "+name);
            }

            void Draw(Camera source,DuelView report,float depth,bool hole,int count,bool equipment=true,Mesh? mesh=null)
            {
                begin(default,source);
                try
                {
                    Check(Shader.GetGlobalInteger(Count)==count,"Wrong published count for "+source.name);
                    var plant=source==lens ? rig.PlantAperture : Vector4.zero;
                    Check(Shader.GetGlobalVector(Plants)==plant,"Wrong vegetation window for "+source.name);
                    var table=Shader.GetGlobalTexture(Data);
                    Check((table!=null)==(count>0),"Unexpected aperture binding for "+source.name);
                    int crew=source==lens ? rig.CrewCount : 0;
                    Check(Shader.GetGlobalInteger(CrewCount)==crew,"Wrong crew count for "+source.name);
                    if (count>0 || plant.w>0 || crew>0)
                    {
                        begin(default,mirror);
                        Check(Shader.GetGlobalInteger(Count)==0 && Shader.GetGlobalTexture(Data)==null &&
                            Shader.GetGlobalVector(Plants)==Vector4.zero && Shader.GetGlobalInteger(CrewCount)==0 &&
                            Shader.GetGlobalVector(CrewBounds)==Vector4.zero,
                            "A nested mirror inherited command cuts.");
                        end(default,mirror);
                        Check(Shader.GetGlobalInteger(Count)==count && Shader.GetGlobalTexture(Data)==table &&
                            Shader.GetGlobalVector(Plants)==plant && Shader.GetGlobalInteger(CrewCount)==crew,
                            "Nested camera lost the command table.");
                    }
                    surface.SetFloat("_RidgeEquipment",equipment?1:0);
                    foreach (string name in passes)
                    {
                        commands.Clear();
                        commands.SetRenderTarget(target);
                        commands.ClearRenderTarget(true,true,new Color(.5f,.5f,.5f,.5f));
                        commands.SetViewProjectionMatrices(source.worldToCameraMatrix,source.projectionMatrix);
                        var face=source.transform;
                        commands.DrawMesh(mesh??quad,Matrix4x4.TRS(face.position+face.forward*depth,
                            face.rotation,Vector3.one*(2*depth)),surface,0,surface.FindPass(name));
                        Graphics.ExecuteCommandBuffer(commands);
                        var row=AsyncGPUReadback.Request(target,0,0,Size,Size/2,1,0,1,TextureFormat.RGBAFloat);
                        row.WaitForCompletion();
                        Check(!row.hasError,"Readback failed for "+name);
                        var pixels=row.GetData<Color>();
                        foreach (int column in new[]{outside,inside,middle})
                        {
                            Color color=pixels[column];
                            // DepthOnly writes just red. Both remaining passes write alpha.
                            bool discarded=(name=="DepthOnly"?color.r:color.a)==.5f;
                            bool expected=hole && column!=outside;
                            Check(discarded==expected && (source!=lens || !equipment || Pick(report,column,depth)==expected),
                                $"{source.name}/{name} column {column} at {depth} expected hole={expected}, saw {color}.");
                        }
                    }
                }
                finally { end(default,source); }
                Check(Shader.GetGlobalInteger(Count)==0 && Shader.GetGlobalTexture(Data)==null &&
                    Shader.GetGlobalVector(Plants)==Vector4.zero && Shader.GetGlobalInteger(CrewCount)==0 &&
                    Shader.GetGlobalVector(CrewBounds)==Vector4.zero,
                    "Cutaway leaked past "+source.name);
            }

            Draw(lens,view,front,true,1);
            Draw(lens,view,near-.05f,true,1);
            Draw(lens,view,near+.05f,false,1);
            Draw(lens,view,front,false,1,equipment:false);
            Draw(mirror,view,front,false,0);
            camera.Cutaway(view,new HashSet<int>{clear.Id});
            Check(rig.Apertures==0 && camera.Covered(view,actor.Id),"Selection change retained a hole.");
            Draw(lens,view,front,false,0);

            // Stack the first N-1 projections to the right. Only the last
            // selected worker can punch the tested hole, including on the GPU.
            const int capacity=RidgeCapacity.Render.Apertures;
            var full=view.WithEvents(Array.Empty<BattleEvent>());
            full.Units=new Contact[capacity+1];
            full.Units[0]=pad;
            selection.Clear();
            for (int i=1;i<=capacity;i++)
            {
                var unit=i==capacity?actor:Worker(i+3,4000);
                full.Units[i]=unit;
                selection.Add(unit.Id);
            }
            Observe(full);
            camera.Cutaway(full,selection);
            Check(rig.Apertures==capacity,"Lost a full selection.");
            bool rejected=false;
            try { rig.OpenAperture(0,0,near,1); }
            catch (InvalidOperationException) { rejected=true; }
            Check(rejected && rig.Apertures==capacity,"Overflow was accepted or damaged the selection.");
            Draw(lens,full,front,true,capacity);

            var other=full.WithEvents(Array.Empty<BattleEvent>());
            other.SwitchPairedViewer(1);
            Check(!Pick(other,middle,front),"Old seat's pick survived handover.");
            Observe(other);
            camera.Cutaway(other,selection);
            Check(rig.Apertures==0 && !camera.Covered(full,actor.Id) && camera.Covered(other,actor.Id),
                "Previous seat's selection survived handover.");
            Draw(lens,other,front,false,0);

            // A close walker in a stand with no structure in front previously
            // had no opening at all. Probe the three real passes, including
            // untagged field works on the same material as a native branch.
            var lone=view.WithEvents(Array.Empty<BattleEvent>());
            lone.Units=new[]{actor};
            Observe(lone);
            selection.Clear();
            selection.Add(actor.Id);
            float extent=Mathf.Max(motion[actor.Id].Height,motion[actor.Id].Radius);
            float reach=6*extent;
            lens.transform.SetPositionAndRotation(centre-Vector3.forward*reach,Quaternion.Euler(0,5,0));
            mirror.transform.SetPositionAndRotation(lens.transform.position,lens.transform.rotation);
            middle=Mathf.FloorToInt(lens.WorldToScreenPoint(centre).x);
            inside=middle+1;
            outside=Size-2;
            front=reach*.5f;
            camera.Cutaway(lone,selection);
            Check(rig.PlantAperture.w>0 && rig.Apertures==0 && !camera.Covered(lone,actor.Id) &&
                !Pick(lone,middle,front),"Foreground plants need a separate aperture without a building or a pick change.");
            surface.SetFloat("_FlushDeck",1);
            surface.SetFloat("_Surface",3);
            Draw(lens,lone,front,true,0,false);
            Draw(lens,lone,reach+extent,false,0,false);
            Draw(mirror,lone,front,false,0,false);
            surface.SetFloat("_Surface",2);
            var limb=Object.Instantiate(quad);
            try
            {
                var tint=new Color32[limb.vertexCount];
                Array.Fill(tint,new Color32(31,27,18,3)); // Field-works bark byte.
                limb.colors32=tint;
                Draw(lens,lone,front,true,0,false,limb);
                Draw(lens,lone,front,false,0,true,limb);
                Draw(lens,lone,front,false,0,false);
            }
            finally { Object.DestroyImmediate(limb); }

            // A Guard at ordinary command zoom spans about 6% of the frame
            // height. A centre sample alone passed even with its legs hidden.
            float projectedRadius=.03f*Size;
            reach=extent*RidgeSelection.FocalPixels(lens)/projectedRadius;
            lens.transform.position=centre-Vector3.forward*reach;
            mirror.transform.position=lens.transform.position;
            middle=Mathf.FloorToInt(lens.WorldToScreenPoint(centre).x);
            inside=middle+Mathf.FloorToInt(projectedRadius);
            outside=middle+Mathf.CeilToInt(3*projectedRadius);
            front=reach*.5f;
            surface.SetFloat("_Surface",3);
            camera.Cutaway(lone,selection);
            Draw(lens,lone,front,true,0,false);
            Draw(lens,lone,reach+extent,false,0,false);
            Draw(mirror,lone,front,false,0,false);
            camera.Cutaway(lone,new HashSet<int>());
            Check(rig.PlantAperture==Vector4.zero,"Deselection kept a plant opening.");
            // Unselected camera. A branch crossing the orbit obstructs the
            // centre, while a rear or peripheral branch is part of the view.
            int savedEdge=outside;
            var clearance=typeof(ViewRig).GetField("plantClearance",instance)!;
            try
            {
                outside=Size/16;
                var shape=ViewRig.ForegroundCone(lens,35,0);
                Check(shape.y>18 && shape.y<35 && ViewRig.ForegroundCone(lens,0,0)==Vector4.zero,
                    "Foreground window must stop short of the subject.");
                clearance.SetValue(rig,shape);
                Draw(lens,lone,18,true,0,false);
                Draw(lens,lone,35,false,0,false);
                Draw(mirror,lone,18,false,0,false);
                Check(Shader.GetGlobalVector(Clearance)==Vector4.zero,"Orbit cut leaked.");
            }
            finally { clearance.SetValue(rig,Vector4.zero); outside=savedEdge; }
            camera.Cutaway(lone,selection,watch:true);
            Check(rig.PlantAperture==Vector4.zero,"Watch inherited a private selection.");
            camera.Start(lone,true);
            camera.Focus(actor.Id);
            camera.Cutaway(lone,null,watch:true);
            Check(rig.PlantAperture.w>0,"Explicit Watch follow lost a visible actor.");
            Draw(lens,lone,front,true,0,false);
            var rival=lone.WithEvents(Array.Empty<BattleEvent>());
            rival.SwitchPairedViewer(1);
            Observe(rival);
            camera.Cutaway(rival,selection);
            Check(rig.PlantAperture==Vector4.zero,"Seat change retained the former selection.");
            camera.Cutaway(rival,null,watch:true);
            Check(rig.PlantAperture==Vector4.zero,"Seat change retained the former follow.");
            var lost=lone.WithEvents(Array.Empty<BattleEvent>());
            lost.Units=Array.Empty<Contact>();
            Observe(lost);
            camera.Cutaway(lost,selection);
            Check(rig.PlantAperture==Vector4.zero,"An absent actor opened a window.");

            // An idle seat still names its own lead. A foreground crown used
            // to cover that entire machine until the viewer pressed Follow.
            // Reuse the command-scale probe and the real per-camera passes.
            var lead=new Contact { Id=4,Kind=Hull.Lead,Seat=0,Health=10,X=x,Y=actor.Y };
            var yard=new DuelView { Map=Arena.Ridge,Layout=map,Units=new[]{Worker(actor.Id,2000),lead} }
                .PairedView(Side.FarShore,Side.Custodians);
            Observe(yard);
            ref readonly var pose=ref motion[lead.Id];
            centre=pose.Position+Vector3.up*pose.Height;
            extent=Mathf.Max(pose.Height,pose.Radius);
            reach=extent*RidgeSelection.FocalPixels(lens)/projectedRadius;
            lens.transform.SetPositionAndRotation(centre-Vector3.forward*reach,Quaternion.identity);
            mirror.transform.SetPositionAndRotation(lens.transform.position,lens.transform.rotation);
            middle=Size/2;
            inside=middle+Mathf.FloorToInt(projectedRadius);
            outside=middle+Mathf.CeilToInt(3*projectedRadius);
            camera.Cutaway(yard,null,watch:true);
            var opening=rig.PlantAperture;
            Check(opening.w>0 && rig.Apertures==0 && !camera.Cuts(yard),
                "The visible lead lost its foliage window or gained an equipment pick.");
            Draw(lens,yard,.5f*reach,true,0,false);
            Draw(lens,yard,reach+extent,false,0,false);
            Draw(mirror,yard,.5f*reach,false,0,false);
            camera.Cutaway(yard,new HashSet<int>());
            Check(rig.PlantAperture==opening,"An idle player lost the visible lead.");
            camera.Cutaway(yard,selection);
            Check(rig.PlantAperture.w>0 && rig.PlantAperture!=opening,"The lead displaced a selected worker.");
            camera.Cutaway(yard,selection,watch:true);
            Check(rig.PlantAperture==opening,"Watch used a private selection instead of the current lead.");
            selection.Add(lead.Id);
            camera.Cutaway(yard,selection);
            Check(rig.PlantAperture==Vector4.zero,"An unfocused group inferred a single subject.");
            lens.transform.rotation=Quaternion.Euler(0,180,0);
            camera.Cutaway(yard,null,watch:true);
            Check(rig.PlantAperture==Vector4.zero,"An offscreen lead cut the canopy.");
            lens.transform.rotation=Quaternion.identity;
            var opposite=yard.WithEvents(Array.Empty<BattleEvent>());
            opposite.SwitchPairedViewer(1);
            Observe(opposite);
            camera.Cutaway(opposite,null,watch:true);
            Check(rig.PlantAperture==Vector4.zero,"A seat inherited another seat's idle lead.");
            camera.Cutaway(yard,null,watch:true);
            Check(rig.PlantAperture==Vector4.zero,"A prior report reopened its window.");
            var visitor=new Contact { Id=5,Kind=Hull.Lead,Seat=1,Health=10,X=x+2000,Y=actor.Y };
            var all=DuelView.EditorAudience(RidgeRoster.Pair(Side.FarShore,Side.Custodians,false),
                0,new[]{visitor,lead});
            Observe(all);
            camera.Cutaway(all,null,watch:true);
            Check(rig.PlantAperture==opening,"All-seats Watch lost the nearest named marker.");
            lens.transform.position+=Vector3.right*2;
            camera.Cutaway(all,null,watch:true);
            Check(rig.PlantAperture.w>0 && rig.PlantAperture!=opening && Mathf.Abs(rig.PlantAperture.x)<.001f,
                "All-seats Watch used a fixed seat after panning.");
            camera.Cutaway(all,selection);
            Check(rig.PlantAperture==Vector4.zero,"An audience report granted a player aperture.");

            // Holdout away from any HQ, with no lead or follow. A worker
            // needs a current direct submission even on an empty command
            // selection. The plant behind it and the mirror stay intact.
            using var company=new RidgeCompany((_,_,_)=>{},false);
            camera.BindCompany(company);
            void ProjectCrew(DuelView report)
            {
                Observe(report);
                company.InspectionFrame++;
                company.Begin(lens,mirror,motion.Frame);
                foreach(var member in motion.Groups.Company)
                {
                    var body=motion[member.Id];
                    company.Add(new RidgeActorKey(report,member),body.Position,body.Rotation,
                        body.Travel,body.Weight,default,snapshot:map.Scale);
                }
                company.Draw();
                camera.Cutaway(report,null,watch:true);
            }
            Observe(lone);
            centre=motion[actor.Id].Position+Vector3.up*motion[actor.Id].Height;
            var angle=Quaternion.Euler(26,57,0);
            lens.transform.SetPositionAndRotation(centre-angle*Vector3.forward*reach,angle);
            mirror.transform.SetPositionAndRotation(lens.transform.position,angle);
            ProjectCrew(lone);
            Check(rig.CrewCount==1 && rig.PlantAperture==Vector4.zero && !camera.Cuts(lone),
                "An unselected worker needs a direct foliage cut without granting a pick.");
            Draw(lens,lone,.5f*reach,true,0,false);
            Draw(lens,lone,reach+extent,false,0,false);
            Draw(mirror,lone,.5f*reach,false,0,false);
            Check(Array.TrueForAll(Shader.GetGlobalVectorArray(Crew),v=>v==Vector4.zero),
                "Unbound lens retained crew positions.");
            camera.Cutaway(lone,new HashSet<int>());
            Check(rig.CrewCount==1,"Idle seat lost its worker.");
            camera.Cutaway(lone,new HashSet<int>{actor.Id});
            Check(rig.CrewCount==0 && rig.PlantAperture.w>0,"Selected subject used two slots.");
            // Free zoom through a foreground fir. Test a shoulder beyond
            // the incidental core and feather, then the same curtain behind
            // the walker, the mirror and another seat at the identical pose.
            var eye=lens.transform.position;
            int savedInside=inside,savedOutside=outside;
            float shoulder=.15f*Size;
            float closeRange=Mathf.Max(motion[actor.Id].Height,motion[actor.Id].Radius)*
                RidgeSelection.FocalPixels(lens)/shoulder;
            lens.transform.position=centre-angle*Vector3.forward*closeRange;
            mirror.transform.position=lens.transform.position;
            inside=middle+Mathf.FloorToInt(shoulder);
            outside=Size-2;
            ProjectCrew(lone);
            Check(rig.CrewCount==1 && camera.FocusId==0 && rig.PlantAperture.w==0 && !camera.Cuts(lone),
                "Manual inspection changed focus or picking.");
            Draw(lens,lone,.5f*closeRange,true,0,false);
            Draw(lens,lone,closeRange+extent,false,0,false);
            Draw(mirror,lone,.5f*closeRange,false,0,false);
            ProjectCrew(rival);
            Check(rig.CrewCount==0,"Rival seat inherited another crew.");
            Draw(lens,rival,.5f*closeRange,false,0,false);
            lens.transform.position=mirror.transform.position=eye;
            inside=savedInside;
            outside=savedOutside;
            ProjectCrew(full);
            Check(rig.CrewCount==ViewRig.CrewLimit,"A crowded view exceeded or undershot its crew budget.");
            // Fill the angular budget before the selected pair. A passer-by
            // must yield to the off-centre member only on the player's lens.
            var crowd=new Contact[ViewRig.CrewLimit+1];
            for(int i=0;i<crowd.Length;i++) crowd[i]=Worker(i+1,i==crowd.Length-1 ? 2000 : 0);
            var crowded=new DuelView { Map=Arena.Ridge,Layout=map,Units=crowd }.PairedView();
            ProjectCrew(crowded);
            var pair=new HashSet<int>{crowd[0].Id,crowd[crowd.Length-1].Id};
            bool IncludesFlank()
            {
                var body=motion[crowd[crowd.Length-1].Id];
                var point=lens.worldToCameraMatrix.MultiplyPoint3x4(body.Position+Vector3.up*body.Height);
                var slots=(Vector4[])typeof(ViewRig).GetField("plantCrew",instance)!.GetValue(rig)!;
                return Array.Exists(slots,w=>w.w>0 && Mathf.Abs(w.x+point.x/point.z)<.0001f);
            }
            Check(!IncludesFlank(),"Crowd control did not fill the crew bank.");
            camera.Cutaway(crowded,pair);
            Check(rig.CrewCount==ViewRig.CrewLimit && IncludesFlank() && rig.Apertures==0,
                "Selected group lost a foreground cut to unselected crew.");
            camera.Cutaway(crowded,pair,watch:true);
            Check(!IncludesFlank(),"Watch borrowed another viewer's selection priority.");
            company.Clear();
            camera.Cutaway(crowded,null,watch:true);
            Check(rig.CrewCount==0,"Missing colour submission kept crew windows.");
            ProjectCrew(lone);
            camera.Cutaway(null,null,watch:true);
            Check(rig.CrewCount==0,"An absent match inherited the prior frame.");

            // A rear service lane is hidden by the founding roof even with
            // no trees. Reverse only the initial bearing, never the controls,
            // the inspection zoom, or a view belonging to another seat.
            lens.fieldOfView=39;
            lens.aspect=16f/9;
            var roster=RidgeRoster.Pair(Side.FarShore,Side.Custodians,false);
            RidgeCamera.ReturnView Opening(bool audience,int sign,int owner=0)
            {
                var house=new Contact { Id=RidgeHomestead.OpeningId(0,0)+RidgeCapacity.PairedSeats,
                    Kind=Hull.Base,X=x,Y=map.MainY,Health=10 };
                var hand=Worker(RidgeHomestead.OpeningId(owner,1),0);
                hand.Y=house.Y+sign*(map.Scale.Site(Hull.Base).HalfY+2*RidgeLayout.Clearance);
                hand.Seat=owner;
                var actors=new[]{house,hand};
                var report=audience ? DuelView.EditorAudience(roster,0,actors) :
                    new DuelView { Map=Arena.Ridge,Layout=map,Units=actors }.WithRoster(roster);
                motion.Clear();
                Observe(report);
                camera.Start(report,audience,audience ? (house.X,house.Y) : null);
                return new RidgeCamera.ReturnView(camera);
            }
            var frontYard=Opening(true,1);
            var rearYard=Opening(true,-1);
            Check(frontYard.Yaw==0 && rearYard.Yaw==180 && frontYard.Range==rearYard.Range &&
                frontYard.Pitch==rearYard.Pitch && frontYard.Centre==rearYard.Centre,
                "Watch lost the working face or changed the command framing.");
            camera.Orbit(-37);
            camera.SurveyFocus(x,map.MainY,direct:true);
            Check(new RidgeCamera.ReturnView(camera).Yaw==rearYard.Yaw-37,"Returning to the yard undid a player orbit.");
            camera.Orbit(-143);
            camera.SurveyHome(0,x,map.MainY);
            camera.Advance(2);
            Check(new RidgeCamera.ReturnView(camera).Yaw==rearYard.Yaw,
                "The explicit Base action inherited a bearing blocked by the HQ.");
            Check(Opening(false,-1).Yaw==180 && Opening(false,1).Yaw==0 &&
                Opening(false,-1,1).Yaw==0 && Opening(true,-1,1).Yaw==0,
                "An opening ignored its own workers or followed another seat's workers.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test, NUnit.Framework.Explicit("Requires offscreen Metal")]
#endif
        public static void VerifyGraphics()
        {
            Check(SystemInfo.graphicsDeviceType==GraphicsDeviceType.Metal && SystemInfo.supportsAsyncGPUReadback,
                "Requires offscreen Metal and GPU readback.");
            var prior=RenderTexture.active;
            bool asynchronous=ShaderUtil.allowAsyncCompilation;
            int saved=Shader.GetGlobalInteger(Count);
            var data=Shader.GetGlobalTexture(Data);
            var plants=Shader.GetGlobalVector(Plants);
            var clearance=Shader.GetGlobalVector(Clearance);
            var crew=Shader.GetGlobalVectorArray(Crew);
            int crewCount=Shader.GetGlobalInteger(CrewCount);
            var crewBounds=Shader.GetGlobalVector(CrewBounds);
            var root=new GameObject("Command aperture test");
            var target=RenderTexture.GetTemporary(Size,Size,24,RenderTextureFormat.ARGBFloat,RenderTextureReadWrite.Linear);
            var surface=new Material(Resources.Load<Shader>("Valley/ValleySurface"));
            Camera Lens(string name)
            {
                var camera=new GameObject(name).AddComponent<Camera>();
                camera.transform.SetParent(root.transform,false);
                camera.enabled=false;
                camera.targetTexture=target;
                camera.aspect=1;
                return camera;
            }
            try
            {
                ShaderUtil.allowAsyncCompilation=false;
                Shader.SetGlobalInteger(Count,0);
                Shader.SetGlobalTexture(Data,null);
                Shader.SetGlobalVector(Plants,Vector4.zero);
                Shader.SetGlobalInteger(CrewCount,0);
                Shader.SetGlobalVector(CrewBounds,Vector4.zero);
                VerifyIndex();
                surface.SetFloat("_Surface",2);
                Exercise(Lens("Command"),Lens("River mirror"),target,surface,Resources.GetBuiltinResource<Mesh>("Quad.fbx"));
                Debug.Log($"RIDGE APERTURE passed picking, foliage, bark, forward, depth, normals, mirror, resets and {RidgeCapacity.Render.Apertures} selections plus overflow.");
            }
            finally
            {
                Shader.SetGlobalTexture(Data,data);
                Shader.SetGlobalInteger(Count,saved);
                Shader.SetGlobalVector(Plants,plants);
                Shader.SetGlobalVector(Clearance,clearance);
                if(crew!=null && crew.Length>0) Shader.SetGlobalVectorArray(Crew,crew);
                Shader.SetGlobalVector(CrewBounds,crewBounds);
                Shader.SetGlobalInteger(CrewCount,crewCount);
                ShaderUtil.allowAsyncCompilation=asynchronous;
                RenderTexture.active=prior;
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(surface);
                RenderTexture.ReleaseTemporary(target);
            }
        }
    }
}
