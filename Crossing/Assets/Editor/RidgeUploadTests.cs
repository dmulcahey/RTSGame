#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;
using static Crossing.RidgeWearUpload;

namespace Crossing.Editor
{
    public sealed class RidgeUploadTests
    {
        private static void Check(bool valid,string reason)
        {
            if (!valid) throw new InvalidOperationException(reason);
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void DisplayGroupsKeepReportOrderAndPrivateLifts()
        {
            var rows=new RidgeMotion.ReportGroups();
            var view=new DuelView { Seat=0 }.PairedView();
            var dock=new Contact { Id=17,Seat=0,Kind=Hull.Dock,Health=1 };
            var ferry=new Contact { Id=11,Seat=0,Kind=Hull.Ferry,Health=1 };
            var site=new Contact { Id=33,Seat=0,Kind=Hull.Depot,Health=1 };
            site.Detail=new FieldDetail { Mode=FieldOp.Pack,Partner=23 };
            var crane=new Contact { Id=41,Seat=0,Kind=Hull.Crane,Health=1 };
            var early=new Contact { Id=23,Seat=0,Kind=Hull.Mover,Health=1 };
            early.Detail=new FieldDetail { Mode=FieldOp.Pack,Total=1,Partner=crane.Id,Target=site.Id };
            var late=new Contact { Id=21,Seat=0,Kind=Hull.Mover,Health=1 };
            late.Detail=new FieldDetail { Mode=FieldOp.Unload,Total=1,Destination=crane.Id };
            var soldier=new Contact { Id=13,Seat=1,Kind=Hull.Patrol,Health=1 };
            var lead=new Contact { Id=1,Seat=0,Kind=Hull.Lead,Health=1 };
            var dead=new Contact { Id=12,Kind=Hull.Mover,Health=0,Detail=early.Detail };
            view.Units=new[]{dock,dead,early,late,site,crane,ferry,soldier,lead};
            void Group()
            {
                rows.Clear();
                foreach(var u in view.Units) rows.Add(view,u,RidgeStats.Mobile(u.Kind));
            }
            Group();
            Check(rows.Company.Count==1 && rows.Company[0]==soldier &&
                rows.Fleet.Count==2 && rows.Fleet[0]==dock && rows.Fleet[1]==ferry &&
                rows.Industry.Count==1 && rows.Industry[0]==site &&
                rows.Specialists.Count==3 && rows.Specialists[0]==early &&
                rows.Specialists[1]==late && rows.Specialists[2]==crane,"Report classification or order");
            Check(rows.Lift(crane,out bool hook)==early && hook &&
                rows.Lift(site,out hook)==early && !hook,"First reported pickup");
            early.RouteHeld=true;
            Group();
            Check(rows.Lift(crane,out hook)==late && hook && rows.Lift(site,out hook)==early && !hook,
                "Held pickup moved the crane or lost the fold");
            view.SwitchPairedViewer(1);
            Group();
            Check(rows.Lift(crane,out _)==null && rows.Lift(site,out _)==null,"Private mover leaked across seats");
            var watch=new RidgeWatch(Side.FarShore,RidgeConfig.Standard,RidgeMap.Generate(68231),7);
            // The opening contains no receiving crane. A reported building
            // with the right seat and ID must never be treated as one.
            var opening=watch.Observe(RidgeWatch.All);
            var receiver=opening.Units.Find(c=>c.Seat!=opening.Seat && c.Kind!=Hull.Crane && c.Health>0) ??
                throw new InvalidOperationException("Missing all-seats control destination.");
            var wrong=new Contact { Id=late.Id,Seat=receiver.Seat,Kind=Hull.Mover,Health=1,
                Detail=new FieldDetail { Mode=FieldOp.Unload,Total=1,Destination=receiver.Id } };
            rows.Clear();
            rows.Add(opening,wrong,true);
            Check(opening.IsPublished && opening.IsAllSeatsObserver && opening.Reports(wrong) &&
                rows.Lift(receiver,out _)==null,"Non-crane accepted an all-seats transfer");
            var audience=DuelView.EditorAudience(RidgeRoster.Pair(view.FactionOf(0),view.FactionOf(1),false),
                view.Seat,new[]{late,crane});
            rows.Clear();
            foreach(var u in audience.Units) rows.Add(audience,u,RidgeStats.Mobile(u.Kind));
            Check(audience.IsPublished && audience.Seat!=late.Seat &&
                rows.Lift(crane,out bool observerHook)==late && observerHook,"All-seats view lost a current transfer");
            bool rejected=false;
            try { audience.Units=new[]{crane}; }
            catch(InvalidOperationException) { rejected=true; }
            Check(rejected,"A published audience accepted a replacement");
            view.Units=new[]{crane};
            Group();
            Check(rows.Lift(crane,out _)==null && rows.Industry.Count+rows.Company.Count+rows.Fleet.Count==0,
                "Same-tick replacement kept prior members");
            HeldDockEquipment();
        }

        // Exercise the production publication barrier and actual fitting
        // pool. Only the ferry can add passengers or a ramp to the company.
        private static void HeldDockEquipment()
        {
            var root=new GameObject("Held dock equipment");
            try
            {
                using var roles=new RidgeRoles(root.transform);
                var groups=new RidgeMotion.ReportGroups();
                var roster=RidgeRoster.Pair(Side.Custodians,Side.FarShore,false);
                Contact Worker(int id,int rounds=0) => new Contact { Id=id,Kind=Hull.Worker,Health=1,Maximum=1,
                    AmmoPack=rounds };
                Contact Site(int id,Hull kind) => new Contact { Id=id,Kind=kind,Health=1,Maximum=1 };
                DuelView Published(params Contact[] actors) => DuelView.EditorAudience(roster,0,actors);
                ulong sequence=0;
                void Present(DuelView report,bool retain=false,bool reel=false)
                {
                    if(!ReferenceEquals(groups.Frame.Report,report))
                    {
                        groups.Clear();
                        foreach(var unit in report.Units) groups.Add(report,unit,RidgeStats.Mobile(unit.Kind));
                    }
                    groups.Frame=new RidgePresentationFrame(report,++sequence,1,0,0);
                    roles.Begin(report,groups);
                    Check(roles.CanRetain==retain,"Wrong held equipment admission at sample "+sequence);
                    if(!roles.CanRetain)
                    {
                        foreach(var unit in groups.Company)
                            roles.Add(unit,report.FactionOf(unit.Seat),Vector3.zero,Quaternion.identity,0,0);
                        foreach(var rider in report.Residents)
                            roles.Aboard(RidgeActorKey.Passenger(report,rider),Vector3.right,Quaternion.identity,0,0);
                        roles.Draw();
                    }
                    Check(roles.DamagePoint(report,report.Units[0]).HasValue &&
                        roles.SupplySocket(report,report.Units[0]).HasValue==reel,
                        "Held equipment lost its worker or retained an old attachment.");
                    // SupplySocket rejects a private query before it inspects
                    // the fitting. Check the active equipment independently.
                    int visible=Array.FindAll(root.GetComponentsInChildren<LODGroup>(),
                        group=>group.name=="QuayReel" && group.transform.parent.name=="Load").Length;
                    Check(visible==(reel ? 1 : 0),"Wrong active reel count at sample "+sequence);
                }
                var land=Published(Worker(1));
                Present(land);
                Present(land,true);
                var mixed=Published(Worker(1,1),Site(2,Hull.Dock));
                Present(mixed,reel:true);
                Check(groups.Fleet.Count==1 && groups.Fleet[0].Kind==Hull.Dock,"Missing dock draw.");
                Present(mixed,true,true);
                // Leave the ammo value populated across the viewer cut.
                Present(new DuelView { Seat=1,Units=new[]{Worker(1,1),Site(2,Hull.Dock)} }.PairedView());
                Present(mixed,reel:true);
                Present(mixed,true,true);
                var unloaded=Published(Worker(1),Site(2,Hull.Dock));
                Present(unloaded);
                Present(unloaded,true);
                foreach(var kind in new[]{Hull.Skimmer,Hull.Cutter,Hull.Ferry})
                {
                    var boat=Published(Worker(1),Site(2,Hull.Dock),Site(3,kind));
                    Present(boat);
                    Present(boat,retain:kind!=Hull.Ferry);
                }
                var traffic=Published(Worker(1,1),Site(2,Hull.Dock),Site(3,Hull.Skimmer),Site(4,Hull.Cutter));
                Present(traffic,reel:true);
                Check(groups.Company.Count==1 && groups.Fleet.Count==3 &&
                    groups.Fleet[1].Kind==Hull.Skimmer && groups.Fleet[2].Kind==Hull.Cutter,
                    "Held traffic changed the fleet or land roster.");
                Present(traffic,true,true);
                // Even an empty ferry can supply a moving ramp receiver.
                var berth=Published(Worker(1,1),Site(2,Hull.Dock),Site(3,Hull.Skimmer),
                    Site(4,Hull.Ferry),Site(5,Hull.Cutter));
                Present(berth,reel:true);
                Present(berth,reel:true);
                Present(traffic,reel:true);
                Present(traffic,true,true);
                // A deliberately staged passenger must retire before the
                // land roster can be retained again.
                var aboard=new DuelView { Units=new[]{Worker(1),Site(3,Hull.Ferry)},
                    Residents=new[]{new Resident { Id=4,Host=3,DeckSlot=1,Kind=Hull.Worker,Health=1,Maximum=1 }} }.PairedView();
                Present(aboard);
                Present(mixed,reel:true);
                Present(mixed,true,true);
            }
            finally { Object.DestroyImmediate(root); }
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void PackedRegionsMatchEveryByteOfTheFullAtlas()
        {
            var upload=new RidgeWearUpload();
            var random=new System.Random(8017);
            var full=new byte[Size*Size*2];
            random.NextBytes(full);
            var copy=(byte[])full.Clone();
            var stage=new byte[full.Length];
            void Apply(IEnumerable<int> slots,int runs=-1,int bytes=-1)
            {
                var unique=new HashSet<int>(slots);
                foreach (int slot in unique)
                {
                    int x=slot%16*50,y=slot/16*50;
                    for (int j=0;j<50;j++) random.NextBytes(full.AsSpan(((y+j)*800+x)*2,100));
                    upload.Mark(slot);
                    upload.Mark(slot);
                }
                Check(upload.Count==unique.Count,"Duplicate or missing dirty slot.");
                upload.Plan();
                Check(runs<0 || runs==upload.Runs,"Incorrect coalescing or full fallback.");
                int size=upload.Width*upload.Height*2;
                Check(bytes<0 || size==bytes,"Incorrect transfer size.");
                if (upload.Runs==0)
                {
                    Check(size==copy.Length,"Partial atlas used as a full upload.");
                    Array.Copy(full,copy,copy.Length);
                }
                else
                {
                    Check(upload.Runs<=16 && size<=320000,"Unbounded staging.");
                    upload.Pack(full,stage.AsSpan(0,size));
                    for (int i=0;i<upload.Runs;i++)
                    {
                        var r=upload.Region(i);
                        for (int y=0;y<r.Height;y++)
                            Array.Copy(stage,((r.SrcY+y)*upload.Width+r.SrcX)*2,
                                copy,((r.Y+y)*800+r.X)*2,r.Width*2);
                    }
                }
                Check(full.AsSpan().SequenceEqual(copy),"Changed atlas bytes or gutter.");
                upload.Clear();
                Check(upload.Count==0 && upload.Runs==0,"Dirty slots leaked between reports.");
            }
            Apply(new[]{255},1,5000);
            Apply(new[]{3,4,5,6},1,20000);
            Apply(new[]{14,15,16,17},2,20000);
            Apply(new[]{1,31,240,255},4,20000);
            Apply(new[]{1,2,3,4,5,6,7,8,9,17,18,19,20,21,22,23,24,25,63},2,160000);
            var dense=new List<int>();
            for (int i=16;i<80;i++) dense.Add(i);
            Apply(dense,1,320000);
            dense.Add(80);
            Apply(dense,0,1280000);
            var fragments=new List<int>();
            for (int i=1;i<34;i+=2) fragments.Add(i);
            Apply(fragments,0,1280000);
            for (int i=0;i<32;i++)
            {
                var sample=new List<int>();
                for (int j=0;j<=i;j++) sample.Add(random.Next(1,256));
                Apply(sample);
            }
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void PressureCannotExposeAnOldOrBorrowedSlot()
        {
            var upload=new RidgeWearUpload();
            var grid=new byte[512];
            var full=new byte[Size*Size*2];
            Array.Fill(full,(byte)99);
            for (int i=0;i<255;i++) Check(upload.Patch(i,11,grid,full)==i+1,"Reserved slot reused.");
            upload.Clear();
            Check(upload.Patch(255,11,grid,full)<0 && !upload.Remapped,"Same-tick slot evicted.");
            Check(upload.Patch(0,12,grid,full)==1,"A retained slot moved.");
            Check(upload.Patch(255,12,grid,full)==2 && grid[1]==0 && grid[255]==2,"Wrong victim.");
            Check(upload.Count==1 && upload.Remapped,"Empty replacement lost its clear.");
            upload.Plan();
            Check(upload.Region(0).X==100 && upload.Region(0).Y==0,"Wrong eviction region.");
            for (int i=0;i<full.Length;i++)
            {
                int x=i/2%800,y=i/2/800;
                Check(full[i]==(x>=100 && x<150 && y<50 ? 0 : 99),"Stale or oversized eviction.");
            }
            upload.Dispose();
            Array.Clear(grid,0,grid.Length);
            Check(!upload.Remapped && upload.Count==0 && upload.Patch(300,2,grid,full)==1,
                "An earlier observer retained a slot.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void GroundMarksRespectSightingAndFinalContact()
        {
            var ground=RidgeMap.Reference.WithSites(Array.Empty<RidgeSite>());
            var (x,y)=OpenGround(ground,(px,py)=>ground.FireLine(px,py,px,py));
            const int tick=10, through=5;
            var observer=new Contact { Id=1, Kind=Hull.Worker, Seat=0, Health=1, X=x, Y=y };
            var earlier=new Contact { Id=2, Kind=Hull.Worker, Seat=1, Health=1, X=x, Y=y, Sighting=1 };
            var returned=new Contact { Id=earlier.Id, Kind=earlier.Kind, Seat=1, Health=1, X=x, Y=y,
                                       Sighting=2, SeenFrom=tick, SeenAfter=through };
            void Verify(string label, Contact? before, Contact? now, int when, int serial, bool lethal,
                        bool visible, bool expected)
            {
                DuelView View(int time, Contact? unit, int last)
                {
                    var units=new List<Contact>();
                    if (visible) units.Add(observer);
                    if (unit!=null) units.Add(unit);
                    return new DuelView { Map=Arena.Ridge, Layout=ground, Tick=time, Seat=0,
                        Units=units.ToArray(), EventSerial=last }.PairedView();
                }
                var prior=View(tick-1,before,serial-1);
                var current=View(tick,now,serial);
                current.Events=new[] { new BattleEvent { Tick=when, Serial=serial, Target=earlier.Id,
                    Source=-1, X=x, Y=y, Outcome=RidgeImpactOutcome.Hull, Damage=1, Lethal=lethal, TX=x, TY=y } };
                Check(RidgeVision.Current(current,x,y)==visible,label+" has the wrong visibility.");
                bool bound=false;
                using var wear=new RidgeSurfaceWear((cells,patches,grid)=>
                {
                    bound=cells!=null && patches!=null;
                    if (bound) Check(Array.Exists(cells!.GetPixelData<byte>(0).ToArray(), value=>value!=0),label+" bound an empty lookup.");
                });
                wear.Present(prior);
                wear.Present(current);
                Check(bound==expected,label+" incorrectly "+(bound ? "published" : "dropped")+" a mark.");
                wear.Cut();
                Check(!bound,label+" survived a cut.");
                wear.Present(current);
                Check(!bound,label+" repainted a past event after reset.");
            }

            Verify("Earlier tick",earlier,returned,tick-1,through,false,true,false);
            Verify("Earlier tick with later serial",earlier,returned,tick-1,through+1,false,true,false);
            Verify("Same-tick retired hit",earlier,returned,tick,through,false,true,false);
            Verify("First fresh hit",earlier,returned,tick,through+1,false,true,true);
            Verify("Survivor lost",earlier,null,tick,through,false,true,false);
            Verify("Visible final hit",earlier,null,tick,through,true,true,true);
            Verify("Hidden final hit",earlier,null,tick,through,true,false,false);
            Verify("No authorized body",null,null,tick,through,true,true,false);
            Verify("Newer contact cannot locate an old lethal hit",earlier,returned,tick,through,true,true,false);
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void CoverageMatchesTheOriginalPaletteAcrossContactLoss()
        {
            var seen=new byte[]{0,255,0,255};
            var visible=new byte[]{0,0,255,255};
            var rg=new byte[8];
            var rgba=new Color32[4];
            void Verify()
            {
                RidgeSurveyMask.Encode(visible,seen,rg);
                RidgeSurveyMask.Colors(rg,rgba);
                for (int i=0;i<4;i++)
                {
                    bool clear=visible[i]>0, unknown=!clear && seen[i]==0;
                    Check(rg[2*i]==visible[i] && rg[2*i+1]==(unknown ? 255 : 0),"Wrong mask classification.");
                    var c=rgba[i];
                    Check(c.r==(unknown?13:20) && c.g==(unknown?24:39) && c.b==(unknown?36:61) &&
                        c.a==(unknown?255:clear?0:146),"Wrong minimap palette.");
                }
            }
            Verify();
            Array.Clear(visible,0,visible.Length);
            Verify();
            Check(rgba[2].a==255 && rgba[3].a==146,"A contact promoted memory.");
            Array.Clear(seen,0,seen.Length);
            Verify();
            Check(rgba[1].a==255 && rgba[3].a==255,"Stale minimap after reset.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void SurveyMipsTrackTheSameGroundThroughOddAndEvenCuts()
        {
            // The public survey and minimap own the logical grid. Only the
            // RG16 storage for the shroud may grow. Revisit the native mip
            // depth if the broad shader lookup reaches beyond level three.
            foreach(var (w,h) in new[]{(8,8),(17,12),(12,17),(395,355)})
            {
                var current=new byte[w*h];
                var seen=new byte[w*h];
                int width=RidgeSurveyMask.Aligned(w),height=RidgeSurveyMask.Aligned(h);
                var grid=RidgeSurveyMask.Grid(w,h);
                Check(width>=w && height>=h && width%8==0 && height%8==0 &&
                    Mathf.Abs(grid.x*width-w)<.001f && Mathf.Abs(grid.y*height-h)<.001f &&
                    grid.z==w && grid.w==h,"Shifted world or minimap coordinates.");
                var tex=new Texture2D(width,height,TextureFormat.RG16,true,true);
                try
                {
                    for(int pass=0;pass<4;pass++)
                    {
                        // A moving asymmetry, then uniform unknown, memory and
                        // current. Retained padding would leak the previous cut.
                        for(int k=0;k<current.Length;k++)
                        {
                            int state=pass==0 ? (k%w+2*(k/w)+k/5)%3 : pass-1;
                            current[k]=(byte)(state==2 ? 255 : 0);
                            seen[k]=(byte)(state==1 ? 255 : 0);
                        }
                        RidgeSurveyMask.Pack(current,seen,w,tex.GetPixelData<byte>(0).AsSpan());
                        tex.Apply(true,false);
                        for(int level=0;level<=3;level++)
                        {
                            int block=1<<level;
                            var data=tex.GetPixelData<byte>(level);
                            for(int y=0;y<height;y+=block)
                            for(int x=0;x<width;x+=block)
                            {
                                int clear=0,unknown=0;
                                for(int j=y;j<y+block;j++)
                                for(int i=x;i<x+block;i++)
                                {
                                    int idx=Math.Min(j,h-1)*w+Math.Min(i,w-1);
                                    if(current[idx]!=0) clear+=255;
                                    else if(seen[idx]==0) unknown+=255;
                                }
                                int p=2*((y/block)*(width/block)+x/block);
                                // Each native reduction can round a byte once.
                                int tolerance=pass==0 ? level : 0;
                                Check(Math.Abs(data[p]-clear/(float)(block*block))<=tolerance &&
                                      Math.Abs(data[p+1]-unknown/(float)(block*block))<=tolerance,
                                      "Shroud or aperture moved between levels.");
                            }
                        }
                    }
                }
                finally { Object.DestroyImmediate(tex); }
            }
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void SiteOccupancyIncludesTheLocalRotationBasis()
        {
            var zero=new RidgeSite(0,0,Hull.Base,0,0,0,0);
            var empty=default(RidgeSite);
            Check(zero.ToLocal(1,0)!=empty.ToLocal(1,0),"Expected distinct local geometry.");
            Check(!zero.SameOccupancy(empty) && !empty.SameOccupancy(zero),"Zeroed site kept an unrelated rotation basis.");
            Check(zero.SameOccupancy(new RidgeSite(0,0,Hull.Base,0,0,0,0)) && empty.SameOccupancy(default),
                "Identical sites lost occupancy.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void SurveyRayBoundsKeepTouchingWallsAndExemptOnlyLegalEndpoints()
        {
            var rays=new RidgeMap.SurveyRays();
            const int step=RidgeShroud.Cell, reach=4*step, half=step/2;
            var ground=RidgeMap.Reference.WithSites(Array.Empty<RidgeSite>());
            var (x,y)=OpenGround(ground,(px,py)=>
                ground.FireLine(px,py,px+reach-1,py) &&
                ground.FireLine(px,py,px+reach-half,py) &&
                ground.FireLine(px,py,px+reach,py) &&
                ground.FireLine(px,py,px+reach+half,py) &&
                ground.FireLine(px,py,px+reach+2*half,py) &&
                ground.FireLine(px,py+half,px+2*reach,py+half) &&
                ground.FireLine(px,py+half+1,px+2*reach,py+half+1));
            void CheckRay(RidgeMap map,int oy,int tx,int bound,bool clear,string label)
            {
                rays.Begin(map,x,oy,bound);
                Check(map.FireLine(x,oy,tx,oy)==clear,label+" control moved.");
                Check(rays.FireLine(tx,oy)==clear,label+" differed from the complete wall set.");
            }
            int edge=x+reach;
            var wall=ground.WithSites(new[]{new RidgeSite(1,1,Hull.Depot,edge+half,y,half,half)});
            CheckRay(wall,y,edge,reach,true,"Legal near endpoint at reach");
            CheckRay(wall,y,edge-1,reach,true,"One millimetre short");
            CheckRay(wall,y,edge+2*half,reach-1,false,"Outside gathered region");
            var scaled=ground.WithSites(new[]{
                new RidgeSite(1,1,Hull.Depot,edge,y,half,half,0)
            });
            CheckRay(scaled,y,edge-half,reach,true,"Near face");
            CheckRay(scaled,y,edge,reach,true,"Centre");
            CheckRay(scaled,y,edge+half,2*reach,false,"Far face");
            CheckRay(scaled,y+half,x+2*reach,2*reach,false,"Parallel touch");
            CheckRay(scaled,y+half+1,x+2*reach,2*reach,true,"One millimetre outside");
            rays.Clear();
        }

        // Generator updates can replace a previously open coordinate with a
        // slope or stand. Find bare ground before adding the authored stimulus.
        private static (int X,int Y) OpenGround(RidgeMap map,Func<int,int,bool> clear)
        {
            const int step=RidgeShroud.Cell;
            for(int y=RidgeLayout.SouthY;y>RidgeLayout.SouthY-20*step;y-=step)
            for(int x=RidgeLayout.OriginX-50000;x>=RidgeLayout.OriginX-110000;x-=step)
                if(!map.Blocked(x,y) && clear(x,y)) return (x,y);
            throw new InvalidOperationException("No open ground for the authored sight control.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void StationarySightMatchesPointVisibilityAfterMotionWallAndRuleChanges()
        {
            using var shroud=new RidgeShroud();
            var terrain=RidgeMap.Reference;
            const int step=RidgeShroud.Cell;
            const int x=RidgeLayout.OriginX-RidgeLayout.InnerCrest,y=RidgeLayout.SouthY+2*step;
            var scout=new Contact { Id=1, Seat=0, X=x, Y=y, Kind=Hull.Scout, Health=1 };
            var other=new Contact { Id=2, Seat=0, X=x, Y=y, Kind=Hull.Scout, Health=1 };
            RidgeMap Wall(int heading) => terrain.WithSites(new[] {
                new RidgeSite(3,1,Hull.Depot,x+4*step,y,step/4,3*step,heading)
            });
            var report=new DuelView { Map=Arena.Ridge, Layout=Wall(450), Config=RidgeConfig.Standard,
                Seat=0, Paused=true, Units=new[]{scout,other} }.PairedView();
            int columns=(2*terrain.Margin+step-1)/step, rows=(terrain.Bottom-terrain.Top+step-1)/step;
            var states=new int[columns*rows];
            void Sample(string label,bool change=true,bool advance=true,Contact[]? equivalentEyes=null)
            {
                if(advance) report.Tick++;
                shroud.Observe(report);
                var points=equivalentEyes==null ? report :
                    new DuelView { Map=report.Map, Layout=report.Layout, Config=report.Config,
                        Tick=report.Tick, Seat=report.Seat, Units=equivalentEyes }.PairedView();
                bool changed=false;
                for(int row=0;row<rows;row++)
                for(int col=0;col<columns;col++)
                {
                    int tx=RidgeLayout.OriginX-terrain.Margin+col*step+step/2;
                    int ty=terrain.Bottom-row*step-step/2;
                    int k=col+row*columns;
                    // This point query has no observer windows, bounding
                    // squares, overlap elision or survey cache.
                    int expected=RidgeVision.Current(points,tx,ty) ? 2 : states[k]==0 ? 0 : 1;
                    if(shroud.State(report,tx,ty)!=expected)
                        throw new InvalidOperationException($"{label} disagreed at {tx},{ty}.");
                    changed|=states[k]!=expected;
                    states[k]=expected;
                }
                Check(changed==change,label+" did not exercise the expected cells.");
            }
            Sample("Cold overlapping observers");
            Check(shroud.SurveyRays>0,"Missing cold ray control.");
            report.Layout=Wall(450);
            Sample("Detached unchanged wall",false);
            Check(shroud.SurveyRays==0,"Stationary observers retested their rays.");
            // Mirrored bearings keep the same ID, centre and enclosing box.
            report.Layout=Wall(3150);
            Sample("Rotated wall at the same tick",advance:false);
            scout.X-=20*step;
            Sample("Previously covered cells");
            scout.Health=0;
            Sample("Lost observer");
            other.X+=step/4;
            Sample("Motion within a cell");
            int key=RidgeConfig.IndexOf("highSight");
            Check(report.Config.TrySet(key,RidgeConfig.Setting(key).Min,out var flat) &&
                flat.HighSight==0,"Invalid no-bonus control.");
            Check(report.Config.TrySet(key,RidgeConfig.Setting(key).Max,out var raised),"Invalid elevation control.");
            int radius=RidgeAdvance.Sight(report,other);
            int reach=(radius/step+2)*step;
            Check(reach>radius && reach*100<=radius*(100+raised.HighSight),
                "The sample is outside the independently expected fully raised range.");

            // Pick one survey-cell centre downhill of a dry stand. A full
            // rise earns the full bonus, so the fixed distance above proves
            // the expected result without consulting a sight-range query.
            (int X,int Y) Downhill()
            {
                int left=RidgeLayout.OriginX-terrain.Margin;
                int right=RidgeLayout.OriginX+step;
                int start=left+(right-left)/step*step+step/2;
                for(int sy=terrain.Bottom-step/2;sy>=terrain.ShelfTop;sy-=4*step)
                for(int sx=start+10*step;sx<start+160*step;sx+=4*step)
                {
                    int tx=sx-reach;
                    int low=terrain.SupportGrade(tx,sy),high=terrain.SupportGrade(sx,sy);
                    if(low>RidgeCoast.Water && high-low>=RidgeLayout.FirstRise &&
                        !report.Layout.Blocked(sx,sy) && report.Layout.FireLine(sx,sy,tx,sy))
                        return (sx,sy);
                }
                throw new InvalidOperationException("No open downhill sight sample with a full rise.");
            }

            int originalX=other.X,originalY=other.Y;
            (other.X,other.Y)=Downhill();
            int target=other.X-reach;
            report.Config=flat;
            report.ConfigRevision++;
            Sample("Downhill without bonus");
            Check(!RidgeVision.Current(report,target,other.Y) && shroud.State(report,target,other.Y)==0,
                "An eye reached beyond its flat sight limit.");
            report.Config=raised;
            report.ConfigRevision++;
            Sample("Downhill bonus",advance:false);
            Check(RidgeVision.Current(report,target,other.Y) && shroud.State(report,target,other.Y)==2,
                "The raised limit lost the downhill cell.");
            other.X=originalX;
            other.Y=originalY;
            Sample("Return to the wall");
            other.Kind=Hull.Worker;
            Sample("Replacement observer at the same centre and tick",advance:false);
            other.Kind=Hull.Scout;
            Sample("Scout restored",advance:false);
            { var pose=other.Detail; pose.Deployed=true; other.Detail=pose; }
            Sample("Optics");
            other.BuildTicks=1;
            Sample("Unfinished observer");
            other.BuildTicks=0;
            Sample("Reacquired observer");
            shroud.Forget();
            Array.Clear(states,0,states.Length);
            Sample("New history");
            Check(shroud.SurveyRays>0,"A prior survey survived teardown.");
            // Fill more local squares than fit on this sheet. The final
            // observer alone sees the opposite bank, including on a repeat.
            int radiusWithOptics=RidgeAdvance.Sight(report,other);
            int reachWithOptics=new RidgeTactics.SightRange(report.Config,radiusWithOptics).Limit;
            int side=2*reachWithOptics/step+2;
            var crowd=new Contact[states.Length/(side*side)+2];
            for(int i=0;i<crowd.Length;i++)
                crowd[i]=new Contact { Id=10+i, Seat=0, X=i==crowd.Length-1 ? 2*RidgeLayout.OriginX-x : x,
                    Y=y, Health=1, Kind=other.Kind, Detail=other.Detail };
            report.Units=crowd;
            // The repeated eyes differ only in ID, which cannot affect the
            // point predicate. Check every cell with their two distinct poses.
            var distinctEyes=new[]{crowd[0],crowd[^1]};
            Sample("Overflow observer",equivalentEyes:distinctEyes);
            Sample("Repeated overflow",false,equivalentEyes:distinctEyes);
            Check(shroud.SurveyRays>0,"Overflow control still fit the grid.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void RetainedReportCannotReadLaterResourceSight()
        {
            var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,solo:true);
            for(int seat=0;seat<game.SeatCount;seat++)
                Check(game.Apply(seat,new Directive(Maneuver.Commit,1)),"Opening was not committed.");
            game.Step();
            var held=game.View(0);
            int node=RidgeLayout.HomeNode(game.View(1).HomePad);
            Check(!held.Layout.TrySite(node,out _),"Missing unseen control.");
            int fog=RidgeConfig.IndexOf("fog");
            Check(game.Apply(0,new Directive(Maneuver.Tune,fog,0,game.ConfigRevision)) &&
                game.View(0).Observed(node),"The survey did not reach the rival seam.");
            Check(game.Apply(0,new Directive(Maneuver.Tune,fog,1,game.ConfigRevision)),"Fog remained disabled.");
            var dated=game.View(0);
            Check(held.Tick==dated.Tick && RidgeSelection.SamePerspective(held,dated) &&
                held.Layout.SameSurvey(dated.Layout) && dated.Layout.TrySite(node,out _) &&
                !dated.Observed(node),"Expected different disclosures on one seat, survey and tick.");
            var worker=dated.Units.Find(c=>c.Seat==dated.Seat && c.Kind==Hull.Worker)!;
            const int cell=RidgeShroud.Cell;
            int left=RidgeLayout.OriginX-dated.Layout.Margin;
            int x0=left+((worker.X-left)/cell)*cell+cell/2;
            int y0=dated.Layout.Bottom-((dated.Layout.Bottom-worker.Y)/cell)*cell-cell/2;
            // Pick a shared positive sight sample by the authoritative point query.
            // A worker standing at a wall can be one cell away from its centre.
            (int X,int Y) Shared()
            {
                for(int x=x0-cell;x<=x0+cell;x+=cell)
                for(int y=y0-cell;y<=y0+cell;y+=cell)
                    if(RidgeVision.Current(held,x,y) && RidgeVision.Current(dated,x,y)) return (x,y);
                throw new InvalidOperationException("Missing common opening sight.");
            }
            var point=Shared();
            using var shroud=new RidgeShroud();
            // A stale lookup must not borrow this observer's new sight sheet.
            shroud.Observe(dated);
            Check(shroud.State(dated,point.X,point.Y)==2,"Missing current crew sight.");
            Check(shroud.State(held,point.X,point.Y)==0,"A held report read a later disclosure.");
            shroud.Observe(held);
            Check(shroud.State(held,point.X,point.Y)==2 && shroud.State(dated,point.X,point.Y)==0,
                "Reverse seek retained the outgoing disclosure.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void ViewerChangeSeekAndLostContactReplaceTheDisplayedMask()
        {
            var elapsed=System.Diagnostics.Stopwatch.StartNew();
            void Mark(string phase)
            {
                Debug.Log($"Viewer mask {phase}: {elapsed.ElapsedMilliseconds} ms");
                elapsed.Restart();
            }
            using var shroud=new RidgeShroud();
            var ground=RidgeMap.Reference.WithSites(Array.Empty<RidgeSite>());
            const int step=RidgeShroud.Cell;
            int left=RidgeLayout.OriginX-ground.Margin,bottom=ground.Bottom;
            var (x,y)=OpenGround(ground,(px,py)=>
                ground.FireLine(px,py,px,py) &&
                ground.FireLine(px,py,left+(px-left)/step*step+step/2,
                    bottom-(bottom-py)/step*step-step/2));
            DuelView View(int tick,int seat,params Contact[] units) =>
                new DuelView { Tick=tick,Seat=seat,Map=Arena.Ridge,Layout=ground,Units=units }.PairedView();
            var scout=new Contact { Kind=Hull.Scout,Seat=1,Health=1,Id=7,X=x,Y=y };
            void Present(DuelView report,int state) => PresentAt(report,state,x,y);
            void PresentAt(DuelView report,int state,int px,int py)
            {
                shroud.Prepare(report,false);
                var mask=shroud.Coverage(report);
                Check(mask!=null && mask.mipmapCount>1 && mask.filterMode==FilterMode.Trilinear &&
                    mask.wrapMode==TextureWrapMode.Clamp,"Lost world filtering.");
                Check(shroud.State(report,px,py)==state,"Stale observer or contact.");
                int i=(px-RidgeLayout.OriginX+report.Layout.Margin)/RidgeShroud.Cell;
                int j=(report.Layout.Bottom-py)/RidgeShroud.Cell;
                var bytes=mask!.GetPixelData<byte>(0);
                int index=(j*mask.width+i)*2;
                Check(bytes[index]==(state==2?255:0) && bytes[index+1]==(state==0?255:0),
                    "Displayed mask disagreed with the authorized report.");
            }
            var first=View(10,0,scout);
            Check(!RidgeVision.Current(first,x,y),"Enemy aperture granted terrain sight.");
            Present(first,2);
            Present(View(10,0),0); // Lost in the same paused tick.
            Check(shroud.Coverage(first)==null,"Retained a previous report.");
            var second=View(11,1,scout);
            Check(RidgeVision.Current(second,x,y),"Owned eye has no terrain sight.");
            Present(second,2);
            Present(View(12,1),1);
            Present(View(12,0),0);
            Check(shroud.Coverage(second)==null,"First seat can read the other mask.");
            Present(View(4,1),0);
            shroud.Prepare(first,true);
            Check(shroud.Coverage(first)==null,"Full-map cut retained a private sheet.");
            Present(first,2);
            shroud.Prepare(null,false);
            Check(shroud.Coverage(first)==null,"Teardown retained a private sheet.");
            Mark("local projection and cuts");

            // Use actual exploration from the authority for the remembered
            // state. Shorten lawful sight without moving the actors.
            var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,solo:true);
            var ready=new Directive(Maneuver.Commit,1);
            Check(game.Apply(0,ready) && game.Apply(1,ready),"Exploration deployment failed.");
            game.Step();
            var seen=game.View(1);
            Check(ground.SameSurvey(seen.Layout),"Opening changed the survey shared by the mask controls.");
            Mark("occupied opening");
            int sight=RidgeConfig.IndexOf("sightPercent");
            Check(game.Apply(0,new Directive(Maneuver.Tune,sight,RidgeConfig.Setting(sight).Min,game.ConfigRevision)),
                "Could not shorten lawful sight.");
            var memory=game.View(1);
            var rival=game.View(0);
            (int X,int Y) Remembered()
            {
                const int cell=RidgeShroud.Cell;
                int west=RidgeLayout.OriginX-seen.Layout.Margin,south=seen.Layout.Bottom;
                var eyes=new RidgeVision.Observers(seen);
                while(eyes.Next(out var eye))
                {
                    if(eye.Radius==0) continue;
                    int sx=west+(eye.X-west)/cell*cell+cell/2;
                    int sy=south-(south-eye.Y)/cell*cell-cell/2;
                    int cells=(eye.Range(seen.Config).Limit+cell)/cell;
                    for(int px=sx-cells*cell;px<=sx+cells*cell;px+=cell)
                    for(int py=sy-cells*cell;py<=sy+cells*cell;py+=cell)
                        if(seen.Exploration?.Explored(px,py)==true && RidgeVision.Current(seen,px,py) &&
                            !RidgeVision.Current(memory,px,py) && rival.Exploration?.Explored(px,py)==false &&
                            !RidgeVision.Current(rival,px,py))
                            return (px,py);
                }
                throw new InvalidOperationException("No private explored cell lost sight after shortening range.");
            }
            var point=Remembered();
            Check(memory.Exploration?.Explored(point.X,point.Y)==true,"Lost authoritative survey memory.");
            Mark("shortened sight and private memory witness");
            PresentAt(seen,2,point.X,point.Y);
            PresentAt(memory,1,point.X,point.Y);
            PresentAt(rival,0,point.X,point.Y);
            Check(shroud.Coverage(memory)==null,"Switched viewer retained the remembered sheet.");
            Mark("authority projection and lens switch");

            // The isolated reports below exercise the shroud. The same
            // occupied simulator supplies an independent, legal cut order.
            int fog=RidgeConfig.IndexOf("fog");
            Check(game.Apply(0,new Directive(Maneuver.Tune,fog,0,game.ConfigRevision)),
                "Missing open survey control.");
            WoodlotApertureAndPicks(shroud,game,Mark);
        }

        // A visible stand used to expose and select its whole enclosing box.
        // Isolate one report aperture with no sight sources, then exercise the
        // same target through the ordinary worker order and command handler.
        private static void WoodlotApertureAndPicks(RidgeShroud shroud,Duel game,Action<string> mark)
        {
            var rules=RidgeConfig.Standard;
            var live=game.View(0);
            Check(!live.Config.Fog,"The worker control must be allowed to see the grove.");
            var map=live.Layout;
            var worker=live.Units.Find(u=>u.Seat==live.Seat && u.Kind==Hull.Worker && RidgeFelling.Ready(u)) ??
                throw new InvalidOperationException("Missing worker for woodlot command.");
            var crew=new[]{worker.Id};
            const int cell=RidgeShroud.Cell;
            int left=RidgeLayout.OriginX-map.Margin;
            var nearby=new List<(long Distance,int Bank,int Slot)>();
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            for(int slot=0;slot<map.GroveCount;slot++)
            {
                int id=RidgeFeature.Grove(bank,slot);
                nearby.Add((RidgeOrders.GroveDistance2(live,worker,id),bank,slot));
            }
            nearby.Sort();
            foreach(var (_,bank,slot) in nearby)
            {
                var box=map.Grove(bank,slot);
                var bodies=map.GroveBodies(bank,slot);
                int id=RidgeFeature.Grove(bank,slot);
                (int X,int Y)? gap=null;
                for(int x=left+(box.X-box.Width-left)/cell*cell+cell/2;x<=box.X+box.Width && gap==null;x+=cell)
                for(int y=map.Bottom-(map.Bottom-box.Y-box.Depth)/cell*cell-cell/2;y>=box.Y-box.Depth;y-=cell)
                {
                    if(x<box.X-box.Width || y>box.Y+box.Depth) continue;
                    bool inside=false;
                    foreach(var b in bodies)
                        if(Math.Abs(x-b.X)<=b.Width && Math.Abs(y-b.Y)<=b.Depth) inside=true;
                    if(!inside && !map.Blocked(x,y)) { gap=(x,y); break; }
                }
                if(gap is not { } path) continue;
                mark($"open survey and gap for grove {id}");
                DuelView Report(bool seen,int health)
                {
                    var features=new RidgeFeature[live.Features.Length];
                    features[id]=new RidgeFeature { Seen=seen,Health=health };
                    return new DuelView { Seat=0,Tick=live.Tick,Map=Arena.Ridge,Layout=map,Config=rules,
                        Features=features }.PairedView();
                }
                var shown=Report(true,1);
                var history=new RidgeSelection.History();
                history.SaveGroves(shown);
                shroud.Prepare(shown,false);
                Check(RidgeOrders.GroveAt(shown,path.X,path.Y)<0 && history.Grove(map,path.X,path.Y)<0 &&
                    shroud.State(shown,path.X,path.Y)==0,"Woodlot filled an open path in picking or shroud.");
                foreach(var b in bodies)
                    Check(RidgeOrders.GroveAt(shown,b.X,b.Y)==id && history.Grove(map,b.X,b.Y)==id &&
                        shroud.State(shown,b.X,b.Y)==2,"Woodlot body lost its reported identity or aperture.");
                mark("standing woodlot projection and picks");
                var tip=bodies[^1];
                var target=new RidgeSelection.Target(RidgeSelection.Subject.Grove,id,tip.X,tip.Y);
                var order=RidgeOrders.Resolve(live,crew,target);
                Check(order.Allowed && order.Action==Maneuver.ClearSite && order.X==id && order.WorkerId==worker.Id &&
                    !RidgeOrders.Resolve(live,crew,new RidgeSelection.Target(RidgeSelection.Subject.Grove,id,path.X,path.Y)).Allowed,
                    "A gap accepted a cut or a standing body refused its worker.");
                mark("woodlot order preview and gap refusal");
                foreach(var lost in new[]{Report(false,1),Report(true,0)})
                {
                    shroud.Prepare(lost,false);
                    Check(shroud.State(lost,tip.X,tip.Y)==0 && RidgeOrders.GroveAt(lost,tip.X,tip.Y)<0,
                        "Lost or felled woodlot retained an aperture or pick.");
                    history.SaveGroves(lost);
                    Check(history.Grove(map,tip.X,tip.Y)<0,"A later frame inherited a woodlot.");
                    // Keep the original crew eligible so an absent worker
                    // cannot account for refusal of the queued intent.
                    lost.Units=live.Units;
                    lost.ConfigRevision=live.ConfigRevision;
                    Check(RidgeOrders.Issue(lost,crew,order,_=>throw new InvalidOperationException("Stale cut sent."))==0,
                        "Lost or felled woodlot retained an order.");
                }
                mark("lost and felled woodlot refusals");
                int sent=0;
                Check(RidgeOrders.Issue(live,crew,order,d=>{ sent++; return game.Apply(0,d); })==1 && sent==1 &&
                    game.View(0).ReportedContact(worker.Id) is { State:Work.Fell } cutting && cutting.AimSite==id,
                    "A real cut did not reach precisely the selected worker and woodlot.");
                mark("woodlot command and authority report");
                return;
            }
            throw new InvalidOperationException("Missing traversable gap inside the occupied survey's woodlots.");
        }

    }

    // The regular pipeline uses a null graphics device. Run this fixture
    // separately with a graphics-enabled offscreen Editor.
#if UNITY_INCLUDE_TESTS
    [NUnit.Framework.Explicit("Requires a graphics-enabled offscreen Editor.")]
#endif
    public sealed class RidgeUploadGraphicsTests
    {
        private static void Check(bool valid,string reason)
        {
            if (!valid) throw new InvalidOperationException(reason);
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void LethalGroundWearOnlyMarksTheVisiblePartsOfASite()
        {
            Check(SystemInfo.supportsAsyncGPUReadback,"Requires GPU readback.");
            const int tick=10;
            var ground=RidgeMap.Reference.WithSites(Array.Empty<RidgeSite>());
            DuelView Report(int time,params Contact[] units) => new DuelView
                { Map=Arena.Ridge, Layout=ground, Config=RidgeConfig.Standard, Tick=time, Seat=0, Units=units }.PairedView();
            var (near,far,site)=SiteWearWitness(Report(tick));
            int x=near.X,y=near.Y;
            var prior=Report(tick-1,near,far,site);
            Check(RidgeVision.Current(prior,site.X,site.Y),"The preceding report must legally locate the site.");
            foreach (bool centreVisible in new[] { false,true })
            {
                var view=centreVisible ? Report(tick,near,far) : Report(tick,far);
                view.EventSerial=1;
                view.Events=new[] { new BattleEvent { Tick=tick, Serial=1, Target=site.Id,
                    Source=-1, X=x, Y=y, Outcome=RidgeImpactOutcome.Hull, Damage=1, Lethal=true, TX=x, TY=y } };
                Check(RidgeVision.Current(view,x,y) && RidgeVision.Current(view,site.X,site.Y)==centreVisible,
                    $"Visibility of face {RidgeVision.Current(view,x,y)} and centre {RidgeVision.Current(view,site.X,site.Y)} expected true and {centreVisible}.");
                bool checkedMarks=false;
                using var wear=new RidgeSurfaceWear((cells,atlas,grid)=>
                {
                    if (cells==null || atlas==null) return;
                    var read=AsyncGPUReadback.Request(atlas,0);
                    read.WaitForCompletion();
                    Check(!read.hasError,"Ground mark readback failed.");
                    bool Charred(int worldX,int worldY)
                    {
                        var p=RidgeField.World(worldX,worldY,view.Layout.Station);
                        float u=(p.x-grid.x)*grid.z, v=(p.z-grid.y)*grid.z;
                        int i=Mathf.FloorToInt(u), j=Mathf.FloorToInt(v);
                        int slot=cells.GetPixelData<byte>(0)[j*cells.width+i];
                        if (slot==0) return false;
                        int col=1+Mathf.FloorToInt((u-i)*RidgeSurfaceWear.Span);
                        int row=1+Mathf.FloorToInt((v-j)*RidgeSurfaceWear.Span);
                        return read.GetData<byte>()[Offset(slot)+(row*Size+col)*2+1]!=0;
                    }
                    Check(Charred(x,y),"Lost the visible impact.");
                    Check(Charred(site.X,site.Y)==centreVisible,"Ground wear disclosed or lost the site centre.");
                    checkedMarks=true;
                });
                wear.Present(prior);
                wear.Present(view);
                Check(checkedMarks,"No ground marks were published.");
            }
        }

        private static (Contact Near,Contact Far,Contact Site) SiteWearWitness(DuelView view)
        {
            const int faceOffset=4000, inside=1000;
            var ground=view.Layout;
            int radius=RidgeAdvance.Sight(view,Hull.Worker);
            Check(radius>faceOffset,"The near worker cannot cover both site samples.");
            // Derive the aperture from actual rays near surveyed homelands. Both rays
            // from the outer worker are clear, but only the face is within its range.
            foreach(int pad in ground.Homelands)
            {
                var home=ground.Pad(pad);
                for(int dy=-8;dy<=8;dy++)
                for(int dx=-8;dx<=8;dx++)
                foreach(int direction in new[]{-1,1})
                {
                    int x=home.X+dx*RidgeShroud.Cell,y=home.Y+dy*RidgeShroud.Cell;
                    int centreX=x+direction*faceOffset, farX=x-direction*(radius-inside);
                    if(ground.Blocked(x,y) || ground.Blocked(centreX,y) || ground.Blocked(farX,y) ||
                        !ground.FireLine(x,y,centreX,y) || !ground.FireLine(farX,y,x,y) ||
                        !ground.FireLine(farX,y,centreX,y)) continue;
                    var far=new Contact { Id=3, Kind=Hull.Worker, Seat=0, Health=1, X=farX, Y=y };
                    if(RidgeTactics.Sight(view,far,x,y)<Math.Abs(x-farX) ||
                        RidgeTactics.Sight(view,far,centreX,y)>=Math.Abs(centreX-farX)) continue;
                    return (new Contact { Id=1, Kind=Hull.Worker, Seat=0, Health=1, X=x, Y=y },far,
                        new Contact { Id=2, Kind=Hull.Base, Seat=1, Health=1, X=centreX, Y=y, Sighting=1 });
                }
            }
            throw new InvalidOperationException($"No site wear visibility boundary on survey {ground.Code}.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void RegionTransfersMatchFullUploadsOnSupportedGraphics()
        {
            Check(Supported && SystemInfo.supportsAsyncGPUReadback,"Requires texture copies and GPU readback.");
            using var upload=new RidgeWearUpload();
            var full=new byte[Size*Size*2];
            var target=new Texture2D(Size,Size,TextureFormat.RG16,false,true);
            var control=new Texture2D(Size,Size,TextureFormat.RG16,false,true);
            try
            {
                void Compare()
                {
                    upload.Publish(target,full,true);
                    upload.Publish(control,full,false);
                    Check(!target.isReadable && control.isReadable,"Wrong atlas ownership.");
                    var actual=AsyncGPUReadback.Request(target,0);
                    var reference=AsyncGPUReadback.Request(control,0);
                    actual.WaitForCompletion();
                    reference.WaitForCompletion();
                    Check(!actual.hasError && !reference.hasError,"Atlas readback failed.");
                    Check(actual.GetData<byte>().AsSpan().SequenceEqual(reference.GetData<byte>().AsSpan()) &&
                        actual.GetData<byte>().AsSpan().SequenceEqual(full),"GPU atlas mismatch.");
                }
                Compare();
                foreach (int n in new[]{1,4,47,255,1})
                {
                    for (int i=1;i<=n;i++)
                    {
                        upload.Mark(i);
                        int start=Offset(i);
                        full[start]++;
                        full[start+((Pitch-1)*Size+Pitch-1)*2+1]++;
                    }
                    Compare();
                }
            }
            finally
            {
                Object.DestroyImmediate(target);
                Object.DestroyImmediate(control);
            }
        }

        // Compare the actual uploaded surface to the public survey at the
        // independent crests, including the old cell-centre approximation.
        // No units, player reports or memory belong in this texture.
        private static void SurveyCrests()
        {
            var map=RidgeMap.Generate(68231,false).WithSites(Array.Empty<RidgeSite>());
            var timer=System.Diagnostics.Stopwatch.StartNew();
            var bank=RidgeShroud.BankHeights(map,out var bounds) ?? throw new InvalidOperationException("Missing public bank elevations.");
            timer.Stop();
            try
            {
                var read=AsyncGPUReadback.Request(bank,0);
                read.WaitForCompletion();
                Check(!read.hasError,"Bank readback failed.");
                var data=read.GetData<float>();
                int w=bank.width/2,h=bank.height,sides=0;
                float Sample(float a,float b,int offset)
                {
                    int i=(int)a,j=(int)b,at=offset+i+j*2*w;
                    Check(i>=0 && i<w-1 && j>=0 && j<h-1,"Crest outside its own half of the bank atlas.");
                    return Mathf.Lerp(Mathf.Lerp(data[at],data[at+1],a-i),
                        Mathf.Lerp(data[at+2*w],data[at+2*w+1],a-i),b-j);
                }

                float worst=0,cut=0;
                const int cell=RidgeShroud.Cell;
                int first=RidgeLayout.OriginX-map.Margin+cell/2,back=map.Bottom-cell/2;
                foreach(var (x,y) in map.Coast!.OutcropPeaks)
                {
                    int dx=x-RidgeLayout.OriginX;
                    sides|=dx<0 ? 1 : 2;
                    float a=(Mathf.Abs(dx)*.001f-bounds.x)*(w-1)/bounds.z;
                    float b=((map.MainY-y)*.001f-bounds.y)*(h-1)/bounds.w;
                    float truth=map.Grade(x,y)*.001f;
                    worst=Mathf.Max(worst,Mathf.Abs(truth-Sample(a,b,dx<0 ? 0 : w)));
                    int i=first+(x-first)/cell*cell,j=back-(back-y)/cell*cell;
                    float Row(int v)=>Mathf.Lerp(map.Grade(i,v),map.Grade(i+cell,v),(x-i)/(float)cell);
                    cut=Mathf.Max(cut,truth-.001f*Mathf.Lerp(Row(j),Row(j-cell),(j-y)/(float)cell));
                }
                Debug.Log($"Bank heights {bank.width}x{h} built {timer.Elapsed.TotalMilliseconds:F2} ms, " +
                    $"worst crest error {worst:F4} m, coarse shortfall {cut:F4} m");
                Check(sides==3 && cut>.18f && worst<.015f,
                    "The folded bank must resolve both sides below the shoulder threshold and reject the coarse map.");
            }
            finally { Object.DestroyImmediate(bank); }
        }

        // Exercise the real shroud, independently of the minimap. Behind an
        // unknown cell, a different opaque silhouette and an opposite colour
        // must leave exactly the same pixel. Move the camera across opposite
        // half-visible surveys and return. The moving edge is the positive
        // control for the depth binding and the hidden-colour comparison.
        private static void ClosedBankRejectsHiddenDepth()
        {
            const int size=32;
            var mist=new Material(Resources.Load<Shader>("Valley/RidgeShroud"));
            var sight=new Texture2D(size,size,TextureFormat.RG16,true,true)
            { filterMode=FilterMode.Trilinear,wrapMode=TextureWrapMode.Clamp };
            var opaque=new Texture2D(size,size,TextureFormat.RFloat,false,true);
            var target=RenderTexture.GetTemporary(size,size,0,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);
            var previous=RenderTexture.active;
            try
            {
                UnityEditor.ShaderUtil.CompilePass(mist,0,true);
                Check(!UnityEditor.ShaderUtil.ShaderHasError(mist.shader),"Shroud pass failed.");
                mist.SetTexture("_Sight",sight);
                mist.SetTexture("_Ground",Texture2D.blackTexture);
                mist.SetTexture("_Eddies",Resources.Load<Texture2D>("CurrentDetail"));
                mist.SetVector("_SightGrid",RidgeSurveyMask.Grid(size,size));
                float extent=size*(RidgeShroud.Cell*.001f);
                mist.SetVector("_Survey",new Vector4(-.5f*extent,-.5f*extent,extent,extent));
                mist.SetFloat("_WaterLevel",ValleyFall.Water);
                mist.SetFloat("_Top",21);
                mist.SetFloat("_MistSeconds",1);

                using var commands=new CommandBuffer { name="Shroud hidden depth and return" };
                Color32[] Draw(bool reverse,float z,Color bottom,int detail,bool recalled=false,
                               bool opening=false,Texture2D? sky=null,float? strategicHeight=null,float? commandHeight=null,
                               bool yard=false)
                {
                    var mask=sight.GetPixelData<byte>(0);
                    var depth=opaque.GetPixelData<float>(0);
                    for (int i=0;i<depth.Length;i++)
                    {
                        bool surveyed=opening
                            ? Math.Abs(i%size-size/2)<=1 && Math.Abs(i/size-size/2)<=1
                            : (i%size>=size/2)!=reverse;
                        mask[2*i]=(byte)(surveyed && !recalled ? 255 : 0);
                        mask[2*i+1]=(byte)(surveyed ? 0 : 255);
                        depth[i]=z;
                    }
                    sight.Apply(true,false);
                    opaque.Apply(false,false);
                    mist.SetFloat("_MistDetail",detail);

                    // Staged perspective. Linear camera distance is
                    // 1/(.04+.08*z). Pixel 8 falls at x=-1.8125 for z=.25
                    // and x=+1.3125 for z=.75 in the west-facing control.
                    // The strategic control holds the same XZ rays at z=.75,
                    // with a 130 m vertical drop to the ground or a raised part.
                    float drop=strategicHeight.HasValue ? 130 : yard ? 52 : 10;
                    float eyeY=strategicHeight.HasValue ? drop+strategicHeight.Value :
                        commandHeight.HasValue ? drop+commandHeight.Value : opening ? drop : 18;
                    var eye=new Vector4(reverse ? -6 : 6,eyeY,0,1);
                    var inv=Matrix4x4.zero;
                    inv.m00=inv.m21=1;
                    inv.m32=.08f; inv.m33=.04f;
                    inv.m02=eye.x*inv.m32; inv.m03=eye.x*inv.m33;
                    inv.m12=eye.y*inv.m32; inv.m13=eye.y*inv.m33-drop*.1f;
                    var bindings=new MaterialPropertyBlock();
                    bindings.SetTexture("_CameraDepthTexture",opaque);
                    bindings.SetVector("_CameraDepthTexture_TexelSize",new Vector4(1f/size,1f/size,size,size));
                    bindings.SetVector("_ScaledScreenParams",new Vector4(size,size,1+1f/size,1+1f/size));
                    bindings.SetVector("_ScreenSize",new Vector4(size,size,1f/size,1f/size));
                    bindings.SetVector("_WorldSpaceCameraPos",eye);
                    bindings.SetMatrix("unity_MatrixInvVP",inv);
                    bindings.SetVector("_ValleySun",new Vector4(.8f,.6f,0,sky==null ? 0 : 1));
                    if(sky!=null) bindings.SetTexture("_RidgeClouds",sky);
                    bindings.SetVector("_RidgeClimate",new Vector4(.85f,.85f,0,0));
                    commands.Clear();
                    commands.SetRenderTarget(target);
                    commands.ClearRenderTarget(false,true,bottom);
                    commands.DrawProcedural(Matrix4x4.identity,mist,0,MeshTopology.Triangles,3,1,bindings);
                    Graphics.ExecuteCommandBuffer(commands);
                    var read=AsyncGPUReadback.Request(target,0,TextureFormat.RGBA32);
                    read.WaitForCompletion();
                    Check(!read.hasError,"Shroud capture failed.");
                    return read.GetData<Color32>().ToArray();
                }

                for (int quality=0;quality<=2;quality++)
                {
                    var away=Draw(false,.25f,Color.magenta,quality);
                    var near=Draw(false,.75f,Color.green,quality);
                    var other=Draw(true,.25f,Color.green,quality);
                    var closer=Draw(true,.75f,Color.magenta,quality);
                    var back=Draw(false,.25f,Color.magenta,quality);
                    bool rolled=false;
                    for (int y=0;y<size;y++)
                    {
                        int left=y*size,right=left+size-1;
                        for(int i=left;i<=right;i++)
                            Check(back[i].Equals(away[i]),"Shroud changed on camera return.");
                        for (int x=0;x<6;x++)
                        {
                            Check(away[left+x].Equals(near[left+x]) && other[right-x].Equals(closer[right-x]),
                                "Hidden colour or depth escaped the shroud.");
                            rolled|=!away[left+x].Equals(away[0]);
                        }
                        Check(away[right].Equals((Color32)Color.magenta) && near[right].Equals((Color32)Color.green)
                            && other[left].Equals((Color32)Color.green) && !other[right].Equals((Color32)Color.green),
                            "A seat cut retained the wrong side.");
                        Check(!away[left+8].Equals((Color32)Color.magenta) && near[left+8].Equals((Color32)Color.green)
                            && !other[right-8].Equals((Color32)Color.green) && closer[right-8].Equals((Color32)Color.magenta),
                            "The depth control did not cross the survey edge.");
                    }
                    Check(rolled==(quality>0),"Shroud volume was missing or active at detail Off.");
                }

                // Same camera, depth and knowledge. Vary just the background
                // to measure transmission without assuming a particular hue.
                // With the right half remembered, x=8 is on the near bank
                // and x=5 still closed. Previously the bank passed over a
                // fifth of interior contrast, drawing the survey staircase.
                var lit=Draw(false,.75f,Color.white,0,true);
                var dark=Draw(false,.75f,Color.black,0,true);
                for (int y=0;y<size;y++)
                {
                    int left=y*size,right=left+size-1;
                    int bank=lit[left+8].g-dark[left+8].g;
                    int interior=lit[right].g-dark[right].g;
                    Check(lit[left+5].Equals(dark[left+5]) && bank>0 && bank*8<interior,
                        "The remembered bank must taper without erasing memory or leaking the unknown side.");
                }

                // A three-cell opening, smaller than the first broad mip.
                // At depth .75 the eye at 10 m puts the receiver on the
                // ground. More than half its contrast must survive at the
                // current centre. The unknown side remains opaque.
                var field=Draw(false,.75f,Color.white,0,opening:true);
                var blank=Draw(false,.75f,Color.black,0,opening:true);
                for(int y=size/2-1;y<=size/2;y++)
                {
                    int middle=y*size+8,closed=y*size+24;
                    Check(field[middle].g-blank[middle].g>byte.MaxValue/2 && field[closed].Equals(blank[closed]),
                        "A narrow visible opening lost the ground or exposed the closed bank.");
                }

                // Same XZ and flat ground at inspection and yard height.
                // Pixel 12 sits 3.8125 m inside the visible half, beyond the
                // original single-cell rim. Changing depth alone previously
                // left that whole strip bare. Keep the opposing banks of a
                // small clearing from filling it with the new shoulder.
                int Through(bool yard,bool gap,int x)
                {
                    var white=Draw(false,.75f,Color.white,0,opening:gap,commandHeight:0,yard:yard);
                    var black=Draw(false,.75f,Color.black,0,opening:gap,commandHeight:0,yard:yard);
                    int row=(size/2)*size;
                    int closed=row+(gap ? 24 : 5);
                    Check(white[closed].Equals(black[closed]) &&
                        (gap || white[row+24].g-black[row+24].g==byte.MaxValue),
                        "The yard mist exposed an unknown cell or crossed the clear interior.");
                    return white[row+x].g-black[row+x].g;
                }
                int yardEdge=Through(true,false,12);
                Check(Through(false,false,12)>yardEdge+16 && yardEdge>0 &&
                    Through(true,true,8)>byte.MaxValue/2,
                    "The shoulder lost its depth, erased visible ground or filled a narrow clearing.");

                // Only the strategic ground rim should taper. Four synthetic
                // draws isolate transmission with the same mask and camera XZ.
                // A shoulder-only regression gives the same contrast at x=8.
                var floorLight=Draw(false,.75f,Color.white,0,strategicHeight:0);
                var floorDark=Draw(false,.75f,Color.black,0,strategicHeight:0);
                var raisedLight=Draw(false,.75f,Color.white,0,strategicHeight:1);
                var raisedDark=Draw(false,.75f,Color.black,0,strategicHeight:1);
                for(int y=0;y<size;y++)
                {
                    int edge=y*size+8,hidden=y*size+5,clear=y*size+24;
                    int ground=floorLight[edge].g-floorDark[edge].g;
                    int raised=raisedLight[edge].g-raisedDark[edge].g;
                    Check(ground>0 && 2*ground<raised && raised>byte.MaxValue/6,
                        "Strategic ground edge stayed square or hid a raised contact.");
                    Check(floorLight[hidden].Equals(floorDark[hidden]) && raisedLight[hidden].Equals(raisedDark[hidden])
                        && floorLight[clear].g==byte.MaxValue && floorDark[clear].g==0,
                        "Strategic blend opened the unknown bank or veiled clear ground.");
                }

                // The identical 1 m receiver can be ground on a crest.
                // A public crest keeps its feather. A part another metre
                // above it stays clear, while closed cells remain opaque.
                mist.SetVector("_BankBounds",new Vector4(-extent/2,-extent/2,extent,extent));
                mist.SetTexture("_BankHeight",Texture2D.whiteTexture);
                var crestLight=Draw(false,.75f,Color.white,0,strategicHeight:1);
                var crestDark=Draw(false,.75f,Color.black,0,strategicHeight:1);
                var partLight=Draw(false,.75f,Color.white,0,strategicHeight:2);
                var partDark=Draw(false,.75f,Color.black,0,strategicHeight:2);
                mist.SetVector("_BankBounds",Vector4.zero);
                for(int y=0;y<size;y++)
                {
                    int edge=y*size+8,hidden=y*size+5;
                    int crest=crestLight[edge].g-crestDark[edge].g,part=partLight[edge].g-partDark[edge].g;
                    Check(crest>0 && 2*crest<part && part>byte.MaxValue/6 &&
                        crestLight[hidden].Equals(crestDark[hidden]) && partLight[hidden].Equals(partDark[hidden]),
                        "A public crest was classified as a contact, hid a raised contact, or exposed the closed side.");
                }

                // In the command view one bank is a metre higher than
                // the other. The same height must feather on the east
                // slope but keep a raised contact clear on the west.
                var banks=new Texture2D(4,2,TextureFormat.RFloat,false,true);
                try
                {
                    banks.SetPixelData(new float[]{0,0,1,1,0,0,1,1},0);
                    banks.Apply(false,true);
                    mist.SetTexture("_BankHeight",banks);
                    mist.SetVector("_BankBounds",new Vector4(-extent/2,-extent/2,extent,extent));
                    int Transmission(bool west,float rise)
                    {
                        var white=Draw(west,.75f,Color.white,0,commandHeight:rise);
                        var black=Draw(west,.75f,Color.black,0,commandHeight:rise);
                        int total=0;
                        for(int y=0;y<size;y++)
                        {
                            int edge=y*size+(west ? size-9 : 8),closed=y*size+(west ? size-6 : 5);
                            Check(white[closed].Equals(black[closed]),"A close bank opened the hidden side.");
                            total+=white[edge].g-black[edge].g;
                        }
                        return total;
                    }
                    int eastGround=Transmission(false,1),eastPart=Transmission(false,2);
                    int westGround=Transmission(true,0),westPart=Transmission(true,1);
                    Check(eastGround<eastPart && eastGround<westPart && westGround<westPart,
                        $"Close crest/part transmission east {eastGround}/{eastPart} west {westGround}/{westPart}.");
                }
                finally
                {
                    mist.SetTexture("_BankHeight",null);
                    mist.SetVector("_BankBounds",Vector4.zero);
                    Object.DestroyImmediate(banks);
                }

                // These steep rays never see the horizon blend. Only the
                // broad incident light can change the fully closed bank.
                var low=Draw(false,.25f,Color.magenta,2,sky:Texture2D.blackTexture);
                var high=Draw(false,.25f,Color.magenta,2,sky:Texture2D.whiteTexture);
                var closerLit=Draw(false,.75f,Color.green,2,sky:Texture2D.whiteTexture);
                bool response=false;
                for(int y=0;y<size;y++)
                for(int x=0;x<6;x++)
                {
                    int i=y*size+x;
                    Check(high[i].Equals(closerLit[i]),"Hidden depth reached the lit bank.");
                    response|=high[i].g>low[i].g;
                }
                Check(response,"The wet bank did not receive sky light.");
            }
            finally
            {
                RenderTexture.active=previous;
                RenderTexture.ReleaseTemporary(target);
                Object.DestroyImmediate(opaque);
                Object.DestroyImmediate(sight);
                Object.DestroyImmediate(mist);
            }
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void SurveyMaterialPreservesColorsClampedEdgesAndTint()
        {
            Check(SystemInfo.supportsAsyncGPUReadback,"Requires GPU readback.");
            SurveyCrests();
            ClosedBankRejectsHiddenDepth();
            var material=RidgeShroud.CreateOverlay();
            Check(material!=null,"Missing survey overlay shader.");
            const int width=17,height=4;
            var texture=new Texture2D(RidgeSurveyMask.Aligned(3),RidgeSurveyMask.Aligned(height),
                TextureFormat.RG16,true,true)
            {
                filterMode=FilterMode.Trilinear, wrapMode=TextureWrapMode.Clamp
            };
            var target=RenderTexture.GetTemporary(width,height,0,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);
            var previous=RenderTexture.active;
            bool srgb=GL.sRGBWrite;
            try
            {
                var pixels=texture.GetPixelData<byte>(0);
                for (int y=0;y<height;y++)
                    for (int x=0;x<3;x++)
                    {
                        int p=(y*texture.width+x)*2;
                        pixels[p]=(byte)(x==2 ? 255 : 0);
                        pixels[p+1]=(byte)(x==0 ? 255 : 0);
                    }
                texture.Apply(true,false);
                var tint=new Color(.4f,1,.8f,.75f);
                var land=new Color(.7f,.45f,.2f,1);
                material!.SetVector("_Tint",tint);
                material.SetVector("_SightGrid",RidgeSurveyMask.Grid(3,height));
                RenderTexture.active=target;
                GL.sRGBWrite=false;
                GL.Clear(false,true,land);
                GL.PushMatrix();
                try
                {
                    GL.LoadPixelMatrix(0,width,height,0);
                    Graphics.DrawTexture(new Rect(0,0,width,height),texture,material);
                }
                finally { GL.PopMatrix(); }
                var read=AsyncGPUReadback.Request(target,0,TextureFormat.RGBA32);
                read.WaitForCompletion();
                Check(!read.hasError,"Minimap capture failed.");
                var data=read.GetData<Color32>();
                Color Source(int x)
                {
                    Color c=x<=0 ? new Color32(13,24,36,255) : new Color32(20,39,61,(byte)(x==1?146:0));
                    return QualitySettings.activeColorSpace==ColorSpace.Linear ? c.linear : c;
                }
                for (int x=0;x<width;x++)
                {
                    float u=(x+.5f)*3/width-.5f;
                    int left=Mathf.FloorToInt(u);
                    Color foreground=Color.Lerp(Source(left),Source(left+1),u-left)*tint;
                    Color expected=Color.Lerp(land,foreground,foreground.a);
                    for (int y=0;y<height;y++)
                    {
                        Color actual=data[y*width+x];
                        for (int i=0;i<3;i++)
                            Check(Mathf.Abs(actual[i]-expected[i])<=2.1f/255,"Tint, class or edge mismatch.");
                    }
                }
            }
            finally
            {
                RenderTexture.active=previous;
                GL.sRGBWrite=srgb;
                RenderTexture.ReleaseTemporary(target);
                Object.DestroyImmediate(texture);
                Object.DestroyImmediate(material);
            }
        }
    }
}
