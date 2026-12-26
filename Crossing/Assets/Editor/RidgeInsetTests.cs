#nullable enable
using System;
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

        public static void Verify()
        {
            var hud=new FieldHud { LayoutOnly=true };
            var markers=new DuelDesk.MarkerLayout();
            var map=RidgeMap.Reference;
            foreach(var size in new[]{(1280,720),(1440,810),(1440,900),(1920,1080),(3440,1440)})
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
                var point=DuelDesk.InsetPoint(map,chart,RidgeLayout.OriginX+map.Margin/3,map.MainY);
                var target=DuelDesk.InsetTarget(map,chart,point);
                Check(target.x==RidgeLayout.OriginX+map.Margin/3 && target.y==map.MainY,
                    "chart inverse missed the clicked destination");
                var edge=DuelDesk.InsetTarget(map,chart,chart.max+Vector2.one*.25f);
                Check(edge.x==RidgeLayout.OriginX+map.Margin && edge.y==map.Bottom,"rounded pixel escaped the map");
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
    }
}
