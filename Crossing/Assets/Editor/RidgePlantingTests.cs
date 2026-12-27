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

        // Real growth under the two new shoulders. Place a known dock
        // and depot only in the supplied view. The same rooted matrices
        // must survive a change of viewer without phantom shadow casters.
        private static void RelayCover(RidgeMap chart,ValleyMesh growth,Material surface,Plane[] box)
        {
            var (report,dock,_)=ValleyMeshDataTests.TidalFixture(0,0);
            report.Layout=chart;
            dock.X=-218950; dock.Y=-439000;
            var depot=new Contact { Id=22,Seat=0,Kind=Hull.Depot,Health=1,WorldScale=true,X=-208000,Y=-418000 };
            var quay=RidgeSiting.Site(chart,dock.Id,dock.Seat,Hull.Dock,dock.X,dock.Y,dock.Heading);
            var pad=new RidgeSite(depot);
            Check(chart.Fits(quay) && chart.WithSites(new[]{quay}).Fits(pad),
                "The loading pair is no longer legal on the relay shelf.");
            Check(ValleyScene.InstalledApron(report,dock,out var site),"Missing relay apron.");
            Check(RidgeFootingCuts.TryService(chart,site,out float reach,out float bend),"Missing relay drive.");
            var sill=site.At(-site.Pier.DryLength);
            var start=RidgeField.World(sill.X,sill.Y,chart.Station);
            bool Lane(Vector3 p)
            {
                float d=start.z-p.z;
                float margin=2*RidgePlanting.WindMargin;
                float half=RidgeSettlements.DriveHalfWidth;
                if (d<half || d>reach) return false;
                float t=Mathf.InverseLerp(half,reach,d);
                return Mathf.Abs(p.x-start.x-bend*t*t*(3-2*t))<=half-margin;
            }
            var centre=RidgeField.World(pad.X,pad.Y,chart.Station);
            bool Inside(Vector3 p)=>Mathf.Abs(p.x-centre.x)<pad.HalfX*.001f &&
                Mathf.Abs(p.z-centre.z)<pad.HalfY*.001f;
            var root=new GameObject("Foreland relay cover");
            try
            {
                var waterfront=root.AddComponent<RidgeWaterfront>();
                var field=new RidgePlanting(surface,8);
                field.Add(growth,root.transform);
                var eye=centre+Vector3.up*20;
                HashSet<Vector3> Read(bool close)
                {
                    var spots=new HashSet<Vector3>();
                    field.Inspect(eye,close ? 100 : .0001f,box,(settings,mesh,poses,first,count)=>{
                        Check(settings.receiveShadows &&
                            settings.shadowCastingMode==(close ? ShadowCastingMode.On : ShadowCastingMode.Off),
                            "A low relay bed lost its close caster or cast from the distant tier.");
                        for (int i=first;i<first+count;i++) spots.Add(poses[i].GetColumn(3));
                    });
                    return spots;
                }
                var open=Read(true);
                Check(open.Any(Lane) && open.Any(Inside),"Missing public plants in the relay control.");
                waterfront.ObserveStrand(chart,report,field);
                var approach=Read(true);
                Check(!approach.Any(Lane) && approach.Any(Inside) && approach.IsProperSubsetOf(open),
                    "Dock missed the drive or hid the unreported depot.");
                report.Units=new[]{dock,depot};
                waterfront.ObserveStrand(chart,report,field);
                var built=Read(true);
                Check(!built.Any(Inside) && built.Count>0 && built.IsProperSubsetOf(approach) &&
                    built.SetEquals(Read(false)),"The occupied shelf leaked or lost plants at a tier change.");
                waterfront.ObserveStrand(chart,null,field);
                Check(open.SetEquals(Read(true)),"Hidden construction persisted in the public shoulder.");
                Debug.Log($"Relay cover {chart.Code} public={open.Count} dock={approach.Count} depot={built.Count}");
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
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
            var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,survey:map,freePlacement:false);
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
                var codec=typeof(DuelLink).Assembly.GetType("Crossing.DuelWire",true)!;
                using var bytes=new System.IO.MemoryStream();
                using (var writer=new System.IO.BinaryWriter(bytes,System.Text.Encoding.UTF8,true))
                    codec.GetMethod("WriteView")!.Invoke(null,new object?[] {writer,seat,-1,null});
                bytes.Position=0;
                using var reader=new System.IO.BinaryReader(bytes);
                Check(reader.ReadByte()==(byte)codec.GetField("Playing")!.GetValue(null)!,
                    "Unexpected woodland packet.");
                var parsed=(DuelView)codec.GetMethod("ReadView")!.Invoke(null,
                    new object?[] {reader,null,seat.Layout.Scale})!;
                Check(bytes.Position==bytes.Length && parsed.Seat==seat.Seat &&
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
        }

        // The concrete edge used to receive low plants beyond the dry
        // hull. Exercise a real legal site with five staged stems, then
        // compare live, public probe and restored submissions in order.
        private static void CheckLoadingEdge(RidgeMap chart,Material leaves,string species)
        {
            var (report,dock,_)=ValleyMeshDataTests.TidalFixture(0,0);
            report.Layout=chart;
            // Headland survey, West #21 at the working quay.
            dock.X=-218950;
            dock.Y=-439000;
            Check(ValleyScene.InstalledApron(report,dock,out var site),"Missing West loading edge.");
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
            Check(RidgeFootingCuts.TryService(chart,site,out float reach,out float bend) &&
                  Mathf.Abs(bend)>.01f,"Missing west service curve.");
            // At half length a smoothstep turn has half the lateral
            // displacement. The old straight axis must keep its plants.
            Vector3 Midpoint(float across)
            {
                float d=.5f*(reach+RidgeSettlements.DriveHalfWidth);
                var p=site.At(-pier.DryLength-Mathf.RoundToInt(d*1000),Mathf.RoundToInt(across*1000));
                var world=RidgeField.World(p.X,p.Y,chart.Station);
                world.y=chart.Grade(p.X,p.Y)*.001f;
                return world;
            }
            var track=Midpoint(.5f*bend);
            var verge=Midpoint(0);
            Check(Mathf.Abs(bend)*.5f>RidgeSettlements.DriveHalfWidth+2*RidgePlanting.WindMargin,
                "The straight-axis negative control lies on the turn.");
            var root=new GameObject("Observed loading edge");
            var viewer=new GameObject("Loading edge observer");
            var camera=viewer.AddComponent<Camera>();
            var draws=new RidgePlanting.Submissions(leaves,leaves,false);
            try
            {
                camera.enabled=false;
                camera.aspect=1.8f;
                var centre=(outside+track)*.5f;
                camera.transform.position=centre+Vector3.up*24;
                camera.transform.LookAt(centre,Vector3.right);
                var waterfront=root.AddComponent<RidgeWaterfront>();
                var plants=new RidgePlanting(leaves,8);
                var tile=new ValleyMesh();
                foreach (var p in new[] { lip,brush,outside,track,verge })
                    tile.AddStand(species,Matrix4x4.Translate(p));
                plants.Add(tile,root.transform);
                const int all=31,boat=30,firm=20;
                int shown=0;
                bool publicPass=false;
                plants.InspectSubmission=(settings,mesh,poses,start,count)=>{
                    Check(settings.layer==(publicPass ? RidgePlanting.SurveyLayer : 8),
                        "Apron submissions mixed survey and viewer layers.");
                    for (int k=start;k<start+count;k++)
                    {
                        var p=poses[k].MultiplyPoint3x4(Vector3.zero);
                        int bit=p==lip ? 1 : p==brush ? 2 : p==outside ? 4 : p==track ? 8 : p==verge ? 16 : 0;
                        Check(bit!=0 && (shown&bit)==0,"An apron root moved or submitted twice.");
                        shown|=bit;
                    }
                };
                var origins=new[] { brush+Vector3.up,track+Vector3.up };
                void Expect(DuelView? audience,int expected)
                {
                    waterfront.ObserveStrand(chart,audience,plants);
                    shown=0;
                    draws.Begin(camera,false,false);
                    draws.AddGround(plants);
                    Check(shown==expected,$"Observed loading edge {shown}, expected {expected}.");
                    shown=0;
                    publicPass=true;
                    draws.Begin(camera,false,true);
                    draws.AddGround(plants);
                    draws.SubmitSurvey((1<<8)|(1<<RidgePlanting.SurveyLayer),origins);
                    Check(shown==all,"Public lighting lost plants under a private dock.");
                    publicPass=false;
                    shown=0;
                    draws.RestoreAndSubmitViewer();
                    Check(shown==expected,$"Restored loading edge {shown}, expected {expected}.");
                }
                Expect(null,all);
                dock.BuildTotal=10;
                dock.BuildTicks=6;
                Expect(report,boat);
                dock.BuildTicks=5;
                Expect(report,firm);
                Expect(report,firm);
                report.SwitchPairedViewer(1);
                Expect(report,boat);
                dock.BuildTicks=0;
                Expect(report,firm);
                dock.Seat=1;
                Expect(report,firm);
                dock.Seat=0;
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
            var tile=ValleyTerrain.Hinterland(false,true,chart).First();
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
            Check(chart.Flanks && !Supported(outside,chart.MainY) &&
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
            foreach (var tile in ValleyTerrain.Hinterland(false,true,chart))
            {
                Inspect(tile.Canopy);
                Inspect(tile.Stone);
            }
            Check(rear>0,"Tidal clipping erased the dry rear planting on "+chart.Code);
        }

        // A root in a gap between connected bodies used to pass the outer
        // rectangle check. Inspect the native posed bounds, including wind,
        // before any per-camera culling can hide an unsupported shoulder.
        private static void CheckEstuaryWoods(RidgeMap chart,Material foliage,Transform root,
            Func<string,(Bounds[] boxes,Vector3 factor)> native)
        {
            bool Fits(string key,Matrix4x4 m,int bank,int index)
            {
                var (bounds,factor)=native(key);
                var pose=RidgePlanting.PlantPose(m,factor);
                float left=float.PositiveInfinity,right=float.NegativeInfinity;
                float near=float.PositiveInfinity,far=float.NegativeInfinity;
                foreach (var b in bounds)
                for (int j=0;j<8;j++)
                {
                    var p=pose.MultiplyPoint3x4(b.center+Vector3.Scale(b.extents,
                        new Vector3((j&1)==0 ? -1:1,(j&2)==0 ? -1:1,(j&4)==0 ? -1:1)));
                    left=Math.Min(left,p.x); right=Math.Max(right,p.x);
                    near=Math.Min(near,p.z); far=Math.Max(far,p.z);
                }
                const float wind=RidgePlanting.WindMargin-.001f;
                foreach (var body in chart.GroveBodies(bank,index))
                {
                    float cx=(body.X-RidgeLayout.OriginX)*.001f,cz=(chart.MainY-body.Y)*.001f;
                    if (Math.Max(cx-left,right-cx)+wind<=body.Width*.001f &&
                        Math.Max(cz-near,far-cz)+wind<=body.Depth*.001f) return true;
                }
                return false;
            }
            for (int bank=0;bank<RidgeMap.Banks;bank++)
            {
                int parents=0,saplings=0,ferns=0,clusters=0,rejected=0;
                var forms=new HashSet<string>();
                int terminal=0;
                float span=Math.Max(chart.Margin,Math.Max(Math.Abs(chart.Top),chart.Bottom))*.002f;
                var box=GeometryUtility.CalculateFrustumPlanes(Matrix4x4.Ortho(-span,span,-span,span,-span,span));
                for (int id=0;id<chart.GroveCount;id++)
                {
                    var wood=new ValleyMesh();
                    var leaves=ValleyTerrain.Woodlot(chart,bank,id,wood);
                    var trunks=wood.Plants!;
                    var plants=leaves.Plants!;
                    Check(trunks is { Count:>0 } && plants is { Count:>0 },"Empty estuary wood.");
                    var again=new ValleyMesh();
                    var next=ValleyTerrain.Woodlot(chart.Survey,bank,id,again);
                    Check(trunks.SequenceEqual(again.Plants!) && plants.SequenceEqual(next.Plants!),
                        "A public stand changed on regeneration.");
                    var outer=chart.Grove(bank,id);
                    if (chart.GroveBodies(bank,id).Length>1) clusters++;
                    for (int i=0;i<trunks.Count;i++)
                    {
                        var (key,m)=trunks[i];
                        var (leaf,pose)=plants[i];
                        Check(leaf==key.Replace("Wood","Leaf") && pose.Equals(m) && Fits(key,m,bank,id),
                            "Wood and crown became separated.");
                        parents++;
                    }
                    foreach (var (key,m) in plants)
                    {
                        int x=RidgeLayout.OriginX+Mathf.RoundToInt(m.m03*1000);
                        int y=chart.MainY-Mathf.RoundToInt(m.m23*1000);
                        Check(m.determinant>0 && Mathf.RoundToInt(m.m13*1000)==chart.Grade(x,y)-65 &&
                            Fits(key,m,bank,id),$"Estuary {chart.Code} unsupported {key} at {x},{y}.");
                        Check(key is not ("Larch" or "LarchSlim" or "FirSlim"),
                            "Coarse conifer returned to a playable Estuary clearing.");
                        if (key is "LarchWide" or "FirWide" or "Fir")
                        {
                            forms.Add(key);
                            saplings++;
                        }
                        if (key=="NurseryGreen") ferns++;
                    }
                    var field=RidgePlanting.StandingGrove(foliage,chart);
                    field.Add(wood,root);
                    var first=trunks[0];
                    Check(field.TryTrunk(first.Item2.GetColumn(3),true,out var cut,out float height) &&
                        cut==(Vector3)first.Item2.GetColumn(3) && height>0,"Missing real clearing socket.");
                    // At the terminal tier the broadleaf proxy carries both
                    // trunk and leaves. Verify every actual planted pose still
                    // submits. This is not a claim about pixel coverage.
                    field.Add(leaves,root);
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
                    Check(submitted==plants.Count && casting==trunks.Count,
                        "Terminal tier lost or duplicated a woodlot crown or caster.");
                    // Moving the complete stand outside both frusta must
                    // still avoid every distant submission, including shade.
                    var away=(Plane[])box.Clone();
                    away[0]=new Plane(Vector3.right,-span*3);
                    field.Inspect(Vector3.up*span,.0001f,away,(_,_,_,_,count)=>
                        Check(count==0,"A remote grove stayed resident as a distant caster."));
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
                        var bad=first.Item2;
                        bad.m03=(x-RidgeLayout.OriginX)*.001f;
                        bad.m23=(chart.MainY-y)*.001f;
                        Check(!Fits(first.Item1,bad,bank,id),"Accepted a tree in an open inlet.");
                        rejected++;
                    }
                }
                Check(parents>0 && forms.Count>1 && ferns>0 && clusters>0 && rejected>0,
                    "Missing mixed canopy, understory or open inlet on "+chart.Code);
                Debug.Log($"Estuary {chart.Code}/{bank} clusters={clusters} parents={parents} "+
                    $"saplings={saplings} forms={forms.Count} ferns={ferns} terminal={terminal} invalidCorners={rejected}");
            }
        }

        // Stage alternating reserved and open strips in the same two-texel
        // road mask used for seeded-field tests. Identify the verge's deeper
        // woodland sockets separately from the crop and garden rows.
        private static void CheckReturnGrowth(RidgeMap chart)
        {
            // A bend must protect both ends and the moving crown, while
            // leaving the unused corners of the old road rectangle free.
            int span=RidgeCoast.DockHalf,x=RidgeLayout.OriginX+chart.LandMargin,y=chart.MainY;
            var diagonal=(x-span,y-span,x+span,y+span);
            int gap=Mathf.CeilToInt(ValleyTerrain.StrandRadius*1000);
            int edge=Mathf.CeilToInt(1000*ValleyTerrain.ServiceRoadHalfWidth(chart,chart.LandMargin*.001f,0));
            Check(ValleyTerrain.OnServiceLane(chart,diagonal,x,y,0) &&
                ValleyTerrain.OnServiceLane(chart,diagonal,x+span,y+span,gap) &&
                !ValleyTerrain.OnServiceLane(chart,diagonal,x+span,y-span,gap) &&
                !ValleyTerrain.OnServiceLane(chart,(x-span,y,x+span,y),x,y+edge+gap/2,0) &&
                ValleyTerrain.OnServiceLane(chart,(x-span,y,x+span,y),x,y+edge+gap/2,gap),
                "Return lane retained its bounding box or lost crown clearance.");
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
            // Put a single short lane through a known return tree. Pruning
            // one group must not reseed the later roots on either bank.
            var baseLine=new ValleyMesh();
            var lanes=new List<(int X,int Y,int U,int V)>();
            ValleyTerrain.PlantShore(chart,coast,baseLine,lanes);
            var canopy=baseLine.Plants!.Where(tree=>tree.Item1 is "FirWide" or "LarchWide")
                .Where(tree=>chart.MainY-tree.Item2.m23*1000>coast.ShelfTop+RidgeCoast.Slope)
                .Where(tree=>Mathf.Abs(tree.Item2.m03*1000)>coast.SideStart).ToList();
            Check(canopy.Count>1,"Missing seeded return controls.");
            var witness=canopy[0].Item2;
            int sx=RidgeLayout.OriginX+Mathf.RoundToInt(witness.m03*1000);
            int sy=chart.MainY-Mathf.RoundToInt(witness.m23*1000);
            lanes.Add((sx-gap,sy-gap,sx+gap,sy+gap));
            var pruned=new ValleyMesh();
            ValleyTerrain.PlantShore(chart,coast,pruned,lanes);
            var seen=pruned.Plants!.ToHashSet();
            Check(!seen.Contains(canopy[0]),"A mature tree remained on the drive.");
            int clear=0;
            foreach (var tree in canopy)
            {
                var pose=tree.Item2;
                if (Mathf.Abs(pose.m03-witness.m03)<span*.001f && Mathf.Abs(pose.m23-witness.m23)<span*.001f) continue;
                Check(seen.Contains(tree),"Ground variation outside a service clearing changed a later tree.");
                clear++;
            }
            Check(clear>0,"The road control covered the whole wood.");
            Debug.Log($"Return growth {chart.Code} west={herbs[0]} east={herbs[1]}");
        }

        private static void CheckEstuaryMantle(RidgeMap chart,ValleyMesh extras,float ceiling,
            Func<string,(Bounds[] boxes,Vector3 factor)> native)
        {
            const int width=1024,south=128;
            int rows=south+(chart.NorthEnd+RidgeMap.MaxStation+RidgeCoast.Apron)/500+16;
            var mask=new byte[width*rows];
            for (int row=0;row<rows;row++)
                if ((row&8)!=0) Array.Fill(mask,byte.MaxValue,row*width,width);
            // Cross both banks with one additional straight distance field.
            // Its northern reach is beyond the old shelf on a wide board,
            // where a blanket radial exclusion once lost the whole verge.
            float lane=(chart.LandMargin-RidgeCoast.DockHalf-RidgeCoast.DryLength)*.001f;
            for (int col=0;col<width;col++)
            {
                float d=Math.Abs(Math.Abs((col+.5f-width/2)*.5f)-lane);
                if (d>=8) continue;
                for (int row=0;row<rows;row++)
                    mask[row*width+col]=(byte)Mathf.RoundToInt(255*d/8);
            }
            var floor=ValleyTerrain.Verges(chart,mask,width,south,default);
            var counts=new int[RidgeMap.Banks];
            var sedges=new int[RidgeMap.Banks];
            var shoulders=new int[RidgeMap.Banks];
            int flowers=0;
            foreach (var (key,m) in floor.Plants!)
            {
                int x=RidgeLayout.OriginX+Mathf.RoundToInt(m.m03*1000);
                int y=chart.MainY-Mathf.RoundToInt(m.m23*1000);
                int sink=chart.Grade(x,y)-Mathf.RoundToInt(m.m13*1000);
                if (sink!=44 && sink!=26) continue;
                int bank=x<RidgeLayout.OriginX ? 0 : 1;
                int strip=south+Mathf.FloorToInt((chart.MainY-y)*.002f);
                float distance=Math.Abs(Math.Abs(m.m03)-lane);
                int column=width/2+Mathf.FloorToInt((x-RidgeLayout.OriginX)*.002f);
                if (mask[strip*width+column]==0 || m.determinant<=0 ||
                    key is not ("NurseryGreen" or "NurseryBloom" or "FieldBarley" or "StrandSedge"))
                    throw new InvalidOperationException($"Invalid mantle {key} over the reserve at {x},{y}.");
                float edge=distance-ValleyTerrain.ServiceRoadHalfWidth(chart,m.m03,m.m23);
                if (sink==44 && edge<3 && RidgeLayout.SouthY-y>RidgeMap.ShelfEntry)
                {
                    shoulders[bank]++;
                    if (key=="NurseryBloom") flowers++;
                }
                int gap=int.MaxValue;
                for (int id=0;id<chart.GroveCount;id++)
                foreach (var body in chart.GroveBodies(bank,id))
                    gap=Math.Min(gap,Math.Max(Math.Abs(x-body.X)-body.Width,Math.Abs(y-body.Y)-body.Depth));
                var (bounds,factor)=native(key);
                var pose=RidgePlanting.PlantPose(m,factor);
                foreach (var b in bounds)
                for (int j=0;j<8;j++)
                {
                    var p=pose.MultiplyVector(b.center+Vector3.Scale(b.extents,
                        new Vector3((j&1)==0 ? -1:1,(j&2)==0 ? -1:1,(j&4)==0 ? -1:1)));
                    float radius=new Vector2(p.x,p.z).magnitude+RidgePlanting.WindMargin;
                    // Allow half an R8 step in the independently measured
                    // analytic lane distance. Include tilt and wind.
                    if (radius>gap*.001f+.001f || p.y>ceiling+.001f ||
                        edge-radius<.5f-4f/255-.001f)
                        throw new InvalidOperationException($"Mantle {key} entered a clearing or overtopped a patrol at {x},{y}.");
                }
                if (sink==26 && key=="StrandSedge") sedges[bank]++;
                if (sink==44)
                {
                    extras.AddStand(key,m);
                    counts[bank]++;
                }
            }
            foreach (var n in counts) Check(n>0,"Missing public mantle on "+chart.Code);
            foreach (var n in sedges) Check(n>0,"All inland field runs lost their sedge on "+chart.Code);
            foreach (var n in shoulders) Check(n>0,"Empty public road shoulder on "+chart.Code);
            Check(flowers>0,"No flowering margin on either bank of "+chart.Code);
            Debug.Log($"Field mantle {chart.Code} on alternate strips west={counts[0]} east={counts[1]} "+
                $"field sedges={sedges[0]}/{sedges[1]} shoulders={shoulders[0]}/{shoulders[1]} blooms={flowers}.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void SurveyWoodlotsKeepTheirGroundAndCover()
        {
            CheckShelter();
            var feeder=RidgeMap.Generate(68231,false).WithFrontier(true,true).WithWilds();
            var survey=feeder.WithCoast();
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
                var shore=survey.WithCapes().AtScale().WithSites(Array.Empty<RidgeSite>());
                var scrub=new ValleyMesh();
                ValleyTerrain.Riparian(shore,shore.Coast!,scrub);
                int herbs=0,trees=0;
                float highHerb=0;
                foreach (var (key,m) in scrub.Plants!)
                {
                    if (key is "FirWide" or "LarchWide") { trees++;continue; }
                    herbs++;
                    int x=RidgeLayout.OriginX+Mathf.RoundToInt(1000*m.m03);
                    int y=shore.MainY-Mathf.RoundToInt(1000*m.m23);
                    float top=Height(key,m.m11);
                    highHerb=Math.Max(highHerb,top);
                    Check(top>0 && top<stock && Mathf.RoundToInt(1000*m.m13)==shore.Grade(x,y)-44,
                        $"Unrooted or oversized {key} at {x},{y}, rise {top} m.");
                }
                Check(herbs>0 && trees>0 && highHerb>stock*.5f,"Missing low cover or young trees.");
                Debug.Log($"Riparian {shore.Code} herbs={herbs} trees={trees} tallest={highHerb:F3}m.");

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
                bool Fits(string key,Matrix4x4 m,int seat,int index,RidgeMap? chart,out Vector3 corner)
                {
                    var layout=chart??map;
                    var g=layout.Grove(seat,index);
                    var (bounds,factor)=Native(key);
                    var pose=RidgePlanting.PlantPose(m,factor);
                    foreach (var box0 in bounds)
                    for (int j=0;j<8;j++)
                    {
                        var p=pose.MultiplyPoint3x4(box0.center+Vector3.Scale(box0.extents,
                            new Vector3((j&1)==0 ? -1:1,(j&2)==0 ? -1:1,(j&4)==0 ? -1:1)));
                        float dx=Mathf.Abs(p.x-.001f*(g.X-RidgeLayout.OriginX));
                        float dz=Mathf.Abs(p.z-.001f*(layout.MainY-g.Y));
                        if (Mathf.Min(g.Width*.001f-dx,g.Depth*.001f-dz)<RidgePlanting.WindMargin-.001f)
                        {
                            corner=p;
                            return false;
                        }
                    }
                    corner=default;
                    return true;
                }
                void Inside(string key,Matrix4x4 m,int seat,int index,RidgeMap? chart=null)
                {
                    if (!Fits(key,m,seat,index,chart,out var corner))
                        throw new InvalidOperationException($"{key} crossed grove {seat}/{index} at {corner}.");
                }
                // Pin the authoring target from actual native submissions.
                // E-cross and E-toe share both heights and depths. Keep the
                // cost comparison below at the original single viewpoint.
                void Leaders(ValleyMesh leaves,string pine,float x,string label)
                {
                    var field=new RidgePlanting(surface,8);
                    field.Add(leaves,root.transform);
                    var lods=RidgeKit.RequirePrefab(pine).GetComponent<LODGroup>().GetLODs();
                    var meshes=Array.ConvertAll(lods,l=>l.renderers[0].GetComponent<MeshFilter>().sharedMesh);
                    void Read(Vector3 eye,string distance)
                    {
                        eye.x=x;
                        var counts=new int[meshes.Length];
                        int level=-1;
                        var tallest=Matrix4x4.zero;
                        field.Inspect(eye,projection,box,(_,mesh,poses,start,count)=>{
                            int tier=Array.IndexOf(meshes,mesh);
                            if (tier<0) return;
                            counts[tier]+=count;
                            for (int j=start;j<start+count;j++)
                                if (poses[j].GetColumn(1).sqrMagnitude>tallest.GetColumn(1).sqrMagnitude)
                                {
                                    tallest=poses[j];
                                    level=tier;
                                }
                        });
                        Check(level>=0,label+" did not submit a native conifer.");
                        Debug.Log($"{label}-{distance} {pine} levels={string.Join(",",counts)} leader={level} "+
                            $"position={tallest.GetColumn(3):F6} rotation={tallest.rotation:F6} scale={tallest.lossyScale:F6}");
                    }
                    Read(near,"low");
                    Read(command,"cmd");
                }
                string Cost(ValleyMesh leaves,ValleyMesh wood,Vector3? lowEye=null,Vector3? highEye=null)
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
                    return At(lowEye??near)+" "+At(highEye??command);
                }

                // C2376D5A. The first cut shoulder west of the working
                // quay formerly received no low plants. Check the actual
                // pilot window independently of the contour loop.
                var shoulder=new ValleyMesh();
                bool nearLip=false,backshore=false;
                foreach (var (key,m) in scrub.Plants!)
                {
                    if (m.m03< -260 || m.m03> -243 || m.m23<439 || m.m23>449) continue;
                    int x=RidgeLayout.OriginX+Mathf.RoundToInt(m.m03*1000);
                    int y=shore.MainY-Mathf.RoundToInt(m.m23*1000);
                    Check(key is "NurseryGreen" or "StrandSedge","Tall stem on the service shoulder.");
                    var (boxes,factor)=Native(key);
                    foreach (var bounds in boxes)
                    {
                        float rx=Math.Max(Math.Abs(bounds.min.x),Math.Abs(bounds.max.x))*factor.x*m.GetColumn(0).magnitude;
                        float rz=Math.Max(Math.Abs(bounds.min.z),Math.Abs(bounds.max.z))*factor.z*m.GetColumn(2).magnitude;
                        float radius=Mathf.Sqrt(rx*rx+rz*rz)+RidgePlanting.WindMargin;
                        int dry=Mathf.FloorToInt(1000*(radius+2*ValleyTerrain.StrandRadius));
                        Check(radius<=ValleyTerrain.StrandRadius+.001f && shore.Coast!.Dry(x,y,dry,dry),
                            $"Wet or oversized return tuft at {x},{y}.");
                    }
                    nearLip|=m.m23>445;
                    backshore|=m.m23<444;
                    shoulder.AddStand(key,m);
                }
                Check(nearLip && backshore,"Missing low-to-deep cover on the first cut return.");

                // The C2376D5A working-quay survey left a bare shelf between
                // the two windward stands and the strand. Count actual roots
                // there independently of the flora generator's clipped runs.
                var edgePlants=new ValleyMesh();
                foreach (var (key,m) in scrub.Plants!)
                {
                    if (m.m03< -230 || m.m03> -195 || m.m23<390 || m.m23>416) continue;
                    Check(key is "NurseryGreen" or "NurseryBloom" or "StrandSedge",
                        $"Unexpected tree on the open shelf at {m.GetColumn(3)}.");
                    int x=RidgeLayout.OriginX+Mathf.RoundToInt(m.m03*1000);
                    int y=shore.MainY-Mathf.RoundToInt(m.m23*1000);
                    Check(shore.Coast!.Dry(x,y,RidgeCoast.ServiceDistance,RidgeCoast.ServiceDistance),
                        $"Shelf plant reached the working beach at {x},{y}.");
                    edgePlants.AddStand(key,m);
                }
                int fringe=edgePlants.Plants?.Count??0;
                Check(fringe>0,"West exposed shelf still has no low cover.");
                var bough=new Vector3(-207.559f,8.65f,403.569f);
                var standEye=new Vector3(-215.932f,18.397f,417.681f);
                var rootBeds=new ValleyMesh();
                foreach (int id in new[] { 16,17 })
                {
                    var wood=new ValleyMesh();
                    var open=ValleyTerrain.WoodlotSites(shore,0,id,wood,0);
                    var timber=new ValleyMesh();
                    var canopies=ValleyTerrain.Woodlot(shore,0,id,timber);
                    var growth=canopies.Plants!;
                    // Neighbouring crowns can collect at the boundary. A
                    // tree must never follow its neighbour across the cut,
                    // or detach from the socket used by the felling effect.
                    var stems=timber.Plants!;
                    var prior=wood.Plants!;
                    Check(prior.Count==stems.Count,"A clearing socket disappeared.");
                    for (int i=0;i<prior.Count;i++)
                    {
                        var (name,m)=stems[i];
                        Check(name==prior[i].Item1 && m.GetColumn(3).Equals(prior[i].Item2.GetColumn(3))
                            && growth[i].Item2.Equals(m),"Lost a paired crown or moved a cutting target.");
                        Inside(name,m,0,id,shore);
                    }
                    int original=open.Leaves.Plants!.Count;
                    int moved=0,fixedLeaders=0;
                    for (int i=0;i<original;i++)
                    {
                        var (name,m)=growth[i];
                        var (species,pose)=open.Leaves.Plants[i];
                        Check(name==species && m.determinant>0,"Replaced a sheltered crown or inverted a pose.");
                        Inside(name,m,0,id,shore);
                        int x=RidgeLayout.OriginX+Mathf.RoundToInt(m.m03*1000);
                        int y=shore.MainY-Mathf.RoundToInt(m.m23*1000);
                        Check(Mathf.Abs(m.m13-(shore.Grade(x,y)-65)*.001f)<.001f,
                            "A sheltered plant lost contact with the slope.");
                        if (name!=open.Pine) continue;
                        if (m.GetColumn(3).Equals(pose.GetColumn(3))) fixedLeaders++;
                        else moved++;
                    }
                    Check(moved>0 && fixedLeaders>0,"Uniform scatter or wholesale displacement of a grove.");
                    Debug.Log($"Grove {shore.Code}/{id} shifted={moved} retained={fixedLeaders} "+
                        $"sites/batches/triangles (bough stand) {Cost(open.Leaves,wood,bough,standEye)} -> "+
                        Cost(canopies,timber,bough,standEye));
                    bool fallen=false;
                    int bed=0;
                    float shortest=float.PositiveInfinity,tallest=0;
                    for (int i=original;i<growth.Count;i++)
                    {
                        var (key,m)=growth[i];
                        Inside(key,m,0,id,shore);
                        float Ground(Vector3 p)=>shore.Grade(RidgeLayout.OriginX+Mathf.RoundToInt(1000*p.x),
                            shore.MainY-Mathf.RoundToInt(1000*p.z))*.001f;
                        var foot=m.MultiplyPoint3x4(Vector3.zero);
                        Check(Mathf.Abs(Ground(foot)-foot.y-.065f)<.001f,$"Unrooted {key} on lot {id}.");
                        var tip=m.MultiplyPoint3x4(Vector3.up*Height(key,1));
                        var axis=m.GetColumn(1).normalized;
                        if (key=="NurseryGreen")
                        {
                            Check(0<tip.y-foot.y && tip.y-foot.y<stock,"Oversized root bed.");
                            bed++;
                            rootBeds.AddStand(key,m);
                        }
                        else if (Math.Abs(axis.y)<.35f)
                        {
                            // Reject the old axis-aligned pair and a free
                            // end floating farther than two root depths.
                            Check(Math.Abs(axis.z)>.1f && Math.Abs(tip.y-Ground(tip))<=2*.065f,
                                $"Unsettled windfall on lot {id} at {tip}.");
                            fallen=true;
                        }
                        else if (axis.y>.9f)
                        {
                            shortest=Math.Min(shortest,tip.y-foot.y);
                            tallest=Math.Max(tallest,tip.y-foot.y);
                        }
                        edgePlants.AddStand(key,m);
                    }
                    Check(fallen && tallest>2*shortest,$"Missing windfall or age spread on west lot {id}.");
                    Check(bed>0,$"Bare bole on west lot {id}.");
                    Debug.Log($"Root bed {shore.Code}/{id} pine={open.Pine} broadleaf={growth[0].Item1} shoots={bed}.");
                }
                // C2376D5A t1504. Test three rays over the upper chassis,
                // including an intentionally misplaced sapling. Private
                // player views also check cutout, lighting and lower feet.
                var worker=RidgeScale.For(Side.Custodians,Hull.Worker);
                void Sight(ValleyMesh cover,RidgeSize chassis,float x,float z,Vector3 eye,RidgeMap? chart=null)
                {
                    var surfaceMap=chart??shore;
                    float h=.001f*surfaceMap.Grade(RidgeLayout.OriginX+Mathf.RoundToInt(x*1000),
                        surfaceMap.MainY-Mathf.RoundToInt(z*1000));
                    var body=new Vector3(x,h+chassis.HeightM*.67f,z);
                    var across=Vector3.Cross(Vector3.up,eye-body).normalized*(chassis.WidthM*.28f);
                    bool Blocks(string key,Matrix4x4 m)
                    {
                        var (bounds,factor)=Native(key);
                        var inv=RidgePlanting.PlantPose(m,factor).inverse;
                        var start=inv.MultiplyPoint3x4(eye);
                        for (int j=-1;j<=1;j++)
                        {
                            var ray=inv.MultiplyPoint3x4(body+j*across)-start;
                            foreach (var b in bounds)
                                if (b.IntersectRay(new Ray(start,ray),out float t) && t<ray.magnitude) return true;
                        }
                        return false;
                    }
                    Check(Blocks("Fir",Matrix4x4.TRS(new Vector3(x,h,z),Quaternion.identity,Vector3.one*3)),
                        "The staged conifer failed to block the chassis.");
                    foreach (var (key,m) in cover.Plants!)
                        if (Blocks(key,m)) throw new InvalidOperationException($"{key} hid the chassis at {x},{z}.");
                }
                Sight(edgePlants,worker,-217,395,bough);
                Sight(edgePlants,worker,-217,395,standEye);
                Sight(edgePlants,worker,-221,414,new Vector3(-208.301f,5.126f,416.011f));
                var offshore=new Vector3(-249.47f,12.899f,488.879f);
                Sight(shoulder,RidgeScale.For(Side.Custodians,Hull.Patrol),-248.55f,450.9f,offshore);
                Sight(shoulder,RidgeScale.For(Side.FarShore,Hull.Patrol),-241.15f,450.9f,offshore);

                // V16 extends the exposed spur, not the public obstacles.
                // Check both working patrols and the worker from the live
                // inspection position. These are deliberately uncut boxes.
                var head=survey.WithHeadlands().AtScale().WithSites(Array.Empty<RidgeSite>());
                CheckLoadingEdge(head,surface,"NurseryGreen");
                CheckLoadingEdge(head,surface,"FieldBarley");
                CheckLoadingEdge(head,surface,"BeachcombOre");
                var coast=head.Coast!;
                var heath=new ValleyMesh();
                ValleyTerrain.Riparian(head,coast,heath);
                // Check that both the long and the short survey actually
                // submit low cover. A bare clipping reserve can otherwise
                // pass every ray. Sample the production plants after all
                // reserve and slope checks, without introducing a new view.
                var starts=new HashSet<(string,int,int)>();
                int apron=RidgePier.For(head.WorldScale,head.Scale).ServiceDistance+
                    Mathf.CeilToInt(1000*ValleyTerrain.StrandRadius);
                RidgeGrove.WindwardBelt(head,coast,apron,(name,x,y,yaw,size,summit,pocket)=>
                    starts.Add((name,x,y)));
                // A full cargo mound used at its ordinary depth leaves
                // floating clasts. Exercise the actual low, public material
                // and the existing observer-specific loading-edge test.
                // Revisit with the native clast bounds, pivot or strand sink.
                int chips=0,lipChips=0;
                var stones=Native("BeachcombOre");
                bool Embedded(Matrix4x4 pose)
                {
                    int x=RidgeLayout.OriginX+Mathf.RoundToInt(pose.m03*1000);
                    int y=head.MainY-Mathf.RoundToInt(pose.m23*1000);
                    float sink=head.Grade(x,y)*.001f-pose.m13;
                    var axis=RidgePlanting.PlantPose(pose,stones.factor).GetColumn(1);
                    foreach (var b in stones.boxes)
                        if (axis.y*b.max.y<=sink || axis.y*b.max.y-sink>stock*.1f) return false;
                    // The highest detached stone foot over native LOD0-2
                    // is below 0.387 local metres above its unscaled pivot.
                    return axis.magnitude*.387f<sink && coast.Dry(x,y,apron,apron);
                }
                foreach (var (name,m) in heath.Plants!)
                {
                    if (name!="BeachcombOre") continue;
                    Check(Embedded(m),"Gravel above its bed or sunk beneath the survey.");
                    if (chips++==0)
                    {
                        var raisedStone=m;
                        raisedStone.SetColumn(1,raisedStone.GetColumn(1)*2);
                        Check(!Embedded(raisedStone),"An elevated pile passed as ground gravel.");
                    }
                    if (m.m03> -215 && m.m03< -213 && m.m23>389.3f && m.m23<392.3f) lipChips++;
                }
                Check(chips>0 && lipChips>0,"No settled gravel at the recorded woodland corner.");
                Debug.Log($"Woodland gravel {head.Code} sites={chips} corner={lipChips}.");
                bool westBelt=false,eastBelt=false;
                foreach (var (name,m) in heath.Plants!)
                {
                    int x=RidgeLayout.OriginX+Mathf.RoundToInt(1000*m.m03);
                    int y=head.MainY-Mathf.RoundToInt(1000*m.m23);
                    if (!starts.Contains((name,x,y))) continue;
                    Check(coast.Dry(x,y,apron,apron) && Height(name,m.m11)<=stock+.001f &&
                        Mathf.RoundToInt(1000*m.m13)==head.Grade(x,y)-44,
                        "Uprooted woodland fringe or a new obstacle in the approach.");
                    if (x<RidgeLayout.OriginX) westBelt=true;
                    else eastBelt=true;
                }
                Check(westBelt && eastBelt,"Missing long or short woodland return.");
                // The open shelf previously excluded a full unbuilt pier
                // even for meadow heads. These are actual low poses beyond
                // that cut, not an invented candidate list. Old tidal drifts
                // never carry barley. Check against all native LOD corners.
                void CheckLowShore(RidgeMap chart,ValleyMesh strand)
                {
                    var bank=chart.Coast!;
                    bool FitsFringe(string key,Matrix4x4 rootPose)
                    {
                        int x=RidgeLayout.OriginX+Mathf.RoundToInt(rootPose.m03*1000);
                        int y=chart.MainY-Mathf.RoundToInt(rootPose.m23*1000);
                        if (Mathf.RoundToInt(rootPose.m13*1000)!=chart.Grade(x,y)-44) return false;
                        var (bounds,factor)=Native(key);
                        var pose=RidgePlanting.PlantPose(rootPose,factor);
                        float radius=0;
                        foreach (var b in bounds)
                        for (int j=0;j<8;j++)
                        {
                            var p=pose.MultiplyVector(new Vector3(
                                (j&1)==0 ? b.min.x : b.max.x,
                                (j&2)==0 ? b.min.y : b.max.y,
                                (j&4)==0 ? b.min.z : b.max.z));
                            if (p.y>stock*.5f+.001f) return false;
                            radius=Mathf.Max(radius,new Vector2(p.x,p.z).magnitude+RidgePlanting.WindMargin);
                        }
                        int dry=Mathf.FloorToInt((radius+ValleyTerrain.StrandRadius)*1000);
                        return radius<=RidgeSettlements.DriveHalfWidth*.5f+.001f && bank.Dry(x,y,dry,dry);
                    }
                    int fans=0;
                    foreach (var (key,m) in strand.Plants!)
                    {
                        if (key!="FieldBarley" || m.m03< -239 || m.m03> -199 || m.m23<396 || m.m23>444)
                            continue;
                        int x=RidgeLayout.OriginX+Mathf.RoundToInt(m.m03*1000);
                        int y=chart.MainY-Mathf.RoundToInt(m.m23*1000);
                        if (bank.Dry(x,y,apron,apron)) continue;
                        Check(FitsFringe(key,m),$"{chart.Code} exposed head at {x},{y} left its dry verge.");
                        if (fans++==0)
                        {
                            var raised=m;
                            raised.m13+=stock;
                            Check(!FitsFringe(key,raised),"A detached seed head passed contact.");
                            Check(!FitsFringe(key,Matrix4x4.TRS(m.GetColumn(3),Quaternion.identity,Vector3.one*10)),
                                "Oversized grass passed the service shoulders.");
                        }
                    }
                    Check(fans>0,$"{chart.Code} lost the dry pockets along the working shelf.");
                    Debug.Log($"Low working shore {chart.Code} freed heads={fans}");
                }
                CheckLowShore(head,heath);
                // An opening can gain a real grade while both the
                // service route and sight rules stay fixed. Check the
                // actual native bounds of every surviving rooted pose,
                // including windward groups and the older drifting seeds.
                var apronChart=head.WithOutcrops().WithSites(Array.Empty<RidgeSite>());
                var foreland=head.WithForeland().WithSites(Array.Empty<RidgeSite>());
                Check(apronChart.BoardVersion==RidgeMap.OutcropVersion &&
                    foreland.BoardVersion==RidgeMap.ForelandVersion,"Explicit historical shore profiles changed.");
                void CheckForeshore(RidgeMap section)
                {
                    var sea=section.Coast!;
                    // The two versions both have peaks. Check the actual
                    // shoulders across the relay used by the crossing run.
                    const int relayX=-215000,relayY=-400000;
                    if (section.Foreland)
                    {
                        foreach (int sign in new[]{-1,1})
                        {
                            int outer=relayX+sign*4*RidgeMap.ReliefPitch;
                            int lane=relayX+sign*RidgeLayout.LaneHalfWidth;
                            Check(!ValleyTerrain.ForeshoreSlate(apronChart,apronChart.Coast!,outer,relayY,out _) &&
                                ValleyTerrain.ForeshoreSlate(section,sea,outer,relayY,out _) &&
                                !ValleyTerrain.ForeshoreSlate(section,sea,lane,relayY,out _) &&
                                sea.Grade(lane,relayY)==RidgeCoast.BankHeight,
                                $"Foreland shoulder missed the crossing or entered its lane at {outer},{relayY}.");
                        }
                    }
                    var opening=new ValleyMesh();
                    var saplings=new ValleyMesh();
                    int[] leadersByBank=new int[RidgeMap.Banks];
                    int[] rootedByBank=new int[RidgeMap.Banks];
                    // A floating crown can be a correctly placed stem with
                    // no close growth to connect it to a fogged slope. This
                    // checks the assembled bed only. Watch still owns the
                    // actual visibility and contact under changing shade.
                    bool HasBed(Matrix4x4 stem,List<(string,Matrix4x4)> patch)
                    {
                        int count=0;
                        foreach (var (herb,pose) in patch)
                        {
                            if (herb is not ("NurseryGreen" or "StrandSedge")) continue;
                            float dx=pose.m03-stem.m03,dz=pose.m23-stem.m23;
                            if (dx*dx+dz*dz>ValleyTerrain.StrandRadius*ValleyTerrain.StrandRadius*.25f) continue;
                            if (++count>=2) return true;
                        }
                        return false;
                    }
                    // Only rooted shoots on the new, positive shoulders
                    // can exceed the herb envelope. Sample the collar and
                    // check the actual nursery bounds at every detail level.
                    bool Young(string species,Matrix4x4 placement)
                    {
                        if (!section.Foreland || species is not ("FirWide" or "LarchWide")) return false;
                        int u=RidgeLayout.OriginX+Mathf.RoundToInt(placement.m03*1000);
                        int v=section.MainY-Mathf.RoundToInt(placement.m23*1000);
                        int level=section.Grade(u,v);
                        if (Mathf.RoundToInt(placement.m13*1000)!=level-290 ||
                            !sea.Dry(u,v,apron,apron) ||
                            !ValleyTerrain.ForeshoreSlate(section,sea,u,v,out float deposit) ||
                            deposit>=ValleyTerrain.CapeSlate) return false;
                        var (all,factor)=Native(species);
                        var native=RidgePlanting.PlantPose(placement,factor);
                        if (native.MultiplyVector(Vector3.up).normalized.y<.9999f) return false;
                        float reach=0,tip=0;
                        foreach (var b in all)
                        for (int i=0;i<8;i++)
                        {
                            var p=native.MultiplyVector(new Vector3((i&1)==0 ? b.min.x : b.max.x,
                                (i&2)==0 ? b.min.y : b.max.y,(i&4)==0 ? b.min.z : b.max.z));
                            reach=Mathf.Max(reach,new Vector2(p.x,p.z).magnitude);
                            tip=Mathf.Max(tip,p.y);
                        }
                        int radius=Mathf.RoundToInt(1000*(reach+RidgePlanting.WindMargin));
                        if (tip>4*stock+.001f || radius>1000*ValleyTerrain.StrandRadius+1)
                        {
                            // Only the far shoulder can carry a mature tree.
                            // Measure every level against both edges of the
                            // strip and reserve service depth beyond the gust.
                            int inset=sea.SideStart-Mathf.Abs(u-RidgeLayout.OriginX);
                            int dry=RidgePier.For(section.WorldScale,section.Scale).ServiceDistance+radius;
                            if (radius>1000*ValleyTerrain.ReturnCrown+1 ||
                                tip>section.Scale.Get(species).HeightM+.001f ||
                                inset<radius-1 || inset+radius>RidgeCoast.DockHalf+1 ||
                                sea.RockRise(u,v)<=2*290 || !sea.Dry(u,v,dry,dry)) return false;
                        }
                        int socket=Mathf.CeilToInt(30*placement.lossyScale.x);
                        int soil=Mathf.RoundToInt(1000*RidgePlanting.WindMargin);
                        for (int i=-1;i<=1;i++)
                        for (int j=-1;j<=1;j++)
                        {
                            int dx=u+i*socket,dy=v+j*socket;
                            if (Mathf.Abs(section.Grade(dx,dy)-level)>290 ||
                                !ValleyTerrain.ForeshoreSlate(section,sea,dx,dy,out float collar) ||
                                collar>=ValleyTerrain.CapeSlate) return false;
                            if ((i==0 || j==0) && sea.RockRise(dx+i*soil,dy+j*soil)<=0) return false;
                        }
                        for (int bank=0;bank<RidgeMap.Banks;bank++)
                        for (int i=0;i<section.Survey.GroveCount;i++)
                        {
                            var lot=section.Survey.Grove(bank,i);
                            if (Mathf.Abs(u-lot.X)<lot.Width+radius &&
                                Mathf.Abs(v-lot.Y)<lot.Depth+radius) return false;
                        }
                        return true;
                    }
                    bool west=false,east=false,rejectedInland=false;
                    var growth=new ValleyMesh();
                    ValleyTerrain.Riparian(section,sea,growth);
                    CheckLowShore(section,growth);
                    // The foreland used to stop at both edges of a bare
                    // strip. Count actual all-LOD canopies straddling that
                    // line, with grounded young growth in the same cluster.
                    // The preceding apron chart is the negative control.
                    int[] crossing=new int[RidgeMap.Banks];
                    int[] layers=new int[RidgeMap.Banks];
                    int lip=sea.ShelfTop-RidgeCoast.Slope;
                    var sheltered=new ValleyMesh();
                    foreach (var (key,m) in growth.Plants!)
                    {
                        if (key is not ("FirWide" or "LarchWide")) continue;
                        int x=RidgeLayout.OriginX+Mathf.RoundToInt(m.m03*1000);
                        int y=section.MainY-Mathf.RoundToInt(m.m23*1000);
                        int edge=Mathf.Abs(x-RidgeLayout.OriginX)-sea.SideStart;
                        if (Mathf.Abs(edge)>RidgeCoast.DockHalf || Mathf.Abs(y-lip)>RidgeCoast.Slope ||
                            Mathf.RoundToInt(m.m13*1000)!=section.Grade(x,y)-290) continue;
                        if (section.Foreland) sheltered.AddStand(key,m);
                        if (Mathf.Abs(edge)>1000*ValleyTerrain.StrandRadius || Height(key,m.m11)<=4*stock)
                            continue;
                        var (all,factor)=Native(key);
                        var pose=RidgePlanting.PlantPose(m,factor);
                        float radius=0;
                        bool inside=false,outside=false;
                        foreach (var b in all)
                        for (int j=0;j<8;j++)
                        {
                            var p=pose.MultiplyVector(new Vector3((j&1)==0 ? b.min.x : b.max.x,
                                (j&2)==0 ? b.min.y : b.max.y,(j&4)==0 ? b.min.z : b.max.z));
                            radius=Mathf.Max(radius,new Vector2(p.x,p.z).magnitude+RidgePlanting.WindMargin);
                            inside|=Mathf.Abs(m.m03+p.x)*1000<sea.SideStart;
                            outside|=Mathf.Abs(m.m03+p.x)*1000>sea.SideStart;
                        }
                        if (!inside || !outside) continue;
                        int dry=RidgePier.For(section.WorldScale,section.Scale).ServiceDistance+
                            Mathf.RoundToInt(1000*radius);
                        Check(radius<=ValleyTerrain.ReturnCrown+.001f && sea.Dry(x,y,dry,dry) &&
                            Height(key,m.m11)<=section.Scale.Get(key).HeightM+.001f,
                            $"An exposed or oversize shelter tree reached the apron at {x},{y}.");
                        int bank=x<RidgeLayout.OriginX ? 0 : 1;
                        crossing[bank]++;
                        if (!HasBed(m,growth.Plants!)) continue;
                        foreach (var (other,next) in growth.Plants!)
                        {
                            if (other is not ("FirWide" or "LarchWide")) continue;
                            float dx=next.m03-m.m03,dz=next.m23-m.m23;
                            if (dx*dx+dz*dz>ValleyTerrain.ReturnCrown*ValleyTerrain.ReturnCrown ||
                                Height(other,next.m11)>4*stock) continue;
                            layers[bank]++;
                            break;
                        }
                    }
                    Check(section.Foreland ? crossing.All(n=>n>0) && layers.All(n=>n>0) : crossing.All(n=>n==0),
                        $"Unbroken survey seam or changed apron on {section.Code}. " +
                        $"Crossings {string.Join(",",crossing)}, mixed beds {string.Join(",",layers)}.");
                    if (section.Foreland)
                    {
                        Sight(sheltered,worker,-221,414,new Vector3(-208.301f,5.126f,416.011f),section);
                        Sight(sheltered,worker,-255.5f,428.964f,new Vector3(-239.266f,5.881f,426.136f),section);
                        Sight(sheltered,worker,-249.749f,429.862f,new Vector3(-256.677f,24.049f,488.310f),section);
                        Debug.Log($"Foreland crossings={string.Join(",",crossing)} mixed beds={string.Join(",",layers)}");
                    }
                    int clear=0,kept=0;
                    foreach (var peak in sea.OutcropPeaks)
                    {
                        Check(!ValleyTerrain.ForeshoreSlate(head,coast,peak.X,peak.Y,out _) &&
                            ValleyTerrain.ForeshoreSlate(section,sea,peak.X,peak.Y,out float strength) &&
                            strength>ValleyTerrain.CapeSlate,"New summit lost its exposed stone or reached an older chart.");
                        clear++;
                    }
                    foreach (var (key,m) in growth.Plants!)
                    {
                        int x=RidgeLayout.OriginX+Mathf.RoundToInt(m.m03*1000);
                        int y=section.MainY-Mathf.RoundToInt(m.m23*1000);
                        if (section.Foreland && m.m03>= -239 && m.m03<= -199 && m.m23>=396 && m.m23<=444 &&
                            key is "FieldBarley" or "StrandSedge" or "NurseryGreen" or "NurseryBloom")
                            opening.AddStand(key,m);
                        if (Mathf.Abs(x-RidgeLayout.OriginX)>=sea.SideStart ||
                            y>sea.ShelfTop-RidgeCoast.Slope || sea.RockRise(x,y)<=0) continue;
                        Check(key!="BeachcombOre" && ValleyTerrain.ForeshoreSlate(section,sea,x,y,out float exposure) &&
                            exposure<ValleyTerrain.CapeSlate,$"{key} on an exposed ledge at {x},{y}.");
                        if ((key is "FirWide" or "LarchWide") && Height(key,m.m11)>stock)
                        {
                            Check(Young(key,m),$"{key} missed its foreland pocket at {x},{y}.");
                            int bank=x<RidgeLayout.OriginX ? 0 : 1;
                            if (leadersByBank[bank]++==0)
                            {
                                var raised=m;
                                raised.m13+=stock;
                                var lane=m;
                                lane.m03=(relayX-RidgeLayout.OriginX)*.001f;
                                lane.m23=(section.MainY-relayY)*.001f;
                                lane.m13=(section.Grade(relayX,relayY)-290)*.001f;
                                Check(!Young(key,raised) && !Young(key,lane) &&
                                    !Young(key,m*Matrix4x4.Scale(Vector3.one*10)),
                                    "Floating, obstructive or oversized leader accepted.");
                            }
                            if (!rejectedInland && sea.SideStart-Mathf.Abs(x-RidgeLayout.OriginX)>RidgeCoast.DockHalf)
                            {
                                // A correctly seated inner sapling must still
                                // fail if only its height reaches full stature.
                                var raised=m*Matrix4x4.Scale(new Vector3(1,
                                    section.Scale.Get(key).HeightM/Height(key,m.m11),1));
                                Check(!Young(key,raised),"A mature crown reached the inner approach.");
                                rejectedInland=true;
                            }
                            if (HasBed(m,growth.Plants!)) rootedByBank[bank]++;
                            saplings.AddStand(key,m);
                            if (bank==0) opening.AddStand(key,m);
                            continue;
                        }
                        Check(Mathf.RoundToInt(1000*m.m13)==section.Grade(x,y)-44,
                            $"{key} lost ground contact at {x},{y}.");
                        var (bounds,factor)=Native(key);
                        var pose=RidgePlanting.PlantPose(m,factor);
                        foreach (var b in bounds)
                        for (int corner=0;corner<8;corner++)
                        {
                            var p=pose.MultiplyVector(b.center+Vector3.Scale(b.extents,new Vector3(
                                (corner&1)==0 ? -1 : 1,(corner&2)==0 ? -1 : 1,(corner&4)==0 ? -1 : 1)));
                            Check(p.y<=stock+.001f && new Vector2(p.x,p.z).magnitude+RidgePlanting.WindMargin
                                <=ValleyTerrain.StrandRadius+.001f,$"{key} rose beyond its envelope at {x},{y}.");
                        }
                        if (Mathf.Abs(y-relayY)<=RidgeCoast.DryLength &&
                            Mathf.Abs(x-relayX)<=RidgeCoast.DockHalf)
                        {
                            west|=x<relayX;
                            east|=x>relayX;
                        }
                        kept++;
                    }
                    if (section.Foreland)
                    {
                        Check(leadersByBank.All(n=>n>0),"A bare bank lost its foreland leaders.");
                        Check(rootedByBank.All(n=>n>0) &&
                            !HasBed(saplings.Plants![0].Item2,saplings.Plants!),
                            "Missing close growth at the foreland stems or counting bare stems as cover.");
                        // A lone tree and neighbouring herbs still leave
                        // a bare cut. Require a smaller companion within one
                        // mature crown and the low root bed in this survey.
                        int canopy=0,mixed=0;
                        foreach (var (key,m) in saplings.Plants!)
                        {
                            if (Height(key,m.m11)<=4*stock) continue;
                            canopy++;
                            if (!HasBed(m,growth.Plants!)) continue;
                            foreach (var (other,pose) in saplings.Plants!)
                            {
                                float dx=pose.m03-m.m03,dz=pose.m23-m.m23;
                                if (dx*dx+dz*dz>ValleyTerrain.ReturnCrown*ValleyTerrain.ReturnCrown ||
                                    Height(other,pose.m11)>4*stock) continue;
                                mixed++;
                                break;
                            }
                        }
                        Check(mixed>0 && rejectedInland,"Lost the mixed outer canopy or its clear inner control.");
                        Debug.Log($"Foreland beds={string.Join(",",rootedByBank)} mature={canopy} mixed={mixed}");
                        Sight(saplings,worker,-221,414,new Vector3(-208.301f,5.126f,416.011f),section);
                        // ShoreRain return at 1568. Two sightlines over the
                        // inner fold to the centre of the curving service road.
                        var returning=new Vector3(-195.579f,17.676f,424.941f);
                        Sight(saplings,worker,-216.870f,396,returning,section);
                        Sight(saplings,worker,-217.546f,402,returning,section);
                        // ShoreRain brace 1428. A collar in shallow soil
                        // passed the worker rays but grew through Guard 19.
                        // Use the actual hull and all native levels. A
                        // staged conifer must fail the same sight test.
                        // The old seeded LarchWide foot is the negative
                        // control for the patrol clearance check.
                        var guard=RidgeScale.For(Side.Custodians,Hull.Patrol);
                        const float gx=-215.5f,gz=426.125f;
                        float clearance=new Vector2(guard.WidthM,guard.DepthM).magnitude*.5f;
                        bool Intrudes(float x,float z)=>
                            new Vector2(x-gx,z-gz).sqrMagnitude<clearance*clearance;
                        Check(Intrudes(-215.205f,425.828f) && !growth.Plants!.Any(p=>
                            p.Item1 is ("LarchWide" or "FirWide" or "Fir") && Intrudes(p.Item2.m03,p.Item2.m23)),
                            "A decorative trunk occupied the Guard's working position.");
                        Sight(saplings,guard,gx,gz,new Vector3(-217.985f,.708f,423.19f),section);
                        // Counting the far side of the bluff used to
                        // conceal a bare approach. Inspect the saddle face
                        // independently on the actual paired survey. A
                        // bare trunk cannot pass for a rooted colony.
                        bool OnFace((string Key,Matrix4x4 Pose) plant,List<(string,Matrix4x4)> floor)
                        {
                            var (key,m)=plant;
                            if (Height(key,m.m11)>4*stock || m.m03>=0) return false;
                            int u=RidgeLayout.OriginX+Mathf.RoundToInt(m.m03*1000);
                            int v=section.MainY-Mathf.RoundToInt(m.m23*1000);
                            const int r=RidgeMap.ReliefPitch/2;
                            return sea.SideStart-Mathf.Abs(u-RidgeLayout.OriginX)<RidgeCoast.DockHalf &&
                                sea.RockRise(u-r,v)>sea.RockRise(u+r,v) && HasBed(m,floor);
                        }
                        int face=saplings.Plants!.Count(p=>OnFace(p,growth.Plants!));
                        Check(face>0 && !saplings.Plants!.Any(p=>OnFace(p,saplings.Plants!)),
                            "The public approach lost its rooted younger growth.");
                        Debug.Log($"Foreland approach younger={face} sites/batches/triangles (bough approach) "+
                            Cost(opening,new ValleyMesh(),bough,new Vector3(-194.516f,18.956f,426.282f)));
                        Check(west && east,"Lost rooted pockets on one side of the foreland relay.");
                        RelayCover(section,opening,surface,box);
                    }
                    Check(clear>0 && kept>0,$"No paired open stone and rooted pocket on {section.Code}.");
                    Debug.Log($"Foreshore {section.Code} exposed={clear} rooted={kept} "+
                        $"leaders={string.Join(",",leadersByBank)}");
                }
                // The paired woodland on the current survey must grow
                // between the old stools. The earlier uniform fans are
                // the negative control. Check the actual native planting,
                // cutting sockets and wind envelope, without an observer.
                var terraces=head.WithTerraces().WithSites(Array.Empty<RidgeSite>());
                void CheckCopse(int id)
                {
                    var wood=new ValleyMesh();
                    var oldWood=new ValleyMesh();
                    var bare=ValleyTerrain.Woodlot(apronChart,0,id,new ValleyMesh()).Plants!;
                    var old=ValleyTerrain.Woodlot(foreland,0,id,oldWood);
                    var next=ValleyTerrain.Woodlot(terraces,0,id,wood);
                    var patch=next.Plants!;
                    // Even under full shelter a public mantle is low
                    // ground cover. It must not acquire a rigid trunk.
                    var lot=terraces.Grove(0,id);
                    int soft=0;
                    ValleyTerrain.Copse(terraces,lot.X,lot.Y,1,false,(name,x,y,turn,size)=>{
                        Check(name is "StrandSedge" or "FieldBarley" or "NurseryGreen" or "NurseryBloom",
                            $"A public runner grew {name}.");
                        soft++;
                    });
                    Check(soft>0,"Missing public mantle control.");
                    Check(wood.Plants!.SequenceEqual(oldWood.Plants!) &&
                        patch.SequenceEqual(ValleyTerrain.Woodlot(terraces,0,id,new ValleyMesh()).Plants!),
                        "A regenerated copse moved a cutting socket or resampled its neighbours.");
                    bool YoungCone((string Key,Matrix4x4 Pose) p)=>p.Key is "FirWide" or "LarchWide";
                    // A young frond must fit within the mature master on
                    // both horizontal axes. The previous generation breaks
                    // that bound on the same soil in each of these lots.
                    bool Oversize((string Key,Matrix4x4 Pose) p)=>p.Key=="NurseryGreen" &&
                        Mathf.Max(p.Pose.GetColumn(0).magnitude,p.Pose.GetColumn(2).magnitude)>1;
                    Check(old.Plants!.Skip(bare.Count).Any(Oversize) &&
                        !patch.Skip(bare.Count).Any(Oversize),"Young fans still exceed mature spread.");
                    int youngCount=0,herbCount=0;
                    var cohort=new ValleyMesh();
                    for (int i=bare.Count;i<patch.Count;i++)
                    {
                        var (key,m)=patch[i];
                        Inside(key,m,0,id,terraces);
                        int x=RidgeLayout.OriginX+Mathf.RoundToInt(1000*m.m03);
                        int y=terraces.MainY-Mathf.RoundToInt(1000*m.m23);
                        Check(m.determinant>0 && Mathf.RoundToInt(m.m13*1000)==terraces.Grade(x,y)-65,
                            $"{key} left the forest floor at {x},{y}.");
                        if (YoungCone((key,m))) youngCount++;
                        else if (key is "NurseryGreen" or "StrandSedge") herbCount++;
                        cohort.AddStand(key,m);
                    }
                    Check(youngCount>0 && herbCount>youngCount && !old.Plants!.Skip(bare.Count).Any(YoungCone),
                        "Missing mixed regeneration or counting older trees as new understory.");
                    var local=new RidgePlanting(surface,8);
                    local.Add(cohort,root.transform);
                    Check(!local.TryTrunk(bough,true,out _,out _),"Regrowth added a cutting target.");
                    Debug.Log($"Copse {terraces.Code}/{id} young={youngCount} low={herbCount} "+
                        "sites/batches/triangles (bough stand) "+Cost(next,wood,bough,standEye));
                }
                CheckCopse(16);
                CheckCopse(17);

                CheckForeshore(apronChart);
                CheckForeshore(foreland);
                CheckKnownRoots(foreland,surface,root.transform,box);
                // The windfall belongs to the standing lot, never the
                // public shore or the cutting targets. Use the same grove
                // before and after the change of profile, including its
                // untouched neighbour and the authored Fir end rings.
                void CheckWindfall(int id)
                {
                    var before=new ValleyMesh();
                    var after=new ValleyMesh();
                    var prior=ValleyTerrain.Woodlot(apronChart,0,id,before).Plants!;
                    var woodlot=ValleyTerrain.Woodlot(foreland,0,id,after);
                    var poses=woodlot.Plants!;
                    Check(before.Plants!.SequenceEqual(after.Plants!),"A windfall changed a cutting socket.");
                    // Forest-floor ageing can contract the low plants
                    // only. Preserve their exact anchor, species and axes.
                    // Every standing tree and neighbouring fall still has
                    // to match the older chart at its original index.
                    var added=new ValleyMesh();
                    int changed=0,reduced=0;
                    bool Shortened(Matrix4x4 old,Matrix4x4 next)
                    {
                        if (!old.GetColumn(3).Equals(next.GetColumn(3))) return false;
                        float ratio=next.GetColumn(1).magnitude/old.GetColumn(1).magnitude;
                        if (ratio<=0 || ratio>1.00001f) return false;
                        for (int j=0;j<3;j++)
                            if ((old.GetColumn(j)*ratio-next.GetColumn(j)).sqrMagnitude>1e-9f) return false;
                        return true;
                    }
                    float Gap(Vector3 p)=>p.y-.001f*foreland.Grade(
                        RidgeLayout.OriginX+Mathf.RoundToInt(1000*p.x),foreland.MainY-Mathf.RoundToInt(1000*p.z));
                    for (int i=0;i<poses.Count;i++)
                    {
                        var (key,m)=poses[i];
                        if (i<prior.Count && prior[i].Equals(poses[i])) continue;
                        Inside(key,m,0,id,foreland);
                        if (i<prior.Count)
                        {
                            if (key is "NurseryGreen" or "NurseryBloom" or "StrandSedge")
                            {
                                var old=prior[i].Item2;
                                Check(key==prior[i].Item1 && Shortened(old,m),
                                    "Moved, enlarged or replaced an established forest-floor plant.");
                                if (reduced++==0)
                                    Check(!Shortened(old,Matrix4x4.Translate(Vector3.up)*m) &&
                                        !Shortened(old,old*Matrix4x4.Scale(new Vector3(1,2,1))),
                                        "A floating or distorted ground fan survived the ageing check.");
                                added.AddStand(key,m);
                                continue;
                            }
                            Check(id!=16 && key==prior[i].Item1 && key=="FirWide" &&
                                Mathf.Abs(prior[i].Item2.GetColumn(1).normalized.y)<.35f,
                                "Windthrow moved a standing tree.");
                            changed++;
                            var placed=RidgePlanting.PlantPose(m,Native(key).factor);
                            for (int lod=0;lod<3;lod++)
                            {
                                var vertices=MeshAt(key,lod).vertices;
                                bool Seated(Matrix4x4 tree)
                                {
                                    float bottom=float.PositiveInfinity,top=float.NegativeInfinity;
                                    for (int j=0;j<10;j+=2)
                                    {
                                        float gap=Gap(tree.MultiplyPoint3x4(vertices[j]));
                                        bottom=Mathf.Min(bottom,gap);
                                        top=Mathf.Max(top,gap);
                                        if (Mathf.Abs(Gap(tree.MultiplyPoint3x4(vertices[j+1])))>.13f) return false;
                                    }
                                    return bottom<0 && top>0;
                                }
                                Check(Seated(placed) && !Seated(Matrix4x4.Translate(Vector3.up)*placed),
                                    $"Loose {key} windfall on level {lod}.");
                            }
                        }
                        else Check((key is "NurseryGreen" or "StrandSedge") &&
                            Mathf.Abs(Gap(m.GetColumn(3))+.065f)<.001f,"A root fan left the soil.");
                        added.AddStand(key,m);
                    }
                    Check(reduced>0 && changed==(id==16 ? 0 : 1) &&
                        (id==16 ? poses.Count>=prior.Count : poses.Count>prior.Count),
                        "Missing graded understory or windfall, or a tree moved across the cut.");
                    int rooted=0;
                    // Use the recorded poses, not a second run of the sampler.
                    // A stem and its added low companion must retire together.
                    for (int i=prior.Count;i<poses.Count;i++)
                    {
                        var (key,m)=poses[i];
                        foreach (var (tree,stem) in prior)
                        {
                            if (tree is not ("Fir" or "FirWide") || stem.m11<.8f*stem.GetColumn(1).magnitude) continue;
                            float dx=stem.m03-m.m03,dz=stem.m23-m.m23;
                            if (dx*dx+dz*dz>ValleyTerrain.StrandRadius*ValleyTerrain.StrandRadius*.25f) continue;
                            rooted++;
                            break;
                        }
                    }
                    // Count the new mid-layer independently of the old
                    // low tufts, including its registered native rise.
                    bool Middle((string,Matrix4x4) p)=>p.Item1 is ("NurseryGreen" or "StrandSedge") &&
                        Height(p.Item1,p.Item2.m11)>stock;
                    int middle=poses.Skip(prior.Count).Count(Middle);
                    Check(middle>0 && rooted>0,$"Grove {id} lost its new upper fans or rooted companions.");
                    var (fan,fanPose)=poses.Skip(prior.Count).First(Middle);
                    Check(!Middle((fan,fanPose*Matrix4x4.Scale(Vector3.one*.25f))),
                        "A stunted tuft counted as the upper layer.");
                    var broad=poses.Where(p=>p.Item1.EndsWith("Leaf",StringComparison.Ordinal));
                    Debug.Log($"Grove {id} contracted={reduced} close companions={rooted} middle={middle} "+
                        $"broad={string.Join(",",broad.Select(p=>p.Item1))} sites/batches/triangles "+
                        $"(bough stand) {Cost(woodlot,after,bough,standEye)}");
                    var group=new RidgePlanting(surface,8);
                    group.Add(added,root.transform);
                    Check(!group.TryTrunk(bough,true,out _,out _),"Windfall became a cutting target.");
                    void Draw(float scale,int tier)
                    {
                        int seen=0;
                        group.Inspect(bough,scale,box,(_,mesh,_,_,count)=>{
                            Check(added.Plants!.Any(p=>MeshAt(p.Item1,tier)==mesh),"Stale windfall detail.");
                            seen+=count;
                        });
                        Check(seen==added.Plants!.Count,"Lost a windfall instance after retirement.");
                    }
                    Draw(100,0);
                    Check(group.RetireDrawCache() && !group.RetireDrawCache(),"Stale windfall submissions.");
                    Draw(.0001f,2);
                    Debug.Log($"Windfall {foreland.Code}/{id} rooted={poses.Count-prior.Count}.");
                }
                CheckWindfall(16);
                CheckWindfall(17);
                // The projecting lip and exposed worker side are a
                // single view. Check the complete public verge even
                // without the private service lane removing its plants.
                var verge=new ValleyMesh();
                foreach (var (name,m) in heath.Plants!)
                {
                    if (m.m03 < -232 || m.m03 > -195 || m.m23 < 389 || m.m23 > 416) continue;
                    int x=RidgeLayout.OriginX+Mathf.RoundToInt(1000*m.m03);
                    int y=head.MainY-Mathf.RoundToInt(1000*m.m23);
                    Check(Mathf.RoundToInt(m.m13*1000)==head.Grade(x,y)-44 &&
                        Height(name,m.m11)<=stock+.001f,"Exposed shoot lost its root or became cover.");
                    verge.AddStand(name,m);
                }
                Check(verge.Plants is { Count:>0 },"Missing public verge.");
                Sight(verge,worker,-217.059f,395.535f,bough,head);
                Sight(verge,worker,-217,395,bough,head);
                Sight(verge,worker,-217,395,standEye,head);
                Sight(verge,worker,-221,414,new Vector3(-208.301f,5.126f,416.011f),head);
                Debug.Log($"Public verge {head.Code} sites/batches/triangles (bough stand): "+
                    Cost(verge,new ValleyMesh(),bough,standEye));
                var risePlants=new ValleyMesh();
                int cones=0,tufts=0;
                bool grassOnRock=false,grassBelow=false,tallHeads=false,lowSedge=false;
                foreach (var (name,m) in heath.Plants!)
                {
                    if (m.m03< -275 || m.m03> -240 || m.m23<418 || m.m23>452) continue;
                    risePlants.AddStand(name,m);
                    bool tall=name is "FirWide" or "LarchWide";
                    int x=RidgeLayout.OriginX+Mathf.RoundToInt(m.m03*1000);
                    int y=head.MainY-Mathf.RoundToInt(m.m23*1000);
                    int sink=head.Grade(x,y)-Mathf.RoundToInt(m.m13*1000);
                    var (boxes,factor)=Native(name);
                    var pose=RidgePlanting.PlantPose(m,factor);
                    float radius=0,top=0;
                    foreach (var bounds in boxes)
                    for (int k=0;k<8;k++)
                    {
                        var p=pose.MultiplyVector(bounds.center+Vector3.Scale(bounds.extents,
                            new Vector3((k&1)==0 ? -1:1,(k&2)==0 ? -1:1,(k&4)==0 ? -1:1)));
                        radius=Math.Max(radius,new Vector2(p.x,p.z).magnitude+RidgePlanting.WindMargin);
                        top=Math.Max(top,p.y);
                    }
                    Check(m.determinant>0 && (sink==44 || tall && sink==290),
                        $"Lost root contact on the spur at {x},{y}.");
                    Check(radius<=(tall ? ValleyTerrain.ReturnCrown : ValleyTerrain.StrandRadius)+.001f,
                        $"A {name} exceeded wind or clearing bounds at {x},{y}.");
                    if (tall)
                    {
                        int dry=RidgePier.For(head.WorldScale,head.Scale).ServiceDistance;
                        Check(coast.Dry(x,y,dry,dry),"A pine occupied the service apron.");
                        if (sink==290) cones++;
                    }
                    else
                    {
                        Check(top<=stock+.001f,"Raised foliage overtopped the patrol.");
                        if (m.m23>439) tufts++;
                        // The working shoulder previously went bare below
                        // the first rock fold. Require a low sedge rim and
                        // ripe seed heads on both sides of the break.
                        if (name=="FieldBarley" && m.m23>439)
                        {
                            bool raised=coast.RockRise(x,y)>0;
                            grassOnRock|=raised;
                            grassBelow|=!raised;
                            tallHeads|=top>stock*.62f;
                        }
                        if (name=="StrandSedge" && m.m23>439) lowSedge|=top<stock*.39f;
                    }
                }
                Check(cones>0 && tufts>0,"Empty crest or exposed strand on a headland.");
                Check(grassOnRock && grassBelow && lowSedge && tallHeads,
                    $"Missing broken seed bank on {head.Code}. Raised={grassOnRock}, apron={grassBelow}, " +
                    $"low={lowSedge}, tall={tallHeads}.");
                var crestEye=new Vector3(-239.266f,5.881f,426.136f);
                var quayEye=new Vector3(-222.511f,24.801f,423.509f);
                // #11 t871 approaches from behind the service beach.
                // Final-position checks miss the earlier occlusion.
                var arrivalEye=new Vector3(-256.677f,24.049f,488.310f);
                Sight(risePlants,worker,-249.749f,429.862f,arrivalEye,head);
                Sight(risePlants,worker,-255.5f,428.964f,crestEye,head);
                Sight(risePlants,RidgeScale.For(Side.Custodians,Hull.Patrol),-248.55f,450.9f,quayEye,head);
                Sight(risePlants,RidgeScale.For(Side.FarShore,Hull.Patrol),-241.15f,450.9f,quayEye,head);
                Debug.Log($"Headland {head.Code} tall={cones} low={tufts} sites/batches/triangles (crest quay): "+
                    Cost(risePlants,new ValleyMesh(),crestEye,quayEye));

                foreach (int id in new[] { 16,17 })
                {
                    var stems=new ValleyMesh();
                    var originalWood=new ValleyMesh();
                    var rawHead=ValleyTerrain.WoodlotSites(head,0,id,originalWood,0);
                    var stand=ValleyTerrain.Woodlot(head,0,id,stems);
                    // The nearest mature root is the harvest socket. Fit
                    // both native layers on the immutable sites and reject
                    // a blind enlargement against the actual LOD corners.
                    var mature=stems.Plants!;
                    var native=originalWood.Plants!;
                    Check(mature.Count==native.Count,"An open crown changed the harvest set.");
                    var field=new RidgePlanting(surface,8);
                    field.Add(stand,root.transform);
                    field.Add(stems,root.transform);
                    field.Damage(.73f);
                    bool turned=false,crossed=false;
                    float mainTop=0;
                    foreach (var (name,pose) in mature)
                        mainTop=Math.Max(mainTop,Height(name,pose.m11));
                    for (int j=0;j<mature.Count;j++)
                    {
                        var (key,pose)=mature[j];
                        var (priorName,prior)=native[j];
                        var (leaf,crown)=stand.Plants![j];
                        Check(key==priorName && leaf==rawHead.Leaves.Plants![j].Item1 &&
                            pose.GetColumn(3).Equals(prior.GetColumn(3)) && pose.Equals(crown),
                            "Separated mature layers or moved a harvest root.");
                        Inside(key,pose,0,id,head);
                        Vector3 foot=prior.GetColumn(3);
                        Check(field.TryTrunk(foot,true,out var cut,out float height) && cut==foot && height>0,
                            "Loss moved the public cutting socket.");
                        turned|=pose.GetColumn(0).magnitude>prior.GetColumn(0).magnitude+.001f &&
                            Mathf.Abs(pose.m01)+Mathf.Abs(pose.m21)>.001f;
                        var excessive=crown*Matrix4x4.Scale(new Vector3(2,1,2));
                        crossed|=!Fits(leaf,excessive,0,id,head,out _);
                    }
                    Check(turned && crossed,"Missing outward crown or invalid growth control.");
                    // Young firs previously overtopped both sides of the
                    // opening. Compare their actual native height at the
                    // projecting rim against the broadleaf leaders. A
                    // deliberately overgrown candidate must fail as well.
                    var lot=head.Grove(0,id);
                    float lightEdge=(head.MainY-lot.Y+lot.Depth*.25f)*.001f;
                    bool sheltered=false;
                    foreach (var (name,pose) in stand.Plants!)
                    {
                        if (name!=rawHead.Pine || pose.m23<lightEdge ||
                            pose.m11<.8f*pose.GetColumn(1).magnitude) continue;
                        bool Lower(float scale)=>Height(name,scale)<mainTop;
                        Check(Lower(pose.m11) && !Lower(2*mainTop/Height(name,1)),
                            "A young windbreak rose through the leading canopy.");
                        sheltered=true;
                    }
                    Check(sheltered,"A bare shoulder passed as an open canopy.");
                    int Linked(ValleyMesh leaves)
                    {
                        int n=0;
                        foreach (var (name,m) in leaves.Plants!)
                        {
                            Inside(name,m,0,id,head);
                            if (Mathf.Abs(m.m03+213)<1.1f && m.m23>378.7f && m.m23<389.3f) n++;
                        }
                        return n;
                    }
                    // Count the projecting lot's low shoulder separately.
                    // Seeds deep on the seam can pass the linked-root check
                    // while leaving a straight lane below them.
                    if (id==16)
                    {
                        bool Projects(ValleyMesh field)
                        {
                            foreach (var (name,m) in field.Plants!)
                                if (Mathf.Abs(m.m03+213)<1.1f && m.m23>386.5f && m.m23<389.3f)
                                    return true;
                            return false;
                        }
                        Check(!Projects(rawHead.Leaves) && Projects(stand),"Lost the sheltered lower shoulder.");
                    }
                    int across=Linked(stand);
                    Check(Linked(rawHead.Leaves)==0 && across>0,"A false open lane separates the touching woods.");
                    Debug.Log($"Joined grove {head.Code}/{id} inner={across} sites/batches/triangles (bough stand): "+
                        Cost(stand,stems,bough,standEye));
                }
                // These low fans are neither cuttable trees nor detachable
                // cover. Check both ends of the LOD chain with the actual
                // posed beds, then clear and restore the occupied patch.
                var beds=new RidgePlanting(surface,8);
                beds.Add(rootBeds,root.transform);
                Check(!beds.TryTrunk(bough,true,out _,out _),"Understory became a trunk.");
                int allRoots=rootBeds.Plants!.Count;
                void BedDraw(float scale,Plane[] planes,int lod,int expected)
                {
                    int drawn=0;
                    var model=MeshAt("NurseryGreen",lod);
                    beds.Inspect(bough,scale,planes,(settings,mesh,poses,start,count)=>{
                        Check(mesh==model && (settings.shadowCastingMode==ShadowCastingMode.On)==(lod==0),
                            "Wrong root-bed tier or shadow caster.");
                        for (int k=start;k<start+count;k++)
                        for (int corner=0;corner<8;corner++)
                        {
                            var b=mesh.bounds;
                            var p=poses[k].MultiplyPoint3x4(new Vector3((corner&1)==0 ? b.min.x : b.max.x,
                                (corner&2)==0 ? b.min.y : b.max.y,(corner&4)==0 ? b.min.z : b.max.z));
                            var wind=Vector3.one*(RidgePlanting.WindMargin-.0002f);
                            Check(settings.worldBounds.Contains(p-wind) && settings.worldBounds.Contains(p+wind),
                                "Lost wind margin from the sloping root bed.");
                        }
                        drawn+=count;
                    });
                    Check(drawn==expected,$"Root bed submitted {drawn}, expected {expected}.");
                }
                BedDraw(100,box,0,allRoots);
                BedDraw(100,Box(-1,1),0,allRoots); // Offscreen casters survive.
                BedDraw(.0001f,Box(-1,1),2,0);
                beds.Damage(1);
                BedDraw(.0001f,box,2,allRoots);
                beds.ClearGround(new List<Rect>{Rect.MinMaxRect(-side,-side,side,side)},true);
                BedDraw(.0001f,box,2,0);
                beds.ClearOccupied();
                BedDraw(100,box,0,allRoots);
                Debug.Log($"Cut shoulder {shore.Code} offshore sites/batches/triangles: "+
                    Cost(shoulder,new ValleyMesh(),offshore,standEye));
                Debug.Log($"Shelf {shore.Code} low={fringe} extra sites/batches/triangles (bough stand): "+
                    Cost(edgePlants,new ValleyMesh(),bough,standEye));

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
                        if (id==6) Leaders(stand,raw.Pine,near.x,"e-toe");
                        if (id==7) Leaders(stand,raw.Pine,81,"e-cross");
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
                // Estuary identifies inherited woodland behavior. BoardLibraryChecks
                // and signed menu replay verify the exact fresh survey separately.
                // Occupancy hides the public verge. A confirmed cut retires the group.
                int bankGrowth=0;
                foreach (var (seed,compact) in new[]{(68231,false),(615,true)})
                {
                    Check(RidgeMap.TryRollBoard(seed,compact,RidgeConfig.Standard.CoverCount,null,out var fresh)
                        && fresh.Estuary,"Fresh boards lost inherited woodland coverage.");
                    var estuary=fresh.AtScale().WithSites(Array.Empty<RidgeSite>());
                    CheckFeederBed(estuary);
                    CheckTidalHillside(estuary);
                    CheckReturnGrowth(estuary);
                    CheckEstuaryWoods(estuary,surface,root.transform,Native);
                    var mantle=new ValleyMesh();
                    CheckEstuaryMantle(estuary,mantle,stock,Native);
                    CheckOccupied(mantle,false);
                    var historical=RidgeMap.Generate(seed,compact,RidgeConfig.Standard.CoverCount)
                        .WithFrontier(true,true).WithCoast().WithBights();
                    Check(RidgeMap.TryRollBoard(seed,compact,RidgeConfig.Standard.CoverCount,historical,out var roll)
                        && roll.BoardVersion==RidgeMap.BightVersion,"Missing explicit bight control.");
                    var plain=roll.AtScale().WithSites(Array.Empty<RidgeSite>());
                    if (!compact) CheckTidalHillside(plain);
                    var extras=new ValleyMesh();
                    int casters=0,noncasters=0,runners=0;
                    for (int bank=0;bank<RidgeMap.Banks;bank++)
                    {
                        int layered=0,added=0;
                        for (int id=0;id<plain.GroveCount;id++)
                        {
                            var sockets=new ValleyMesh();
                            var source=ValleyTerrain.WoodlotSites(plain,bank,id,sockets,0);
                            var original=source.Leaves.Plants!;
                            var wood=new ValleyMesh();
                            var leaves=ValleyTerrain.Woodlot(plain,bank,id,wood).Plants!;
                            var lot=plain.Grove(bank,id);
                            bool away=lot.Y-lot.Depth>=plain.ShelfTop;
                            var crowns=new ValleyMesh();
                            Check(wood.Plants!.SequenceEqual(sockets.Plants!) && leaves.Count>=original.Count &&
                                leaves.SequenceEqual(ValleyTerrain.Woodlot(plain,bank,id,new ValleyMesh()).Plants!),
                                $"Bight {plain.Code}/{bank}/{id} resampled a stand or altered a cut.");
                            for (int i=0;i<leaves.Count;i++)
                            {
                                var (key,m)=leaves[i];
                                Inside(key,m,bank,id,plain);
                                int x=RidgeLayout.OriginX+Mathf.RoundToInt(1000*m.m03);
                                int y=plain.MainY-Mathf.RoundToInt(1000*m.m23);
                                Check(m.determinant>0 && Mathf.RoundToInt(1000*m.m13)==plain.Grade(x,y)-65,
                                    $"Bight {plain.Code} lost {key} contact at {x},{y}.");
                                if (i<original.Count)
                                {
                                    var (name,before)=original[i];
                                    Check(name==key && m.GetColumn(3).Equals(before.GetColumn(3)) &&
                                        (!key.EndsWith("Leaf",StringComparison.Ordinal) || m.Equals(before)),
                                        "Ordinary canopy moved a root or changed a cutting crown.");
                                    if (key==source.Pine && !m.Equals(before))
                                    {
                                        layered++;
                                        // Inspect actual, pre-existing sources that spread
                                        // beyond their former circular fit. A shortened or
                                        // tilted tree on its own must not earn this credit.
                                        if (away && m.GetColumn(0).magnitude>before.GetColumn(0).magnitude+.001f)
                                            crowns.AddStand(key,m);
                                    }
                                    continue;
                                }
                                if (away && key=="StrandSedge") runners++;
                                extras.AddStand(key,m);
                                added++;
                            }
                            if (crowns.Plants is not { Count:>0 }) continue;
                            // Ordinary menu command pose measured at both
                            // signed rolls. Centre on each lot, independent
                            // of which opening a player selected.
                            const float commandRange=65,commandPitch=41;
                            var centre=RidgeField.World(lot.X,lot.Y,plain.Station);
                            centre.y=plain.Grade(lot.X,lot.Y)*.001f;
                            var eye=centre-Quaternion.Euler(commandPitch,0,0)*Vector3.forward*commandRange;
                            var canopy=new RidgePlanting(surface,8);
                            canopy.Add(crowns,root.transform);
                            canopy.Inspect(eye,projection,box,(settings,_,_,_,count)=>{
                                if (settings.shadowCastingMode==ShadowCastingMode.On) casters+=count;
                                else noncasters+=count;
                            });
                        }
                        Check(layered>0 && added>0,$"Bare or unlayered bight {plain.Code}/{bank}.");
                    }
                    CheckOccupied(extras,true);

                    // The older strand stops at the first extraction shelf.
                    // Only the low public fringe can enter this inner strip.
                    var sea=plain.Coast!;
                    int service=RidgePier.For(plain.WorldScale,plain.Scale).ServiceDistance;
                    int boundary=sea.ShelfTop-RidgeCoast.Slope;
                    foreach (var seam in sea.Seams)
                        boundary=Math.Min(boundary,seam.Y-service-Mathf.CeilToInt(1000*ValleyTerrain.StrandRadius));
                    var spray=new ValleyMesh();
                    ValleyTerrain.Riparian(plain,sea,spray);
                    foreach (var (key,m) in spray.Plants!)
                    {
                        int x=RidgeLayout.OriginX+Mathf.RoundToInt(1000*m.m03);
                        int y=plain.MainY-Mathf.RoundToInt(1000*m.m23);
                        if (Math.Abs(x-RidgeLayout.OriginX)>=sea.SideStart || y<=boundary) continue;
                        Check((key is "NurseryGreen" or "NurseryBloom" or "StrandSedge") &&
                            sea.Dry(x,y,service,service) && Mathf.RoundToInt(1000*m.m13)==plain.Grade(x,y)-44,
                            $"Bight {plain.Code} obstructed a working shore at {x},{y}.");
                        bankGrowth++;
                    }
                    Check(casters>0 && noncasters>0 && runners>0,
                        $"Bight {plain.Code} inland crowns casting={casters}, noncasting={noncasters}, sedge={runners}.");
                    Debug.Log($"Bight {plain.Code} understory submissions={extras.Plants!.Count}, inland sedge={runners}, "+
                        $"expanded command crowns casting={casters} noncasting={noncasters}.");
                }
                Check(bankGrowth>0,"No transition from ordinary woods to the dry strand.");
                foreach (var legacy in new[]{survey.WithFlanks().AtScale(),feeder.AtScale()})
                {
                    var old=ValleyTerrain.WoodlotSites(legacy,1,0,new ValleyMesh(),0).Leaves.Plants!;
                    var historical=ValleyTerrain.Woodlot(legacy,1,0,new ValleyMesh()).Plants!;
                    Check(old.SequenceEqual(historical),"An earlier or inland survey inherited bank planting.");
                }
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
