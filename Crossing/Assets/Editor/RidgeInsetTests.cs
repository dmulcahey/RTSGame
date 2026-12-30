#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Crossing.Editor
{
    // Layout-only controls for the live survey. Revisit with the command
    // footer or Watch rails. No scene, publication or player input required.
    public static class RidgeInsetTests
    {
        private static void Check(bool valid,string message)
        {
            if(!valid) throw new InvalidOperationException("Ridge survey: "+message);
        }

        // Check the click against a half-millimetre cell by cross multiplication,
        // independently of the inverse's division and rounding.
        private static bool InCell(double offset,float size,int mm,int spanMm) =>
            2*Math.Abs(offset*spanMm-mm*(double)size)<=size;

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void Verify()
        {
            SurveyReading();
            TidalArms();
            var hud=new FieldHud { LayoutOnly=true };
            var markers=new DuelDesk.MarkerLayout();
            var map=RidgeMap.Reference;
            // One unit inside the 230-wide chart used to round onto the
            // adjacent millimetre. Compute its western offset as a rational.
            const int width=230;
            int westX=RidgeLayout.OriginX-map.Margin;
            int height=map.Bottom-map.Top;
            int offset=(2*map.Margin+width/2)/width;
            var expected=new Vector2Int(westX+offset,map.Top+height/4);
            foreach(int scale in new[]{1,2})
            {
                var box=new Rect(100*scale,80*scale,width*scale,96*scale);
                var click=box.min+new Vector2(scale,box.height/4);
                var actual=DuelDesk.InsetTarget(map,box,click);
                var atWest=DuelDesk.InsetTarget(map,box,click-Vector2.right*scale);
                Check(InCell(scale,box.width,offset,2*map.Margin) && !InCell(scale,box.width,offset+1,2*map.Margin) &&
                    actual==expected && atWest==new Vector2Int(westX,expected.y),
                    $"signed click x{scale} got {actual}, west {atWest}, expected {expected}, west X {westX}");
            }
            foreach(var size in new[]{(960,540),(1280,720),(1440,810),(1440,900),(1920,1080),(3440,1440)})
            foreach(float aspect in new[]{.32f,.6f,10f/9,1.5f,3.25f})
            foreach(var anchor in new[]{HudAnchor.LowerRight,HudAnchor.UpperLeft,HudAnchor.UpperRight})
            foreach(bool swapped in new[]{false,true})
            foreach(int percent in new[]{80,90,100})
            foreach(bool large in new[]{false,true})
            {
                hud.BeginLayout(size.Item1,size.Item2,default);
                markers.Begin(new Rect(0,0,hud.W,hud.H),hud.PixelScale);
                bool mirror=swapped && anchor==HudAnchor.LowerRight;
                var actions=new Rect(hud.W*.5f-400,hud.H-168,800,152);
                var selection=new Rect(mirror ? hud.W-306 : 16,actions.y,290,actions.height);
                var frame=DuelDesk.SurveyFrame(hud.W,actions.yMax,aspect,percent,anchor,swapped,false,
                    large,markers,selection,actions,default);
                var surface=new DuelDesk.SurveyBounds(frame,aspect,large);
                var chart=surface.Chart;
                bool west=mirror || anchor==HudAnchor.UpperLeft;
                Check(frame.width>0 && (west ? frame.x==16 : Mathf.Abs(frame.xMax-hud.W+16)<.01f) &&
                    !hud.Actual(frame).Overlaps(hud.Actual(selection)) && !hud.Actual(frame).Overlaps(hud.Actual(actions)),
                    "lost anchor or overlapped the command footer");
                Check(large || Mathf.Abs(frame.width-246*percent/100f)<.01f &&
                    (anchor!=HudAnchor.LowerRight || Mathf.Abs(frame.yMax-actions.yMax)<.01f),"wrong compact size or bottom");
                Check(chart.height>0 && Mathf.Abs(chart.width/chart.height-aspect)<.001f &&
                    !hud.Actual(chart).Overlaps(hud.Actual(surface.Resize)) &&
                    surface.Header.Contains(surface.Resize.min) && surface.Header.Contains(surface.Resize.max),
                    "distorted chart or overlapping resize");
                var legend=DuelDesk.TeamLegend(surface.Header,surface.Resize,large);
                Check(hud.Actual(legend.Own).xMax<hud.Actual(legend.Foes).x &&
                    legend.Foes.xMax<=surface.Resize.x-25 && !legend.Own.Overlaps(chart) &&
                    !legend.Foes.Overlaps(chart),"team key collided with another seat, compass or chart");

                surface.Reserve(hud,markers);
                markers.EndControls();
                surface.Surface(hud,Color.white);
                foreach(var box in new[]{surface.Resize,chart,surface.Body})
                {
                    var at=hud.Actual(box).max-Vector2.one*.25f;
                    Check(hud.Hit(at,false) && !markers.OnField(new Rect(at/hud.PixelScale,Vector2.one)),
                        "painted edge exposed to field action or marker");
                }
                if(aspect==.32f)
                {
                    var gap=new Rect(frame.x+4,chart.center.y,4,4);
                    Check(frame.Contains(gap.center) && !hud.Hit(gap.center*hud.PixelScale,false) && markers.Fits(gap),
                        "full frame stole a transparent gutter");
                }
                // A compact chart can map adjacent millimetres to the same
                // float. Check the displayed mark exactly, then require the
                // represented click to lie in the returned millimetre's cell.
                int dx=map.Margin/3;
                var point=DuelDesk.InsetPoint(map,chart,RidgeLayout.OriginX+dx,map.MainY);
                string Station() => $"{size} aspect={aspect:R} {anchor} swapped={swapped} {percent}% large={large} "+
                    $"chart=({chart.x:R},{chart.y:R},{chart.width:R},{chart.height:R})";
                var mark=new Vector2((float)(chart.x+chart.width*(.5+dx/(2d*map.Margin))),
                    (float)(chart.y+chart.height*(1-(map.Bottom-map.MainY)/(double)height)));
                Check(point.x==mark.x && point.y==mark.y,
                    $"chart mark ({point.x:R},{point.y:R}) expected ({mark.x:R},{mark.y:R}) {Station()}");
                var target=DuelDesk.InsetTarget(map,chart,point);
                Check(InCell((double)point.x-chart.x,chart.width,target.x-westX,2*map.Margin) &&
                    InCell((double)point.y-chart.y,chart.height,target.y-map.Top,height),
                    $"inverse ({point.x:R},{point.y:R}) missed cell {target} {Station()}");
                foreach(float overhang in new[]{0f,.25f})
                {
                    var near=DuelDesk.InsetTarget(map,chart,chart.min-Vector2.one*overhang);
                    var far=DuelDesk.InsetTarget(map,chart,chart.max+Vector2.one*overhang);
                    var min=new Vector2Int(westX,map.Top);
                    var max=new Vector2Int(RidgeLayout.OriginX+map.Margin,map.Bottom);
                    Check(near==min && far==max,
                        $"rounded pixel escaped the map {Station()} overhang={overhang} "+
                        $"max=({chart.xMax:R},{chart.yMax:R}) got {near}..{far}, expected {min}..{max}");
                }
            }

            // The old fixed layout collides with both a left command card
            // and a mirrored Watch timeline. Keep these as adverse controls.
            hud.BeginLayout(1440,810,default);
            markers.Begin(new Rect(0,0,hud.W,hud.H),hud.PixelScale);
            Rect Place(Rect footer,Rect study,bool distant=false,bool expanded=false) =>
                DuelDesk.SurveyFrame(hud.W,hud.H-16,.6f,90,HudAnchor.LowerRight,true,distant,expanded,
                    markers,default,footer,study);
            Rect watch=new Rect(94,596,1066,214);
            var old=Place(default,default);
            Check(old.Overlaps(watch) && !Place(watch,default).Overlaps(watch) &&
                Place(default,default,true).yMax<old.yMax,"Watch timeline or overview bank hidden");
            markers.Control(hud,DuelDesk.OrdersCard);
            var actionsBar=new Rect(320,642,800,152);
            var projects=new Rect(148,557,1144,79);
            var candidate=Place(actionsBar,projects,false,true);
            Check(old.Overlaps(DuelDesk.OrdersCard) && candidate.width>0 &&
                !candidate.Overlaps(DuelDesk.OrdersCard) && !candidate.Overlaps(actionsBar) &&
                !candidate.Overlaps(projects),"expanded map obscured orders or research");
        }

        // The land tint reads only neutral collision. Revisit the key
        // if the texture starts storing canopy, private cuts or sight.
#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void CrownChart()
        {
            var survey=RidgeMap.Reference;
            var map=survey.WithSites(Array.Empty<RidgeSite>());
            var intact=new DuelDesk.InsetLandKey(map);
            Check(!intact.Matches(survey) && intact.Matches(map),"placement mode aliased the land texture");
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            {
                ulong crown=1UL<<(bank*RidgeFeature.PerBank);
                ulong grove=1UL<<RidgeFeature.Grove(bank,bank==0 ? 0 : map.GroveCount-1);
                var stone=map.Cover(bank,0);
                var bare=map.WithClearings(crown);
                var cut=map.WithClearings(grove);
                var both=map.WithClearings(grove|crown);
                var neutral=DuelDesk.InsetGround(both);
                Check(intact.Matches(bare) && !intact.Matches(cut) && !intact.Matches(both) &&
                    new DuelDesk.InsetLandKey(cut).Matches(both) &&
                    neutral.ClearedMask==(grove|crown) && neutral.Blocked(stone.X,stone.Y),
                    "lost a private clearing, removed rock or repainted for fixed crown loss");
            }
        }

        // Public geological hints must survive a small chart without becoming
        // resource pins. Revisit with TryProspect or the compact symbol.
#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void SearchAreas()
        {
            var map=RidgeMap.Reference;
            var chart=new Rect(20,80,205,84);
            var left=new DuelView { Layout=map,Seat=0,Config=RidgeConfig.Standard }.PairedView();
            var right=new DuelView { Layout=map,Seat=1,Config=RidgeConfig.Standard }.PairedView();
            var dates=new int[map.SiteTotal];
            Array.Fill(dates,-1);
            var empty=new int[map.SiteTotal];
            var unknown=new int[map.SiteTotal];
            Array.Fill(unknown,-1);
            left.Remaining=empty;
            right.Remaining=unknown;
            int count=0;
            for(int i=0;i<map.SiteTotal;i++)
            {
                if(!left.TryProspect(i,out var area))
                {
                    Check(!DuelDesk.InsetProspect(left,i,chart,out _),"private home or inactive search mark");
                    continue;
                }
                var point=DuelDesk.InsetPoint(map,chart,area.X,area.Y);
                Check(DuelDesk.InsetProspect(left,i,chart,out var a) && a==point &&
                    DuelDesk.InsetProspect(right,i,chart,out var b) && b==point,
                    "undiscovered quantity or exact deposit displaced a search area");
                dates[i]=0;
                left.SurveyTicks=dates;
                Check(!DuelDesk.InsetProspect(left,i,chart,out _) &&
                    DuelDesk.InsetProspect(right,i,chart,out _),"discovery leaked or left a stale prospect");
                count++;
            }
            Check(count>0 && !DuelDesk.InsetProspect(right,-1,chart,out _) &&
                !DuelDesk.InsetProspect(right,map.SiteTotal,chart,out _),"missing or invalid prospect");
            foreach(float scale in new[]{.6f,1f,1.2f,2.4f})
            {
                var pixels=new Rect(chart.min*scale,chart.size*scale);
                foreach(var point in new[]{chart.min,chart.center,chart.max})
                {
                    var dot=DuelDesk.ProspectDots(pixels,point,scale);
                    Check(dot.height>=1 && dot.width==5*dot.height && dot.height<=2*scale &&
                        dot.x>=pixels.x && dot.xMax<=pixels.xMax && dot.y>=pixels.y && dot.yMax<=pixels.yMax,
                        "compact dots merged, obscured the chart or escaped a clipped edge");
                }
            }
            Check(DuelDesk.ProspectDots(new Rect(0,0,4,1),chart.center,1)==default,
                "painted a mark outside a collapsed chart");
        }

        // One ordinary roll and its production chart. A road stroke across
        // a tidal cut can suggest a nonexistent crossing. The field ray must
        // reach the same public surface without turning it into a ship lane.
        // Revisit with the survey pitch, terrain datum or navigable waters.
        private static void TidalArms()
        {
            const int draw=-1241888511;
            int cover=RidgeConfig.Standard.CoverCount;
            Check(RidgeMap.TryRollBoard(draw,false,cover,null,out var fresh) && fresh.Tributaries.Length>0,
                "ordinary roll did not select the inlet");
            var map=fresh;
            var prior=RidgeMap.Generate(68231,false,cover);
            Check(ValleyScene.RiverChanged(prior,map) &&
                !ValleyScene.RiverChanged(map,map.WithSites(Array.Empty<RidgeSite>())),
                "tidal mesh retained on survey change or retired for a private occupant");
            var pixels=DuelDesk.SurveyPixels(map,out int w,out int h);
            Check(w*1000==2*map.Margin && h*1000==map.Bottom-map.Top && pixels.Length==w*h,
                "inlet chart lost its full extent");
            // The inset draws the same wet strip through the surveyed lip
            // and into the sea. Check the full width at metre-cell centres.
            for(int dx=500-map.NorthOutletHalf;dx<map.NorthOutletHalf;dx+=1000)
            for(int dy=-500;dy<=500;dy+=1000)
            {
                int x=RidgeLayout.OriginX+dx,y=map.ShelfTop+dy;
                int col=(dx+map.Margin)/1000,row=(y-map.Top)/1000;
                Color32 pixel=pixels[(h-1-row)*w+col];
                Check(pixel.b>pixel.g && pixel.g>2*pixel.r && (dy<0 ? map.Coast.Wet(x,y) : map.RiverWet(x,y)),
                    $"clipped inlet on the public chart {x},{y}");
            }
            var report=new DuelView { Layout=map,Passages=new RidgePassage[map.SpanCount] };
            var rows=DuelDesk.PassageChoices(report);
            Check(rows.Count==map.SpanCount,"Lost a public road or an eligible field site.");
            for(int slot=0;slot<rows.Count;slot++)Check(rows[slot]==slot,"Crossing action changed slot.");
            report.Passages=new RidgePassage[map.SpanCount+1];
            Check(DuelDesk.PassageChoices(report).Count==0,"Stale report offered a crossing action.");
            int witnesses=0;
            foreach(var p in map.Tributaries)
            {
                int col=(p.X-RidgeLayout.OriginX+map.Margin)/1000;
                int row=((p.Low+p.High)/2-map.Top)/1000;
                int x=RidgeLayout.OriginX-map.Margin+col*1000+500;
                int y=map.Top+row*1000+500;
                if(map.SouthOutletHalf>0 && Math.Abs(p.X-RidgeLayout.OriginX)==map.SouthOutletHalf && map.TributaryWet(p.X,y))
                {
                    // Between the last section and the meandering main
                    // channel the chart must agree with the rendered mouth.
                    int side=Math.Sign(p.X-RidgeLayout.OriginX);
                    for(int dx=500;dx<map.SouthOutletHalf;dx+=1000)
                    {
                        int u=p.X-side*dx;
                        if(!RiverBanks.InTributary(map,RidgeField.World(u,y,map.Station))) continue;
                        Check(map.RiverWet(u,y),$"chart pinched off a tidal mouth at {u},{y}");
                    }
                }
                if(!map.TributaryWet(x,y) || map.Coast!.Wet(x,y))continue;
                Color32 water=pixels[(h-1-row)*w+col];
                Check(water.b>water.g && water.g>2*water.r && map.RiverWet(x,y) && !map.Coast!.Wet(x,y),
                    $"missing arm or false road/ship lane at {x},{y}");
                if(witnesses>0)continue;
                // Select a real dry control on a second current map. A
                // low bank alone extends an oblique pick to the water plane.
                bool Dry(int u)=>Mathf.Abs(u-RidgeLayout.OriginX)<prior.LandMargin &&
                    prior.Grade(u,y)>0 && !prior.RiverWet(u,y);
                if(y<=prior.ShelfTop || !Dry(x-1000) || !Dry(x) || !Dry(x+1000))continue;
                witnesses++;
                float Pick(RidgeMap layout,float slope)
                {
                    var target=RidgeField.World(x,y,layout.Station);
                    target.y=ValleyFall.Water;
                    var approach=new Vector3(slope,-1,0).normalized;
                    var ray=new Ray(target-approach*12,approach);
                    float limit=ValleyScene.GroundLimit(ray,layout,(layout.MainY-layout.ShelfTop)*.001f);
                    return ValleyScene.RayPoint(ray,limit).y;
                }
                foreach(float slope in new[]{.25f,-.25f})
                    Check(Mathf.Abs(Pick(map,slope)-ValleyFall.Water)<.001f && Mathf.Abs(Pick(prior,slope))<.001f,
                    $"oblique ray stopped short or extended the dry chart at {x},{y}");
            }
            Check(witnesses>0,"missing matched wet and dry oblique picks");
        }

        // Synthetic overlap, reorientation and lost-view controls. Use the
        // real published mark list and compare label clearance to an
        // independent rectangle test, including a 64-bit mask boundary.
        private static void SurveyReading()
        {
            Check(DuelDesk.InsetState(true,false,2)=="No sight report" &&
                DuelDesk.InsetState(true,true,0)=="Unscouted" &&
                DuelDesk.InsetState(true,true,1)=="Last seen" &&
                DuelDesk.InsetState(true,true,2)=="In sight" &&
                DuelDesk.InsetState(false,false,0)=="Full map","unavailable observation or stale visibility");
            Check(DuelDesk.SurveyHeading(Vector3.forward)==Vector2.down &&
                DuelDesk.SurveyHeading(Vector3.back)==Vector2.up &&
                DuelDesk.SurveyHeading(Vector3.right-Vector3.up)==Vector2.right &&
                DuelDesk.SurveyHeading(Vector3.down)==Vector2.zero,"camera yaw or north reversed");
            var map=RidgeMap.Reference;
            var hud=new FieldHud { LayoutOnly=true };
            var marks=new DuelDesk.InsetMarks();
            var area=new Rect(20,80,128,96);
            var roster=RidgeRoster.Pair(Side.Custodians,Side.FarShore,false);
            var v=DuelView.EditorAudience(roster,0,new[] {
                new Contact { Id=1,Seat=0,Health=1,Kind=Hull.Worker,X=RidgeLayout.OriginX,Y=(map.Top+map.Bottom)/2 }
            });
            var selected=new HashSet<int>();
            marks.Observe(v,selected);
            foreach(float scale in new[]{1f,.75f,1.5f})
            {
                hud.BeginLayout(1440*scale,810*scale,default);
                marks.Prepare(v,hud,area,scale,false,true);
                Check(marks.Marks.Count==1 && marks.Marks[0].Point==area.center,"missing disclosed mark");
                var live=hud.Actual(new Rect(area.center-Vector2.one*2,Vector2.one*4));
                for(int x=0;x<100;x++)
                {
                    var tag=hud.Actual(new Rect(area.x+x,area.center.y-8,26,16));
                    Check(marks.ClearForLabel(tag)==!live.Overlaps(tag),"caption overwrote a visible contact");
                }
                marks.Prepare(v,hud,area,scale,false,true);
                Check(marks.Projected==0 && !marks.ClearForLabel(live),"label check changed cached geometry");
                for(int i=0;i<8;i++)
                {
                    var label=DuelDesk.InsetTag(area.center,38,i);
                    Check(!label.Contains(area.center) && marks.ClearForLabel(hud.Actual(label)),
                        "a role tag displaced its target");
                }
            }
            marks.Clear();
            Check(!marks.ClearForLabel(hud.Actual(area)),"revocation retained previous clearance");
            foreach(int width in new[]{96,181,205,230,350,444})
            {
                var chart=new Rect(0,0,width,100);
                int metres=DuelDesk.SurveyInterval(map,chart);
                int target=RidgeLayout.OriginX-map.Margin+metres*1000;
                float pitch=DuelDesk.InsetPoint(map,chart,target,map.MainY).x;
                Check(pitch>=35.99f && pitch<=90.01f &&
                    DuelDesk.InsetTarget(map,chart,new Vector2(pitch,chart.center.y)).x==target,
                    "grid and inverse map projection disagree");
            }
        }
    }
}
