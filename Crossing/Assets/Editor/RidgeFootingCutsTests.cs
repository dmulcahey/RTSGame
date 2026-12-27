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
            new Contact { Id=id,Seat=1,WorldScale=true,Kind=kind,Health=10,Heading=heading,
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
                var (report,unit,_)=ValleyMeshDataTests.TidalFixture(seat,seat==0 ? 73 : 3527,true,false);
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
        public void LandingFollowsInstalledDock()
        {
            // Use the production bank-cut fixture. Decode the surface record
            // independently at the service stand and on both dry shoulders.
            void CheckSite(int seat,int bearing,bool scaled)
            {
                var (report,unit,site)=ValleyMeshDataTests.TidalFixture(seat,bearing,scaled,scaled);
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
                    int start=2+(int)index.Grid.x+1;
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
                unit.BuildTicks=5;
                Expect(true);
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

            // Recorded west sill and actors on the working Headlands shore.
            // Inspect the packed turn against the immutable public lot before
            // probing a private overlay and an observer change.
            var chart=RidgeMap.Generate(68231).WithFrontier(true,true).WithCoast().WithHeadlands().AtScale();
            Check(chart.Coast!.TryDock(-218950,-439000,out var dock,heading:0),"Missing west berth.");
            var body=new Contact { Id=21,Kind=Hull.Dock,Seat=0,Health=1,WorldScale=true,
                X=dock.X,Y=dock.Y,Heading=dock.Heading,BuildTotal=10,BuildTicks=5 };
            var v=new DuelView { Seat=0,Map=Arena.Ridge,Layout=chart,Units=new[]{body} }
                .PairedView(Side.Custodians,Side.FarShore);
            var grid=new RidgeFootingCuts.Index();
            Check(grid.Observe(v) && grid.Grid.w==2 && !grid.Observe(v),"Missing or rebuilt service bend.");
            var data=new Color[grid.Texels];
            grid.Write(data);
            var turn=data[3];
            var lot=chart.Grove(0,17);
            Check(data[2]==data[0] && turn.a==0 && turn.r==-RidgeSettlements.DriveHalfWidth &&
                Mathf.Abs(turn.g-51.55f)<.002f && Mathf.Abs(turn.b-8.2f)<.002f,
                $"Installed run missed the sheltered approach, {turn}.");
            int dry=dock.Pier.DryLength;
            var end=dock.At(-dry-Mathf.RoundToInt(1000*turn.g),Mathf.RoundToInt(1000*turn.b));
            Check(end.X>lot.X && end.X<lot.X+lot.Width && end.Y<lot.Y-lot.Depth,
                "Run terminated in the canopy.");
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
            var obstacle=new RidgeSite(true,54,1,Hull.Tower,-215000,-400000);
            var occupied=chart.WithSites(new[]{obstacle});
            Check(occupied.Blocked(obstacle.X,obstacle.Y) &&
                RidgeFootingCuts.TryService(occupied,dock,out float reach,out float bend) &&
                reach==turn.g && bend==turn.b,"A private site altered the approach.");
            v.SwitchPairedViewer(1);
            Check(grid.Observe(v) && grid.Texels==0,"Unreported installation left a lane.");
            body.BuildTicks=0;
            Check(grid.Observe(v) && grid.Grid.w==2,"A complete public installation lost its bend.");
            v.Units=Array.Empty<Contact>();
            Check(grid.Observe(v) && grid.Grid.w==0 && grid.Texels==0,"Retired lane remained bound.");

            // Staged contacts on the two recorded Estuary working faces.
            // The older rectangle misses both. Bound the run by the first
            // real obstruction and check both crews receive the same lane.
            Check(RidgeMap.TryRollBoard(-1241888511,false,RidgeConfig.Standard.CoverCount,null,out var roll) &&
                roll.Estuary,"Missing working coast.");
            var survey=roll.AtScale().Survey;
            void Lane(int x,int y,int bearing,int expected)
            {
                Check(survey.Coast!.TryDock(x,y,out var site,heading:bearing),"Missing working pier.");
                var pier=site.Pier;
                const int half=(int)(RidgeSettlements.DriveHalfWidth*1000);
                bool Clear(int distance)
                {
                    for(int j=-1;j<=1;j++)
                    {
                        var p=site.At(-pier.DryLength-distance,j*half);
                        if(survey.Blocked(p.X,p.Y) || survey.Grade(p.X,p.Y)<=RidgeCoast.Water) return false;
                    }
                    return true;
                }
                for(int d=pier.ServiceDistance-pier.DryLength;d<=expected;d+=250)
                    Check(Clear(d),$"Service lane crossed an obstruction at {bearing}/{d}.");
                Check(!Clear(expected+500),"Missing obstructed service control.");
                var contact=new Contact { Id=1,Kind=Hull.Dock,Seat=0,Health=1,WorldScale=true,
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
            Lane(-215500,-437600,0,34500);
            Lane(-307050,-9500,2700,32000);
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
            int table=2*expected.Length;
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
            var view=new DuelView { Map=Arena.Ridge,Layout=RidgeMap.Reference.AtScale() }.PairedView();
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
            var index=new RidgeFootingCuts.Index();
            var rival=Plate(1,85000,130000,Hull.Base,137);
            var hidden=Plate(2,-64000,4000);
            var plan=Plate(3,0,0,Hull.Worker);
            plan.Placement=true;
            plan.PlannedKind=Hull.Depot;
            var dead=Plate(4,9000,0);
            dead.Health=0;
            var old=Plate(5,12000,0);
            old.WorldScale=false;
            var view=new DuelView { Map=Arena.Ridge,Tick=18,
                Layout=RidgeMap.Reference.AtScale().WithSites(new[]{new RidgeSite(hidden)}),
                Units=new[]{rival,plan,dead,old,Plate(6,4000,0,Hull.Dock)} }.PairedView();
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
            view.Participants[0]=new RidgeIdentity(original.Team,original.Bank,Side.FarShore,original.Controller);
            Verify(index,view,new[]{rival});
            view.Participants[0]=original;
            Verify(index,view,new[]{rival});
            view.Units=new[]{hidden};
            Verify(index,view,view.Units);
            view.Units=Array.Empty<Contact>();
            Verify(index,view,view.Units);
            view.Units=new[]{rival};
            Verify(index,view,view.Units);
            view.Layout=RidgeMap.Generate(seed:1).AtScale();
            view.Tick=0;
            Verify(index,view,view.Units);
            rival.Heading=917;
            Verify(index,view,view.Units);
            Check(index.Observe(null) && index.Texels==0 && !index.Observe(null),"Reset retained observed sites.");
            Verify(index,view,view.Units);
            view.Layout=RidgeMap.Reference;
            Verify(index,view,Array.Empty<Contact>());
        }
    }
}
