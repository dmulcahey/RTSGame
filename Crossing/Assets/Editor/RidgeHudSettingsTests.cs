#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Crossing.Editor
{
    // Use the actual page and submitted hit rectangles. A temporary profile
    // catches unintended writes to bindings and cross-profile Custom leaks.
    // Revisit the expected reading order when the player page changes.
    internal static class RidgeHudSettingsTests
    {
        private enum Cell
        {
            Card, Immersive, Balanced, Command, HighContrast, Cinematic, Custom,
            Scale, MapSize, Contrast, Density, Corner, Reduced, Opacity, MapOpacity,
            Fade, Raise, Swap, Pin, Text, Back
        }
        private static void Check(bool ok,string reason)
        {
            if(!ok) throw new InvalidOperationException("HUD settings failed at "+reason);
        }

        internal static void Run()
        {
            var dir=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"Crossing-hud-"+Guid.NewGuid().ToString("N")));
            try { Exercise(dir.FullName); }
            finally { dir.Delete(true); }
        }

        private static void Exercise(string root)
        {
            var settings=new RidgeHudSettings();
            var keys=new RidgeBindings();
            var ui=new FieldHud { LayoutOnly=true };
            var hits=new List<FieldHud.HitKey>();
            int cinematic=0,returned=0;
            bool playing=false;
            // Mirror ApplyHudPreferences before each new layout, also when a
            // profile reload replaces the settings object. Check physical scale
            // independently of the submitted hits and the SurfaceScale getter.
            void Begin(int width,int height)
            {
                ui.Display=settings;
                ui.TextSize=keys.TextSize;
                ui.BeginLayout(width,height,Vector2.zero);
                float expected=FieldHud.LayoutScale(width,height)*settings.ScalePercent/100f;
                Check(Mathf.Approximately(ui.PixelScale,expected) &&
                    Mathf.Approximately(ui.Tint(Color.white,HudSurface.Map).a,settings.Opacity(HudSurface.Map)),
                    "unbound scale or map opacity at "+settings.ScalePercent+"%");
            }
            void Paint(int width=1440,int height=900)
            {
                Begin(width,height);
                settings.Draw(ui,keys,playing,()=>cinematic++,()=>returned++);
                hits.Clear();
                ui.SaveHits(hits);
                Check(hits.Count==(int)Cell.Back+1,"missing or extra button");
            }
            Vector2 Point(Cell cell)=>hits[(int)cell].Pixels.center;
            void Press(Cell cell)
            {
                Paint();
                Check(ui.Hit(Point(cell),true),"pointer "+cell);
            }
            void Percent(HudSurface surface,int expected)=>
                Check(Mathf.Abs(settings.Opacity(surface)-expected/100f)<.0001f,"opacity "+surface+" expected "+expected);
            void Balanced()
            {
                Check(settings.Profile==HudProfile.Balanced && settings.MapAnchor==HudAnchor.LowerRight &&
                    settings.ScalePercent==90 && settings.MapPercent==90 && settings.Density==HudDensity.Balanced &&
                    !settings.HighContrast && !settings.ReducedEffects && !settings.AutoFade && !settings.Pinned &&
                    !settings.RaisePanels && !settings.LeftHanded,"Balanced defaults");
                Percent(HudSurface.Resources,65); Percent(HudSurface.Navigation,50);
                Percent(HudSurface.Command,70); Percent(HudSurface.Map,90);
                Percent(HudSurface.Help,60); Percent(HudSurface.Focus,90); Percent(HudSurface.Warning,95);
            }
            var sizes=new[]{(720,405),(1440,900),(2560,1440),(3440,1440),(3840,2160),(5120,2880)};
            void PagePixels()
            {
                foreach(var (width,height) in sizes)
                {
                    Paint(width,height);
                    var frame=new Rect(0,0,width,height);
                    var card=hits[(int)Cell.Card].Pixels;
                    float expected=FieldHud.LayoutScale(width,height)*settings.ScalePercent/100f;
                    Check(frame.Contains(card.min) && frame.Contains(card.max),"page clipped");
                    for(int i=1;i<hits.Count;i++)
                    {
                        var box=hits[i].Pixels;
                        var design=hits[i].Box;
                        Check(card.Contains(box.min) && card.Contains(box.max) &&
                            Mathf.Abs(box.width-design.width*expected)<=1.001f && Mathf.Abs(box.height-design.height*expected)<=1.001f &&
                            Mathf.Abs(box.x-design.x*expected)<=.51f && Mathf.Abs(box.y-design.y*expected)<=.51f,
                            $"button {(Cell)i} at {width}×{height}, {settings.ScalePercent}%");
                        for(int j=1;j<i;j++) Check(!box.Overlaps(hits[j].Pixels),"overlap "+(Cell)i+" and "+(Cell)j);
                    }
                }
            }
            // Return to the field with the reloaded Custom scale and map.
            // Use a staged panel-free field and the actual survey hit surface.
            void FieldPixels()
            {
                var markers=new DuelDesk.MarkerLayout();
                var map=RidgeMap.Reference;
                float aspect=2f*map.Margin/(map.Bottom-map.Top);
                foreach(var (width,height) in sizes)
                {
                    Paint(width,height);
                    var back=Point(Cell.Back);
                    Check(ui.Hit(back,true),"exit page");
                    Begin(width,height);
                    markers.Begin(new Rect(0,0,ui.W,ui.H),ui.PixelScale);
                    var frame=DuelDesk.SurveyFrame(ui.W,ui.H,aspect,settings.MapPercent,settings.MapAnchor,
                        settings.LeftHanded,false,false,markers,default,default,default);
                    var mapBounds=new DuelDesk.SurveyBounds(frame,aspect,false);
                    mapBounds.Reserve(ui,markers);
                    markers.EndControls();
                    mapBounds.Surface(ui,ui.Tint(Color.white,HudSurface.Map));
                    var box=ui.Actual(mapBounds.Body);
                    var edge=box.max-Vector2.one*.5f;
                    Check(frame.width>0 && frame.center.x<ui.W*.5f && !ui.SameHit(hits,back) && !ui.Hit(back,false) &&
                        ui.Hit(edge,false) && !ui.Hit(edge+Vector2.right,false) &&
                        !markers.OnField(new Rect(edge/ui.PixelScale,Vector2.one)),
                        $"scaled field return at {width}×{height}");
                }
            }
            // At fractional scales, Stop and Dismiss used to intercept
            // an unpainted column of the battlefield. Exercise each
            // shared edge, actual registration and both adjacent pixels.
            // The old independent width rounding is the adverse control.
            void SharedEdges()
            {
                bool reproduced=false;
                foreach(var (width,height) in new[]{(1440,900),(1920,1080),(1280,720),(3440,1440)})
                {
                    Begin(width,height);
                    var band=new Rect((ui.W-800)*.5f,ui.H-102,800,54);
                    var help=new DuelDesk.HeaderControls(ui.W,false).Advisory;
                    foreach(var (parent,tail) in new[]{(band,146),(help,86)})
                    {
                        Begin(width,height);
                        float cut=parent.xMax-tail;
                        Rect first=Rect.MinMaxRect(parent.x,parent.y,cut,parent.yMax);
                        Rect last=Rect.MinMaxRect(cut,parent.y,parent.xMax,parent.yMax);
                        Rect box=ui.Actual(parent), a=ui.Actual(first), b=ui.Actual(last);
                        float s=ui.PixelScale;
                        reproduced|=Mathf.Round(cut*s)+Mathf.Ceil(tail*s)>
                                    Mathf.Round(parent.x*s)+Mathf.Ceil(parent.width*s);
                        int invoked=0;
                        ui.Block(first,()=>invoked=1);
                        ui.Block(last,()=>invoked=2);
                        bool PressAt(float x)=>ui.Hit(new Vector2(x,b.center.y),true);
                        Check(a.x==box.x && a.xMax==b.x && b.xMax==box.xMax &&
                            a.yMin==b.yMin && a.yMax==b.yMax &&
                            PressAt(a.xMax-.5f) && invoked==1 &&
                            PressAt(b.x+.5f) && invoked==2 && PressAt(box.xMax-.5f) &&
                            !PressAt(box.xMax+.5f) && !PressAt(box.x-.5f),
                            $"paint and action edges at {width}×{height} split {tail}");
                        Check(ui.Actual(new Rect(cut,0,0,1)).width==0 &&
                            ui.Actual(new Rect(cut,0,.01f,1)).width>=1,"empty or thin meter");
                    }
                }
                Check(reproduced,"missing invisible column control");
            }
            Balanced();
            SharedEdges();
            PagePixels();
            Press(Cell.Cinematic);
            Check(cinematic==0,"entered cinematic from menu");
            Paint();
            Check(ui.Traverse(1),"focus");
            Paint();
            Check(ui.Activate() && settings.Profile==HudProfile.Immersive && settings.ScalePercent==85 &&
                settings.MapPercent==80 && settings.Density==HudDensity.Compact && settings.AutoFade &&
                settings.Status.Contains("session"),"session keyboard choice across repaint");
            Percent(HudSurface.Navigation,40);
            // Deliberate unbound control reproduces the old 100% geometry.
            ui.Display=null;
            ui.BeginLayout(3840,2160,default);
            var unbound=ui.PixelScale;
            PagePixels();
            Paint(3840,2160);
            Check(ui.PixelScale<unbound,"Immersive left geometry at full scale");
            Paint();
            Check(ui.Traverse(1),"retired focus");
            var previous=new List<FieldHud.HitKey>(hits);
            Press(Cell.Command);
            Paint();
            Check(!ui.Activate() && !ui.SameHit(previous,Point(Cell.Scale)) && settings.Pinned &&
                settings.Density==HudDensity.Detailed && settings.ScalePercent==100 && settings.MapPercent==100,
                "stale activation or command preset");
            PagePixels();

            keys.Load(root);
            keys.KeyHints=true; keys.Motion=75; keys.Save();
            string controls=Directory.GetFiles(root)[0],before=File.ReadAllText(controls);
            string file=Path.Combine(root,RidgeHudSettings.FileName);
            settings.Load(root);
            Balanced();
            Check(!File.Exists(file),"loading wrote defaults");
            // A saved 100% Custom choice must survive loading the smaller
            // Balanced preset, including when the two scales used to match.
            Press(Cell.Scale);
            Check(settings.Profile==HudProfile.Custom && settings.ScalePercent==100,"90 to 100 scale");
            string fullSize=File.ReadAllText(file);
            Press(Cell.Balanced);
            settings.Load(root);
            Balanced();
            Press(Cell.Custom);
            Check(settings.ScalePercent==100 && File.ReadAllText(file)==fullSize,"saved full-size Custom");
            Press(Cell.Scale);
            Check(settings.ScalePercent==85,"100 to 85 scale");
            Press(Cell.MapSize); Press(Cell.Reduced); Press(Cell.Density);
            Press(Cell.Opacity); Press(Cell.MapOpacity); Press(Cell.Raise); Press(Cell.Swap); Press(Cell.Pin);
            Press(Cell.Fade);
            Check(settings.LeftHanded,"lower swap");
            Press(Cell.Corner);
            Press(Cell.Swap);
            Check(!settings.LeftHanded && settings.MapAnchor==HudAnchor.UpperRight,"upper corner swap");
            Press(Cell.Corner);
            void Custom()
            {
                Check(settings.Profile==HudProfile.Custom && settings.ScalePercent==85 && settings.MapPercent==100 &&
                    settings.MapAnchor==HudAnchor.UpperLeft && settings.Density==HudDensity.Detailed &&
                    settings.RaisePanels && settings.Pinned && settings.AutoFade && !settings.LeftHanded &&
                    settings.ReducedEffects && !settings.HighContrast,"Custom restoration");
                Percent(HudSurface.Command,75); Percent(HudSurface.Map,95);
            }
            Custom();
            Press(Cell.Contrast);
            Press(Cell.Opacity); Press(Cell.MapOpacity);
            foreach(HudSurface surface in Enum.GetValues(typeof(HudSurface))) Percent(surface,100);
            Press(Cell.Contrast);
            Custom();
            Press(Cell.HighContrast);
            Check(settings.HighContrast && settings.Profile==HudProfile.HighContrast && settings.ScalePercent==100,
                "contrast preset");
            Press(Cell.Balanced);
            Balanced();
            Check(File.ReadAllText(controls)==before,"HUD overwrote bindings");
            settings=new RidgeHudSettings();
            settings.Load(root);
            Balanced();
            Press(Cell.Custom);
            Custom();
            string valid=File.ReadAllText(file);
            playing=true;
            Press(Cell.Cinematic);
            PagePixels();
            FieldPixels();
            Check(cinematic==1 && returned==sizes.Length && File.ReadAllText(file)==valid,"cinematic or return mutated settings");
            Custom();
            Press(Cell.Text);
            keys.Load(root);
            Check(keys.TextSize==115 && keys.KeyHints && keys.Motion==75 && File.ReadAllText(file)==valid,
                "separate type size and preserved controls");
            string enlarged=File.ReadAllText(controls);
            Press(Cell.Balanced);
            settings.Load(root);
            Balanced();
            Paint();
            Check(ui.TextSize==115 && File.ReadAllText(controls)==enlarged,"Balanced reset type size");
            Press(Cell.Custom);
            Custom();
            Press(Cell.Corner);
            Check(settings.LeftHanded,"lower swap preference lost");
            Press(Cell.Scale);
            Press(Cell.MapSize);
            settings.Load(root);
            Check(settings.Profile==HudProfile.Custom && settings.ScalePercent==90 && settings.MapPercent==80 &&
                keys.TextSize==115 && File.ReadAllText(controls)==enlarged,"85 to 90 scale, map cycle or type size");
            PagePixels();
            Press(Cell.Opacity);
            Press(Cell.MapOpacity);
            Percent(HudSurface.Resources,55); Percent(HudSurface.Map,80);

            void Reject(string invalid)
            {
                File.WriteAllText(file,invalid);
                settings.Load(root);
                Balanced();
                Check(settings.Status.Contains("unreadable") && File.ReadAllText(file)==invalid,"malformed profile applied or rewritten");
            }
            Reject(""); Reject(valid.Replace("Custom","Cinematic")); Reject(valid.Replace("Custom","0"));
            Reject(valid.Replace("Custom","Unknown")); Reject(valid+"Pinned=0\n"); Reject(new string('x',8193));
            string[] lines=valid.TrimEnd().Split('\n');
            for(int i=1;i<lines.Length;i++)
            {
                string key=lines[i].Split('=')[0];
                Reject(valid.Replace(lines[i],key+"=999").Replace("Custom","Command"));
            }
            Reject(valid.Replace("ScalePercent=85","ScalePercent=89"));
            Reject(valid.Replace(lines[1],lines[2]));
            Reject(valid.Replace(lines[1]+"\n",""));
            File.WriteAllText(file,valid);
            settings.Load(root);
            Custom();
            string other=Path.Combine(root,"other");
            settings.Load(other);
            Balanced();
            Press(Cell.Custom);
            Check(settings.ScalePercent==90 && !settings.LeftHanded && !settings.ReducedEffects &&
                File.ReadAllText(file)==valid,"cross-profile leak");
            string conflict=Path.Combine(root,"blocked");
            Directory.CreateDirectory(Path.Combine(conflict,RidgeHudSettings.FileName));
            settings.Load(conflict);
            Press(Cell.Command);
            Check(settings.Profile==HudProfile.Command && settings.Status.Contains("session") &&
                Directory.GetFiles(conflict).Length==0 && Directory.GetFiles(root).Length==2,"failed write or temp leak");
        }
    }
}
