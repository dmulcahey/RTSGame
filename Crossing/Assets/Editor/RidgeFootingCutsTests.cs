#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Crossing.Editor
{
    public sealed class RidgeFootingCutsTests
    {
        private static void Check(bool valid,string message)
        {
            if (!valid) throw new InvalidOperationException(message);
        }

        private static Contact Plate(int id,int x,int z,Hull kind=Hull.Tower,int heading=0) =>
            new Contact { Id=id,Seat=1,Kind=kind,Health=10,Heading=heading,
                X=RidgeLayout.OriginX+x,Y=RidgeLayout.SouthY-z };

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void TerminalLampsFollowTheObservedPier()
        {
            // Read the native lenses independently of the renderer positions.
            // Include a non-uniform pier, pooling and the dark survey pass.
            void Inspect(int seat,bool far)
            {
                var (report,unit,_)=ValleyMeshDataTests.TidalFixture(seat,seat==0 ? 3527 : 73,true,false);
                if (far) report=report.PairedView(Side.FarShore,Side.Custodians);
                var owner=new GameObject("Terminal light witness");
                try
                {
                    using var motion=new RidgeMotion();
                    using var fleet=new RidgeFleetView(owner.transform,new RidgeLocalSettings(new[]{"-batchmode"}));
                    void Present()
                    {
                        motion.Advance(report,null!,0,0,true);
                        fleet.Present(report,motion);
                    }

                    unit.BuildTicks=1;
                    Present();
                    Check(owner.GetComponentsInChildren<Light>().Length==0,"An unfinished pier threw light.");
                    unit.BuildTicks=0;
                    Present();
                    var lamps=owner.GetComponentsInChildren<Light>(true);
                    Check(lamps.Length==(far ? 3 : 10),"Missing or duplicated terminal fittings.");
                    var stations=new HashSet<Vector3>();
                    foreach (var lamp in lamps)
                    {
                        Check(lamp.isActiveAndEnabled,"Dark fitting on completed pier.");
                        if(lamp.name!="Rail light") continue;
                        var t=lamp.transform;
                        var lens=t.localPosition;
                        var fall=t.parent.InverseTransformDirection(t.forward);
                        Check(!far && stations.Add(lens) && lamp.type==LightType.Spot &&
                            fall.y<0 && fall.x*lens.x<0 && Mathf.Abs(fall.z)<.001f &&
                            lamp.range>0 && lamp.range<lens.y*t.parent.localScale.y-.057f,
                            "Rail lamp missed its walk or reached the sea.");
                        var levels=t.parent.GetComponent<LODGroup>().GetLODs();
                        Check(levels.Length==3,"Missing pier level.");
                        foreach (var lod in levels)
                        {
                            var mesh=lod.renderers[0].GetComponent<MeshFilter>().sharedMesh;
                            var points=mesh.vertices;
                            var colours=mesh.colors32;
                            var sum=Vector3.zero;
                            int count=0;
                            for (int i=0;i<points.Length;i++)
                            {
                                if (colours[i].a!=190 || (points[i]-lens).sqrMagnitude>.04f) continue;
                                sum+=points[i];
                                count++;
                            }
                            Check(count>=10 && Vector3.Distance(sum/count,lens)<.0001f,
                                "Rail light separated from the amber drum in "+mesh.name);
                        }
                    }
                    Check(stations.Count==(far ? 0 : 4),"Incorrect rail lighting for faction.");
                    var survey=new RidgeField.ObserverLights();
                    fleet.CollectLights(survey);
                    survey.Set(false);
                    foreach(var lamp in lamps) Check(!lamp.enabled,"A terminal lit the public survey.");
                    survey.Set(true);
                    foreach(var lamp in lamps) Check(lamp.isActiveAndEnabled,"Lamp lost after the survey.");
                    fleet.Clear();
                    foreach(var lamp in lamps) Check(!lamp.enabled,"A retired pier threw light.");
                    Present();
                    foreach(var lamp in lamps) Check(lamp.isActiveAndEnabled,"Pooled pier lost its fittings.");
                    Check(owner.GetComponentsInChildren<Light>(true).Length==lamps.Length,"Leaked pooled lights.");
                }
                finally { UnityEngine.Object.DestroyImmediate(owner); }
            }
            Inspect(0,false);
            Inspect(0,true);
            Inspect(1,false);
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void DockRacksFollowTheObservedPier()
        {
            // Use the same native fit witness as test_prefab.test_flight_plates.
            var source=RidgeKit.RequirePrefab("FreightRack").GetComponent<LODGroup>().GetLODs();
            float bank=(RidgeCoast.BankHeight-RidgeCoast.Water)*.001f;
            var works=Resources.Load<Material>("Valley/RidgeWorks");
            foreach (Side side in new[]{Side.Custodians,Side.FarShore})
            {
                var ground=RidgeMap.Reference;
                var native=ground.Scale.For(side,Hull.Dock);
                var adapted=ground.Scale.With(new RidgeScaleEdit(native.Key,
                    native.Width*11/10,native.Depth*12/10,native.Height*13/10));
                string kit=side==Side.Custodians ? "DockCU" : "DockFS";
                var owner=new GameObject("Rack face witness");
                try
                {
                    using var motion=new RidgeMotion();
                    using var fleet=new RidgeFleetView(owner.transform,new RidgeLocalSettings(new[]{"-batchmode"}));
                    foreach (var chart in new[]{ground,ground.WithScale(adapted)})
                    {
                        var size=chart.Scale.For(side,Hull.Dock);
                        var fit=new Vector3((float)size.Width/size.SourceWidth,(float)size.Height/size.SourceHeight,
                            (float)size.Depth/size.SourceDepth);
                        var offset=Vector3.back*(RidgePier.For(chart.Scale).Offset*.001f);
                        var dock=new Contact { Id=1,Kind=Hull.Dock,Health=1,Maximum=1,
                            X=RidgeLayout.OriginX,Y=chart.MainY,Heading=737,BuildTicks=1,Sighting=1 };
                        var report=new DuelView { Seat=0,Map=Arena.Ridge,Layout=chart,Units=new[]{dock} }
                            .PairedView(side,side==Side.Custodians ? Side.FarShore : Side.Custodians);
                        LODGroup[] Active(string name)=>Array.FindAll(owner.GetComponentsInChildren<LODGroup>(),
                            item=>item.name==name);
                        void Present()
                        {
                            motion.Advance(report,null!,0,0,true);
                            fleet.Present(report,motion);
                        }
                        void Inspect()
                        {
                            var racks=Active("FreightRack");
                            Check(racks.Length==2 && Active(kit).Length==0,"Expected two racks on an unfinished dock.");
                            var deck=motion[dock.Id];
                            var inverse=Quaternion.Inverse(deck.Rotation);
                            var sides=new HashSet<int>();
                            foreach (var rack in racks)
                            {
                                int sign=Vector3.Dot(rack.transform.position-deck.Position,deck.Rotation*Vector3.right)<0 ? -1 : 1;
                                Check(sides.Add(sign),"Both racks obstruct the same flank.");
                                var levels=rack.GetLODs();
                                Check(levels.Length==source.Length,"Missing rack LOD.");
                                for (int level=0;level<levels.Length;level++)
                                {
                                    var renderer=levels[level].renderers[0];
                                    var frame=renderer.GetComponent<MeshFilter>();
                                    var mesh=source[level].renderers[0].GetComponent<MeshFilter>().sharedMesh;
                                    Check(frame.sharedMesh==mesh && renderer.sharedMaterial==works,"Wrong freight rack native binding.");
                                    var foot=new Vector3(0,mesh.bounds.min.y,0);
                                    var seat=new Vector3(sign*6,bank,-4);
                                    foreach (var point in new[]{foot,foot+Vector3.right,foot+Vector3.up,foot+Vector3.forward})
                                    {
                                        var actual=inverse*(frame.transform.TransformPoint(point)-deck.Position);
                                        var expected=offset+Vector3.Scale(seat+point-foot,fit);
                                        Check(Vector3.Distance(actual,expected)<.001f,
                                            $"{side}/{mesh.name} rack fit expected {expected}, got {actual}.");
                                    }
                                }
                            }
                        }

                        Present();
                        Inspect();
                        fleet.Clear();
                        Present();
                        Inspect();
                        dock.BuildTicks=0;
                        Present();
                        Check(Active("FreightRack").Length==0 && Active(kit).Length==1,
                            "Commissioning racks survived completion or hid the completed dock.");
                    }
                }
                finally { UnityEngine.Object.DestroyImmediate(owner); }
            }
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void LandingFollowsInstalledDock()
        {
            // Use the production bank-cut fixture. Decode the surface record
            // independently at the service stand and on both dry shoulders.
            void CheckSite(int seat,int bearing,bool scaled)
            {
                var (report,unit,site)=ValleyMeshDataTests.TidalFixture(seat,bearing,scaled,scaled,
                    (map,p)=>!RidgeFootingCuts.TryService(map,p,out _,out _));
                var index=new RidgeFootingCuts.Index();
                void Expect(bool present)
                {
                    index.Observe(report);
                    Check(index.Grid.w==(present ? 1 : 0) && (index.Texels>0)==present,
                        "Visible landing disagrees with its installed dock.");
                }
                Expect(true);
                Check(!index.Observe(report),"Static landing rebuilt.");
                var pixels=new Color[index.Texels];
                index.Write(pixels);
                var axis=pixels[0];
                var shape=pixels[1];
                var map=report.Layout;
                var pier=site.Pier;
                Check(shape.a==0 && Mathf.Abs(shape.r-pier.DockHalf*.001f)<.001f &&
                    Mathf.Abs(shape.g-pier.DryLength*.001f)<.001f &&
                    Mathf.Abs(shape.b-(scaled ? 2.75f : 2.5f))<.001f,"Dock emitted a cut or stale dimensions.");
                var walls=new ValleyMesh();
                index.Line(map,walls);
                Check(!walls.HasFaces,"A dry approach added an obstacle.");

                void Probe(int along,int lateral)
                {
                    var position=site.At(along,lateral);
                    var p=RidgeField.World(position.X,position.Y,map.Station);
                    float x=p.x-axis.r,z=p.z-axis.g;
                    Check(Mathf.Abs(x*axis.b+z*axis.a-lateral*.001f)<.003f &&
                        Mathf.Abs(z*axis.b-x*axis.a-(along+pier.DryLength)*.001f)<.003f,
                        "A loading face slipped off the sill.");
                    int width=(int)index.Grid.y,stride=1+width*width/4;
                    int cx=Mathf.FloorToInt(p.x*index.Grid.z),cz=Mathf.FloorToInt(p.z*index.Grid.z);
                    int start=3+(int)index.Grid.x+1;
                    for(int page=start;page<index.Texels;page+=stride)
                    {
                        int u=cx-width*(int)pixels[page].r,v=cz-width*(int)pixels[page].g;
                        if(u<0 || v<0 || u>=width || v>=width)continue;
                        int slot=v*width+u;
                        Check(pixels[page+1+slot/4][slot%4]==1,"Missing landing cell.");
                        return;
                    }
                    throw new InvalidOperationException("Missing landing page.");
                }
                Probe(-pier.ServiceDistance,0);
                Probe(-pier.DryLength-6900,0);
                Probe(-2100,pier.DockHalf+11600);
                Probe(-2100,-pier.DockHalf-11600);
                Check(RidgeFootingCuts.FirmBounds(site)==site.Bounds(-pier.DryLength-2200,0,pier.DockHalf+2600),
                    "Firm shoulder left the installed dry side.");
                Check(!RidgeFootingCuts.TryService(map,site,out _,out _),"Ungrounded turn without a facing woodlot.");
                Probe(-3000,pier.DockHalf+4300);
                Probe(-3000,-pier.DockHalf-4300);
                unit.Heading=(site.Heading+1800)%3600;
                Expect(false);
                unit.Heading=site.Heading;
                unit.BuildTotal=10;
                unit.BuildTicks=6;
                Expect(false);
                unit.BuildTicks=1;
                Expect(false);
                report.SwitchPairedViewer(1-seat);
                Expect(false);
                unit.BuildTicks=0;
                Expect(true);
                unit.Seat=1-seat;
                Expect(true);
                var flush=new Color[index.Texels];
                index.Write(flush);
                Check(flush[0]==axis && flush[1]==shape,"The flush landing lost its working lane.");
                unit.Seat=seat;
                unit.Health=0;
                Expect(false);
                unit.Health=1;
                Expect(true);
                report.Units=Array.Empty<Contact>();
                Expect(false);
            }
            CheckSite(0,0,false);
            CheckSite(1,3527,true);

            // Inspect a real turn against the current public stand before
            // probing a private overlay and an observer change.
            var (chart,dock)=ValleyMeshDataTests.CurvedService();
            var body=new Contact { Id=21,Kind=Hull.Dock,Seat=0,Health=1,
                X=dock.X,Y=dock.Y,Heading=dock.Heading,BuildTotal=10,BuildTicks=0 };
            var v=new DuelView { Seat=0,Map=Arena.Ridge,Layout=chart,Units=new[]{body} }
                .PairedView(Side.Custodians,Side.FarShore);
            var grid=new RidgeFootingCuts.Index();
            Check(grid.Observe(v) && grid.Grid.w==2 && !grid.Observe(v),"Missing or rebuilt service bend.");
            var data=new Color[grid.Texels];
            grid.Write(data);
            var turn=data[3];
            Check(data[2]==data[0] && turn.a==0 && turn.r==-RidgeSettlements.DriveHalfWidth &&
                turn.g>=2*RidgeSettlements.DriveReach && turn.g<=RidgeCoast.Slope*.001f &&
                Mathf.Abs(turn.b)>.01f && 3*Mathf.Abs(turn.b)<=turn.g+.001f,
                $"Installed run missed the sheltered approach, {turn}.");
            int dry=dock.Pier.DryLength;
            var end=dock.At(-dry-Mathf.RoundToInt(1000*turn.g),Mathf.RoundToInt(1000*turn.b));
            bool facing=false;
            int setback=(int)(1000*RidgeSettlements.DriveHalfWidth)+RidgeLayout.Clearance;
            for(int id=0;id<RidgeFeature.Limit;id++)
            {
                if(!RidgeFeature.IsGrove(id) || !RidgeFeature.Exists(chart,id)) continue;
                foreach(var edge in chart.GroveLips(id))
                {
                    bool horizontal=edge.T==edge.B;
                    int gap=horizontal ? (end.Y-edge.T)*Math.Sign(dock.DY) : (end.X-edge.L)*Math.Sign(dock.DX);
                    bool beside=horizontal ? edge.L<=end.X+1 && edge.R>=end.X-1 :
                        edge.T<=end.Y+1 && edge.B>=end.Y-1;
                    if(beside && Math.Abs(gap-setback)<=1) facing=true;
                }
            }
            Check(facing && !chart.Blocked(end.X,end.Y),"Turn missed the actual outer canopy edge.");
            for (int i=0;i<=200;i++)
            {
                float t=i/200f;
                float d=Mathf.Lerp(-turn.r,turn.g,t);
                int x=Mathf.RoundToInt(turn.b*1000*t*t*(3-2*t));
                for (int j=-2;j<=2;j++)
                {
                    var p=dock.At(-dry-Mathf.RoundToInt(1000*d),x+j*1000);
                    Check(!chart.Blocked(p.X,p.Y) && chart.Grade(p.X,p.Y)>RidgeCoast.Water,
                        "Service track crossed a public obstruction.");
                }
            }
            // Deliberately overlay a private obstacle on the bend. The
            // public survey must stay identical across both evaluations.
            var middle=dock.At(-dry-Mathf.RoundToInt(500*(turn.g-turn.r)),Mathf.RoundToInt(500*turn.b));
            var obstacle=new RidgeSite(54,1,Hull.Tower,middle.X,middle.Y);
            var occupied=chart.WithSites(new[]{obstacle});
            Check(occupied.Blocked(obstacle.X,obstacle.Y) &&
                RidgeFootingCuts.TryService(occupied,dock,out float reach,out float bend) &&
                reach==turn.g && bend==turn.b,"A private site altered the approach.");
            body.BuildTicks=1;
            Check(grid.Observe(v) && grid.Texels==0,"An incomplete pier kept its lane.");
            v.SwitchPairedViewer(1);
            Check(grid.Observe(v) && grid.Texels==0,"Unreported installation left a lane.");
            body.BuildTicks=0;
            Check(grid.Observe(v) && grid.Grid.w==2,"A complete public installation lost its bend.");
            v.Units=Array.Empty<Contact>();
            Check(grid.Observe(v) && grid.Grid.w==0 && grid.Texels==0,"Retired lane remained bound.");

            // The two straight lanes terminate against real dry obstructions.
            // Check both crews at a cardinal installation and an oblique one.
            void Lane(bool cardinal)
            {
                var (survey,site)=ValleyMeshDataTests.StraightService(cardinal);
                int bearing=site.Heading;
                Check((bearing%RidgeHeading.QuarterTurn==0)==cardinal,"Wrong installed service bearing.");
                int x=site.X,y=site.Y;
                var pier=site.Pier;
                const int half=(int)(RidgeSettlements.DriveHalfWidth*1000);
                bool Clear(int distance)
                {
                    var middle=site.At(-pier.DryLength-distance);
                    if(!survey.Coast.Dry(middle.X,middle.Y,half,half)) return false;
                    for(int j=-1;j<=1;j++)
                    {
                        var p=site.At(-pier.DryLength-distance,j*half);
                        if(survey.Blocked(p.X,p.Y) || survey.Grade(p.X,p.Y)<=RidgeCoast.Water) return false;
                    }
                    return true;
                }
                int expected=half;
                Check(Clear(expected),"The start of the drive is blocked.");
                while(expected+500<=RidgeCoast.Slope && Clear(expected+500)) expected+=500;
                Check(expected>=2000*RidgeSettlements.DriveReach && expected<RidgeCoast.Slope &&
                    !Clear(expected+500),"Missing obstructed service control.");
                var contact=new Contact { Id=1,Kind=Hull.Dock,Seat=0,Health=1,
                    X=x,Y=y,Heading=bearing };
                var view=new DuelView { Seat=0,Map=Arena.Ridge,Layout=survey,Units=new[]{contact} }
                    .PairedView(Side.FarShore,Side.Custodians);
                foreach(int seat in new[]{0,1})
                {
                    contact.Seat=seat;
                    var receiver=new RidgeFootingCuts.Index();
                    Check(receiver.Observe(view) && receiver.Grid.w==2,"Missing installed service track.");
                    var rows=new Color[receiver.Texels];
                    receiver.Write(rows);
                    Check(rows[3].r==-RidgeSettlements.DriveHalfWidth && rows[3].b==0 &&
                        Mathf.Abs(rows[3].g*1000-expected)<1,$"Wrong service track at {bearing}: {rows[3]}");
                    Check(receiver.Observe(null) && receiver.Texels==0,"Dock wear survived its report.");
                }
            }
            Lane(cardinal:true);
            Lane(cardinal:false);

            // The old west-facing control can still snap but its sill is
            // unsupported. A pointer projection alone cannot secure a lane.
            Check(RidgeMap.TryRollBoard(-1241888511,false,RidgeConfig.Standard.CoverCount,
                null,out var prior),"Missing west-facing projection control.");
            var rejected=prior.WithSites(Array.Empty<RidgeSite>());
            var home=rejected.Pad(rejected.Homelands[0]);
            int projections=0;
            foreach(var point in rejected.Coast.Beaches(home.X,home.Y,true))
            {
                if(point.Region!=0) continue;
                if(!rejected.Coast.TryDock(point.X,point.Y,out var west,heading:2700) ||
                    west.Region!=0 || RidgeFootingCuts.TryService(rejected,west,out _,out _)) continue;
                var shoe=west.Pier;
                var centre=west.At((-shoe.DryLength-1)/2);
                var sill=new RidgeSite(0,0,Hull.Dock,centre.X,centre.Y,shoe.DockHalf,
                    shoe.DryLength/2,west.Heading,rejected.Scale);
                if(sill.Grade(rejected).High<=RidgeCoast.BankHeight) continue;
                Check(!rejected.Fits(RidgeSiting.Site(rejected,21,0,Hull.Dock,west.X,west.Y,west.Heading)),
                    "Unsupported west-facing projection accepted as a fitted pier.");
                projections++;
            }
            Check(projections>0,"Lost the obstructed west-facing control.");
        }


        // Test each offered pad, independently of its occupant. A moved or
        // reversed building may not leave a false trail to the stockpile.
        private static void CheckLoadingRun(RidgeMap survey,int pad,int seat,Material paint,Transform root)
        {
            Check(survey.AcceptsHome(pad) && RidgeLayout.HomelandPad(RidgeLayout.HomelandIndex(pad))==pad,
                "Receiver pad did not round-trip through the public survey.");
            var p=survey.Pad(pad);
            var contact=new Contact{Id=1,Seat=seat,Kind=Hull.Base,Health=1,X=p.X,Y=p.Y};
            var site=new RidgeSite(contact);
            var map=survey.WithSites(new[]{site});
            var view=new DuelView{Map=Arena.Ridge,Layout=map,Seat=1-seat}.PairedView();
            var receiver=new RidgeFootingCuts.Index();
            var plants=new RidgePlanting(paint,0,false);
            var tile=new ValleyMesh();
            int node=RidgeLayout.HomeNode(pad);
            var swapped=new RidgeSite(contact.Id,1-seat,Hull.Base,p.X,p.Y,scale:site.Scale);
            var other=new RidgeFootingCuts.Receiver(survey,swapped);
            Check(other.Run>0 && other.Source==node,
                $"Changing the reported owner moved the disclosed service face at pad {pad}.");
            var load=survey.PickupAt(node,RidgeLayout.SlotCount/2);
            var worker=RidgeField.World(load.X,load.Y,survey.Station);
            worker.y=.001f*survey.Grade(load.X,load.Y);
            var front=RidgeField.World(p.X,p.Y,survey.Station);
            var edge=worker+Vector3.right*site.LocalHalfX*.002f;
            // Stage juvenile crowns at the loading socket and beyond the
            // verge. A mature crown can reach the HQ wall even when the
            // receiver faces away. This control isolates the loading run.
            const float juvenileHeight=3;
            Check(!survey.HighlandRoot(load.X,load.Y),"Control overlaps a solid tree.");
            foreach(var at in new[]{worker,edge})
                ValleyTerrain.Crown(tile,tile,at,2,juvenileHeight,0,1);
            plants.Add(tile,root);
            var planes=GeometryUtility.CalculateFrustumPlanes(Matrix4x4.Ortho(-100,100,-100,100,-100,100)
                *Matrix4x4.Translate(-front));
            void Observe(bool present,bool joined)
            {
                view.Units=present ? new[]{contact} : Array.Empty<Contact>();
                receiver.Observe(view);
                Check(receiver.Grid.w==(joined ? 4 : present ? 1 : 0),"Lost or invented loading bay.");
                var lining=new ValleyMesh();
                receiver.Line(map,lining);
                if(!present || joined)
                    Check(lining.HasFaces==present,"Stale or missing observed grading.");
                if (present)
                {
                    var rows=new Color[receiver.Texels];
                    receiver.Write(rows);
                    int table=2*receiver.PadCount;
                    var row=rows[table];
                    int sign=load.Y<p.Y ? -1 : 1;
                    Check((joined ? row.a*sign>0 : row.a==0) && row.b>0,
                        "Loading run ignored its actual working face or a moved HQ.");
                    if(joined)
                    {
                        var source=survey.Site(node);
                        var tray=RidgeField.World(source.X,source.Y,survey.Station);
                        var size=site.Scale.DryOre(source.Type);
                        Check(Mathf.Abs(row.a)>=row.b && Mathf.Abs(row.a)<=1.4f*row.b && rows[table+1].a==0,
                            "Door wear ran through the work yard.");
                        // The RGBAFloat table stores single-precision metres.
                        // Compare like fields exactly. Mono can keep an inline
                        // millimetre product wider than its stored value.
                        bool Bed(int x,int y,int halfX,int halfY)
                        {
                            var centre=RidgeField.World(x,y,survey.Station);
                            var extent=new Vector2(halfX*.001f,halfY*.001f);
                            return rows[2].r==centre.x && rows[2].g==centre.z &&
                                rows[3].r==extent.x && rows[3].g==extent.y;
                        }
                        Check(Bed(source.X,source.Y,size.HalfX,size.HalfY),
                            $"Pickup {node} bed ({rows[2].r:R},{rows[2].g:R}) half ({rows[3].r:R},{rows[3].g:R}) missed "+
                            $"its observed load ({tray.x:R},{tray.z:R}) half ({size.HalfX},{size.HalfY}) mm.");
                        Check(!Bed(source.X+1,source.Y,size.HalfX,size.HalfY) &&
                            !Bed(source.X,source.Y,size.HalfX,size.HalfY-1),
                            "A millimetre displacement or undersized pickup bed passed.");
                        var give=site.Delivery(RidgeLayout.SlotCount/2,sign<0);
                        var door=RidgeField.World(give.X,give.Y,survey.Station);
                        float Outer(int i)
                        {
                            float t=(rows[i].g-door.z)/(worker.z-door.z);
                            Check(t>0 && t<1,"Transfer shoulder lies beyond a real stop.");
                            return rows[i].r-Mathf.Lerp(door.x,worker.x,t);
                        }
                        float left=Outer(4),right=Outer(6);
                        Check(left<0 && right>0 && rows[5].r+rows[7].r>right-left &&
                            rows[5].r<row.r && rows[7].r<row.r && rows[5].a<0 && rows[7].a<0,
                            "Transfer shoulders missed the haul bearing or cleared the verge.");
                        for(int k=1;k<receiver.PadCount;k++)
                            Check(!receiver.Opening(k,out _),"Transfer cut the ground.");
                    }
                    for(int j=0;joined && j<RidgeLayout.SlotCount;j++)
                    {
                        var take=survey.PickupAt(node,j);
                        var give=site.Delivery(j,sign<0);
                        var apron=new RidgeFootingCuts.Receiver(survey,site);
                        Check(Math.Abs(1000*Mathf.Abs(row.r-row.g*j)-Math.Abs(give.X-p.X))<1 &&
                            Math.Abs(1000*row.b-(sign*(give.Y-p.Y)-site.LocalHalfY))<1 &&
                            Math.Abs(1000*(rows[2].g+sign*(rows[3].g+row.b))-(survey.MainY-take.Y))<1 &&
                            apron.Verge((take.X-p.X)*.001f,apron.Run)<.001f &&
                            apron.Verge((give.X-p.X)*.001f,row.b)<.001f,
                            "Baked work bay missed a real pickup or drop.");
                    }
                }
                plants.Occupied(view,Span<float>.Empty);
                int opening=0,verge=0;
                plants.Inspect(worker+10*Vector3.up,100,planes,(_,_,poses,start,count)=>{
                    for(int j=start;j<start+count;j++)
                    {
                        var foot=poses[j].MultiplyPoint3x4(Vector3.zero);
                        if(foot==worker) opening++;
                        else if(foot==edge) verge++;
                    }
                });
                Check(opening==(joined ? 0 : 2) && verge==2,
                    $"Pad {pad}: heading {contact.Heading}, offset {contact.X-p.X} mm, " +
                    $"reported={present}, joined={joined}, opening parts={opening}, verge parts={verge}.");
            }
            Observe(false,false);
            Observe(true,true);
            contact.Heading=1800;
            Observe(true,false);
            contact.Heading=0;
            contact.X+=RidgeLayout.Clearance;
            Observe(true,false);
            contact.X=p.X;
            Observe(true,true);
            Observe(false,false);
        }

        // Staged low vegetation and stone together on a real rotated plate's
        // working side. Neither the layout alone nor a stale observer may thin
        // it. Keep the outer corner and stone even under current sight.
        private static void CheckHeadquartersBed()
        {
            var root=new GameObject("Reported HQ verge");
            var paint=new Material(Resources.Load<Shader>("Valley/ValleySurface"));
            try
            {
                var survey=RidgeMap.Reference;
                Check(!survey.Homelands.IsEmpty && survey.PairedDrawCount>0,"Missing headquarters controls.");
                var pads=survey.Homelands;
                for(int i=0;i<pads.Length;i++)
                    CheckLoadingRun(survey,pads[i],i%RidgeCapacity.PairedSeats,paint,root.transform);
                var pair=survey.PairedHomes(0);
                foreach(int seat in new[]{0,1})
                {
                    var p=survey.Pad(seat==0 ? pair.First : pair.Second);
                    var unit=new Contact{Id=1,Seat=seat,Kind=Hull.Base,Health=1,X=p.X,Y=p.Y,Heading=seat==0 ? 417 : 2572};
                    var site=new RidgeSite(unit);
                    var map=survey.WithSites(new[]{site});
                    var view=new DuelView{Map=Arena.Ridge,Layout=map,Seat=1-seat}.PairedView();
                    // On a rotated plate, expose any stone crossing a service
                    // stand or a floating strip left by a reversed face.
                    var fill=new ValleyMesh();
                    var pos=RidgeField.World(site.X,site.Y,map.Station);
                    pos.y=site.Foundation(map).Floor*.001f+RidgeIndustry.PadHeight;
                    RidgeFootingCuts.Shoulder(map.Survey,fill,site,pos,Quaternion.Euler(0,.1f*site.Heading,0));
                    Check(fill.HasFaces,"No graded contact at a headquarters.");
                    var mesh=fill.Bake("HQ fill",true);
                    try
                    {
                        foreach(var v in mesh.vertices)
                        {
                            var q=site.ToLocal(RidgeLayout.OriginX+v.x*1000d,map.MainY-v.z*1000d);
                            var edge=Math.Max(Math.Abs(q.X)-site.LocalHalfX,Math.Abs(q.Y)-site.LocalHalfY);
                            Check(edge>=-47 && edge<site.Scale.Service(Hull.Worker),"Shoulder reached a worker stand.");
                        }
                        foreach(var n in mesh.normals) Check(n.y>0,"Reversed or empty fill face.");
                    }
                    finally { UnityEngine.Object.DestroyImmediate(mesh); }
                    var plants=new RidgePlanting(paint,0,false);
                    var tile=new ValleyMesh();
                    Vector3 At(int x,int y)
                    {
                        var point=site.ToWorld(x,y);
                        return RidgeField.World(point.X,point.Y,map.Station);
                    }
                    var edgePoint=At(site.LocalHalfX-1300,-site.LocalHalfY-1100);
                    tile.AddStand("NurseryGreen",Matrix4x4.TRS(edgePoint,Quaternion.identity,Vector3.one*.25f));
                    var near=At(0,site.LocalHalfY+2000);
                    var outer=At(site.LocalHalfX+5800,site.LocalHalfY+5800);
                    tile.AddStand("NurseryGreen",Matrix4x4.Translate(near));
                    tile.AddStand("NurseryGreen",Matrix4x4.Translate(outer));
                    tile.AddStand("BeachcombOre",Matrix4x4.Translate(near));
                    plants.Add(tile,root.transform);
                    var box=GeometryUtility.CalculateFrustumPlanes(Matrix4x4.Ortho(-100,100,-100,100,-100,100)
                        *Matrix4x4.Translate(-near));
                    void Expect(bool visible)
                    {
                        view.Units=visible ? new[]{unit} : Array.Empty<Contact>();
                        plants.Occupied(view,Span<float>.Empty);
                        int front=0,edge=0,flank=0;
                        plants.Inspect(near+Vector3.up*10,100,box,(_,_,poses,start,count)=>{
                            for(int i=start;i<start+count;i++)
                            {
                                var foot=poses[i].MultiplyPoint3x4(Vector3.zero);
                                if(foot==near) front++;
                                else if(foot==outer) edge++;
                                else if(foot==edgePoint) flank++;
                            }
                        });
                        Check(front==(visible ? 1 : 2) && edge==1 && flank==1,"Wrong rotated foreground or hidden HQ disturbance.");
                    }
                    Expect(false);
                    Expect(true);
                    Expect(false);
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(paint);
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        // A folding plant, a pending destination and an unseen rival must
        // not leave grading in the next report. Exercise both seat orders.
        private static void CheckCampusGrading()
        {
            var map=RidgeMap.Reference;
            foreach(int cu in new[]{0,1})
            {
                int fs=1-cu;
                // Exchange the physical origins independently of the actor IDs.
                var homes=map.Homelands.ToArray();
                int civicIndex=Array.FindLastIndex(homes,p=>map.TryCampusForHome(p,2,out _));
                int shopIndex=Array.FindIndex(homes,p=>civicIndex>=0 && p!=homes[civicIndex] && map.TryCampusForHome(p,0,out _));
                Check(civicIndex>=0 && shopIndex>=0,"Missing separate civic and travelling support origins.");
                int civic=homes[civicIndex],travelling=homes[shopIndex];
                var pos=map.CampusForHome(civic,2);
                var hall=new CampusReport{Phase=SitePhase.Cold,X=pos.X,Y=pos.Y};
                var depot=map.CampusForHome(civic,3);
                var folded=map.CampusForHome(travelling,0);
                var shop=new CampusReport{Phase=SitePhase.Cold,X=folded.X,Y=folded.Y};
                var view=new DuelView{Map=Arena.Ridge,Layout=map,Seat=fs,HomeWorks=shop}.PairedView(
                    cu==0 ? Side.Custodians : Side.FarShore, cu==1 ? Side.Custodians : Side.FarShore);
                var index=new RidgeFootingCuts.Index();
                void Expect(int count)
                {
                    Check(index.Observe(view) && index.PadCount==count,"Wrong published apron membership.");
                    for(int i=0;i<count;i++) Check(!index.Opening(i,out _),"A campus excavated ground.");
                    Check(!index.Observe(view),"Steady campus rebuilt.");
                    var contact=new ValleyMesh();
                    index.Line(map,contact);
                    if(count!=1) Check(contact.HasFaces==(count!=0),"Lost or stale campus contact.");
                }
                Expect(0);
                view.Campuses[cu]=hall;
                Expect(8);
                var pixels=new Color[index.Texels];
                index.Write(pixels);
                var hub=RidgeField.World(depot.X,depot.Y,map.Station);
                Check(pixels[8].r==hub.x && pixels[8].g==hub.z &&
                    Mathf.Abs(pixels[9].b-map.Grade(depot.X,depot.Y)*.001f-.18f)<.001f &&
                    Mathf.Abs(pixels[14].r-hub.x+.42f)<.001f,"Depot apron missed the installed arch.");
                hall.Pending=true; hall.TargetX=depot.X; hall.TargetY=depot.Y;
                view.Campuses[cu]=hall;
                Check(!index.Observe(view),"A requested site changed occupied ground.");
                hall.Pending=false; hall.Independent=true; hall.Heading=470;
                view.Campuses[cu]=hall;
                Expect(2);
                view.Campuses[cu]=default;
                Expect(0);
                shop.Committed=true;
                view.HomeWorks=view.Campuses[fs]=shop;
                Expect(1);
                view.HomeWorks=view.Campuses[fs]=default;
                Expect(0);
            }
        }

        // Independent linear unpacking of every cell, including empty cells
        // and every key in colliding buckets. Compare to the full site list.
        private static int Verify(RidgeFootingCuts.Index index,DuelView view,DuelView.ContactList expected,bool collisions=false)
        {
            Check(index.Observe(view),"Observation change lost.");
            var grid=index.Grid;
            Check(grid.w==expected.Length,"Unexpected foundation count.");
            if (expected.Length==0)
            {
                Check(grid.Equals(Vector4.zero) && index.Texels==0,"Old grid still bound.");
                return 0;
            }
            var pixels=new Color[index.Texels+2];
            Array.Fill(pixels,Color.white);
            index.Write(pixels);
            Check(pixels[pixels.Length-1].Equals(default(Color)),"Retained stale texel.");
            var again=new Color[pixels.Length];
            index.Write(again);
            Check(pixels.AsSpan().SequenceEqual(again),"Upload changed on reread.");
            int side=(int)grid.y, stride=1+side*side/4;
            var cells=new Dictionary<(int x,int z),List<int>>();
            for (int i=0;i<expected.Length;i++)
            {
                var site=new RidgeSite(expected[i]);
                var p=RidgeField.World(site.X,site.Y,view.Layout.Station);
                var grade=site.Foundation(view.Layout);
                var right=Quaternion.Euler(0,site.Heading*.1f,0)*Vector3.right;
                float reach=Mathf.Min(4.25f,.00053f*Mathf.Min(site.LocalHalfX,site.LocalHalfY));
                if(site.Kind==Hull.Base)
                {
                    // Read the opposite muster and both ends independently.
                    // Each rotated marker rounds two millimetre coordinates.
                    var rear=site.Muster(3);
                    var a=site.Delivery(0,false);
                    var b=site.Delivery(RidgeLayout.SlotCount-1,false);
                    var span=new Vector2(b.X-a.X,b.Y-a.Y).magnitude;
                    reach=Mathf.Abs(pixels[2*i+1].a);
                    Check(Math.Abs(reach*1000-site.Distance(rear.X,rear.Y)-span*.5)<3,
                        "The reported HQ apron missed its worker frontage.");
                }
                bool cut=grade.Cut*.001f>=RidgeIndustry.PadHeight-.04f;
                Check(pixels[2*i].Equals(new Color(p.x,p.z,right.x,right.z)) &&
                    pixels[2*i+1].Equals(new Color(site.LocalHalfX*.001f,site.LocalHalfY*.001f,
                        grade.Floor*.001f+RidgeIndustry.PadHeight,cut?reach:-reach)),"Wrong oriented plate or grade.");
                float dx=site.HalfX*.001f+reach, dz=site.HalfY*.001f+reach;
                for (int z=Mathf.FloorToInt((p.z-dz)*grid.z);z<=Mathf.FloorToInt((p.z+dz)*grid.z);z++)
                for (int x=Mathf.FloorToInt((p.x-dx)*grid.z);x<=Mathf.FloorToInt((p.x+dx)*grid.z);x++)
                {
                    if (!cells.TryGetValue((x,z),out var list)) cells[(x,z)]=list=new List<int>();
                    list.Add(i+1);
                }
            }
            int peak=0,empty=0,shared=0;
            int table=3*expected.Length;
            int next=table+(int)grid.x+1;
            for (int b=0;b<=grid.x;b++)
            {
                var range=pixels[table+b];
                if (range.b==0) { empty++; continue; }
                Check(range.b==next && range.a>range.b && range.a<=index.Texels,"Invalid bucket extent.");
                var previous=(int.MinValue,int.MinValue);
                for (;next<range.a;next+=stride)
                {
                    int px=(int)pixels[next].r,pz=(int)pixels[next].g;
                    uint h=unchecked((uint)px*0x9e3779b1u ^ (uint)pz*0x85ebca77u);
                    Check(((h^(h>>16)) & (uint)grid.x)==b && (px,pz).CompareTo(previous)>0,"Wrong hash or sort.");
                    previous=(px,pz);
                    if (next==range.b) Check(px==range.r && pz==range.g,"Wrong bucket head.");
                    else shared++;
                    for (int j=0;j<side*side;j++)
                    {
                        var key=(px*side+j%side,pz*side+j/side);
                        int tag=(int)pixels[next+1+j/4][j%4];
                        if (!cells.TryGetValue(key,out var list)) { Check(tag==0,"Spurious occupied cell."); continue; }
                        cells.Remove(key);
                        peak=Math.Max(peak,list.Count);
                        if (list.Count==1) Check(tag==list[0],"Wrong single pad.");
                        else
                        {
                            Check(tag<0 && pixels[-tag].r==list.Count,"Wrong overlap count.");
                            for (int k=1;k<=list.Count;k++)
                                Check(pixels[-tag+k/4][k%4]==list[k-1],"Wrong local candidate.");
                        }
                    }
                }
            }
            Check(cells.Count==0,"Missing occupied cells.");
            if (collisions) Check(shared>0 && empty>0,"Fixture needs empty and colliding buckets.");
            return peak;
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void StorageAndWorkFollowLocalOccupancy()
        {
            var index=new RidgeFootingCuts.Index();
            var view=new DuelView { Map=Arena.Ridge,Layout=RidgeMap.Reference }.PairedView();
            Contact[] Corners(int d) => new[] { Plate(1,-d,-d),Plate(2,d,d) };
            view.Units=Corners(32000);
            Check(Verify(index,view,view.Units)==1,"Separated sites overlapped.");
            int near=index.Texels;
            view.Units=Corners(8192000);
            Check(Verify(index,view,view.Units)==1 && near==index.Texels && near<256,"Allocation followed empty land.");
            var district=new Contact[64];
            for (int i=0;i<5;i++) district[i]=Plate(i+1,-8000+i*150,8000-i*140,Hull.Tower,i*215);
            for (int i=5;i<district.Length;i++) district[i]=Plate(i+1,32000+24000*(i%8),-48000+24000*(i/8));
            view.Units=district;
            Check(Verify(index,view,district,true)==5,"A crowded border scanned unrelated sites.");
            Array.Resize(ref district,4);
            view.Units=district;
            Check(Verify(index,view,district)==4,"Lost overlap while shrinking.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void CutsFollowReportedSitesAndSurvey()
        {
            CheckHeadquartersBed();
            CheckCampusGrading();
            var index=new RidgeFootingCuts.Index();
            var rival=Plate(1,85000,130000,Hull.Base,137);
            var hidden=Plate(2,-64000,4000);
            var plan=Plate(3,0,0,Hull.Worker);
            plan.Placement=true;
            plan.PlannedKind=Hull.Depot;
            var dead=Plate(4,9000,0);
            dead.Health=0;
            var mobile=Plate(5,12000,0,Hull.Worker);
            var view=new DuelView { Map=Arena.Ridge,Tick=18,
                Layout=RidgeMap.Reference.WithSites(new[]{new RidgeSite(hidden)}),
                Units=new[]{rival,plan,dead,mobile,Plate(6,4000,0,Hull.Dock)} }.PairedView();
            Verify(index,view,new[]{rival});
            view.Tick++;
            Check(!index.Observe(view),"Unchanged camera-independent cuts rebuilt.");
            rival.Sighting++;
            Verify(index,view,new[]{rival});
            view.SwitchPairedViewer(1);
            Verify(index,view,new[]{rival});
            view.SwitchPairedViewer(1);
            Check(!index.Observe(view),"Equal replacement directory rebuilt the same cuts.");
            var original=view.Participants[0];
            view.Participants[0]=new RidgeIdentity(original.Team,Side.FarShore,original.Controller);
            Verify(index,view,new[]{rival});
            view.Participants[0]=original;
            Verify(index,view,new[]{rival});
            view.Units=new[]{hidden};
            Verify(index,view,view.Units);
            view.Units=Array.Empty<Contact>();
            Verify(index,view,view.Units);
            view.Units=new[]{rival};
            Verify(index,view,view.Units);
            view.Layout=RidgeMap.Generate(seed:1);
            view.Tick=0;
            Verify(index,view,view.Units);
            rival.Heading=917;
            Verify(index,view,view.Units);
            Check(index.Observe(null) && index.Texels==0 && !index.Observe(null),"Reset retained observed sites.");
            Verify(index,view,view.Units);
            // The survey and the observer's contact list are independent.
            // Keep the reported HQ across the survey change, then withdraw
            // its report and confirm no foundation remains bound.
            view.Layout=RidgeMap.Reference;
            Verify(index,view,new[]{rival});
            view.Units=Array.Empty<Contact>();
            Verify(index,view,Array.Empty<Contact>());
        }
    }
}
