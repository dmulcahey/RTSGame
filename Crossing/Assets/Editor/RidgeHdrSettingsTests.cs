#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;
using Local=Crossing.RidgeLocalSettings;
using Preference=Crossing.RidgeLocalSettings.HdrPreference;

namespace Crossing.Editor
{
    public static class RidgeHdrSettingsTests
    {
        private static void Check(bool ok,string reason)
        {
            if (!ok) throw new InvalidOperationException("HDR settings failed at "+reason);
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void Run()
        {
            var hdr=Local.Hdr;
            Check(hdr.Key=="hdr" && hdr.Min==0 && hdr.Max==2 && hdr.Default==(int)Preference.Auto &&
                hdr.Format(0)=="Auto" && hdr.Format(1)=="On" && hdr.Format(2)=="Off" &&
                !hdr.Order && !hdr.Link && !hdr.ControlsWorkload,"local catalogue");
            var root=Path.Combine(Path.GetTempPath(),"Crossing-display-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var args=Array.Empty<string>();
                string file=Path.Combine(root,"RidgeLocal.v1");
                File.WriteAllText(file,"qualityFloor=91\neffectsDetail=1\n");
                var settings=new Local(args,root);
                Check(settings.HdrMode==Preference.Auto && settings[Local.QualityFloor]==91 &&
                    settings[Local.EffectsDetail]==1,"existing profile");
                int changes=0,retunes=0;
                settings.HdrChanged+=()=>changes++;
                settings.PresentationChanged+=()=>retunes++;
                foreach (var preference in new[]{Preference.On,Preference.Off})
                {
                    int value=(int)preference;
                    int prior=changes;
                    Check(settings.TrySet(hdr.Key,value) && settings.TrySet(hdr.Key,value) &&
                        settings.HdrMode==preference && changes==prior+1 && retunes==0,"change only once");
                    var saved=new Local(args,root);
                    Check(saved.HdrMode==preference && saved[Local.QualityFloor]==91 &&
                        saved[Local.EffectsDetail]==1,"save and reload "+preference);
                }
                string original=File.ReadAllText(file);
                Check(!settings.TrySet(hdr.Key,hdr.Max+1) && !settings.TrySet(hdr.Key,hdr.Min-1) &&
                    settings.HdrMode==Preference.Off && changes==2 && File.ReadAllText(file)==original,
                    "reject invalid preferences without notification or save");
                string request=Path.Combine(root,"request.txt");
                File.WriteAllText(request,"hdr=1\n");
                string[] flags={"-batchmode","-ridge-local-settings",request};
                var session=new Local(flags,root);
                session.HdrChanged+=()=>throw new InvalidOperationException("Locked HDR preference changed.");
                Check(session.IsLocked(hdr.Key) && session.HdrMode==Preference.On &&
                    !session.TrySet(hdr.Key,hdr.Default),"session lock");
                session.Reset();
                var batch=new Local(new[]{"-batchmode"},root);
                Check(session.HdrMode==Preference.On && batch.HdrMode==Preference.Auto &&
                    batch.TrySet(hdr.Key,(int)Preference.On) && File.ReadAllText(file)==original &&
                    File.ReadAllText(request)=="hdr=1\n","session isolation");
                foreach (var invalid in new[]{"hdr=3","hdr=-1","hdr=0\nhdr=1","hdr=On"})
                {
                    File.WriteAllText(request,invalid);
                    bool rejected=false;
                    try { _=new Local(flags,root); }
                    catch(InvalidDataException) { rejected=true; }
                    Check(rejected && File.ReadAllText(file)==original,"invalid request "+invalid);
                }
                settings.Reset();
                settings.Reset();
                Check(settings.HdrMode==Preference.Auto && changes==3 && new Local(args,root).HdrMode==Preference.Auto,
                    "reset and reload");
                Output(root);
            }
            finally { Directory.Delete(root,true); }

            var rules=RidgeConfig.Standard;
            string valid=rules.ExportText();
            Check(RidgeConfig.TryImportText(valid,out var imported,out _) && imported.Hash==rules.Hash,"host rules");
            foreach (var f in new[]{hdr,Local.Pacing,Local.Quality,Local.DynamicResolution})
                Check(!RidgeConfig.TryImportText(valid+"\n"+f.Key+"="+f.Min+"\n",out _,out _),
                    "reject host setting "+f.Key);
            var keys=new RidgeBindings();
            foreach (var context in new[]{RidgeFocus.Menu,RidgeFocus.Game,RidgeFocus.Watch,RidgeFocus.Plan})
            {
                keys.Context=context;
                Check(keys.Available(RidgeKey.Controls),"Controls access "+context);
            }
            Layout();
        }

        private static void Output(string root)
        {
            var lo = new Vector2Int(640, 360);
            var hi = lo * 2;
            var limits = UpscalerResolutionInfo.Range(lo, hi);
            Check(RidgeUpscaling.Fits(limits, lo) && RidgeUpscaling.Fits(limits, hi) &&
                !RidgeUpscaling.Fits(limits, lo - Vector2Int.right) &&
                !RidgeUpscaling.Fits(limits, hi + Vector2Int.up) &&
                !RidgeUpscaling.Fits(default, Vector2Int.zero), "temporal size range");
            Check(RidgeUpscaling.Fits(UpscalerResolutionInfo.Fixed(hi), hi) &&
                !RidgeUpscaling.Fits(UpscalerResolutionInfo.Fixed(hi), lo), "fixed temporal size");
            string[] filters={RidgeMetalHistory.Temporal,RidgeMetalHistory.Automatic};
            Check(RidgeMetalHistory.RestoreId(string.Empty,filters)==RidgeMetalHistory.Automatic &&
                RidgeMetalHistory.RestoreId(string.Empty,new[]{RidgeMetalHistory.Temporal})==null &&
                RidgeMetalHistory.RestoreId("unknown camera filter",filters)==null,
                "native cameras restore URP auto and unknown filters are left alone");
            var empty=Array.Empty<string>();
            var live=new Local(empty,root);
            var rate=Local.Pacing;
            var quality=Local.Quality;
            var dynamic=Local.DynamicResolution;
            Check(live[rate]==0 && live[quality]==1 && live[dynamic]==1 && rate.Format(0)=="Auto" &&
                live.TargetFps(0)==Local.ReferenceFps && live.TargetFps(double.NaN)==Local.ReferenceFps &&
                live.TargetFps(59.94)==60 && live.TargetFps(119.88)==120 && live.TargetFps(165)==165 &&
                live.TargetFps(rate.Max+20)==rate.Max+20,"detected and absent refresh");
            int last=rate.Min;
            foreach (int next in rate.AllowedValues!)
            {
                Check(rate.Accepts(next) && (next==rate.Min || next>last &&
                    rate.Adjust(last,1)==next && rate.Adjust(next,-1)==last),"ordered pacing choices");
                last=next;
            }
            Check(rate.Adjust(rate.Min,-1)==rate.Min && rate.Adjust(rate.Max,1)==rate.Max &&
                !live.TrySet(rate.Key,1) && !live.TrySet(rate.Key,rate.Max+1),"pacing bounds");
            int changed=0,retunes=0;
            live.OutputChanged+=()=>changed++;
            live.PresentationChanged+=()=>retunes++;
            Check(live.TrySet(rate.Key,120) && live.TargetFps(59.94)==60 && live.TargetFps(144)==120 &&
                live.TargetFps(0)==120 && live[rate]==120 && live[quality]==1 && live[dynamic]==1,
                "preserve intent when a display changes");
            Check(live.TrySet(quality.Key,0) && live.TrySet(dynamic.Key,0) && live.TrySet(quality.Key,0) &&
                changed==3 && retunes==0 && live[rate]==120,"independent controls");
            var restore=new Local(empty,root);
            Check(restore[quality]==0 && restore[dynamic]==0 && restore[rate]==120,"output reload");
            string[] captureArgs={"-batchmode"};
            Check(Local.UseOrdinaryDefaults(captureArgs,"1") && !Local.UseOrdinaryDefaults(empty,"1") &&
                !Local.UseOrdinaryDefaults(captureArgs,null) && !Local.UseOrdinaryDefaults(captureArgs,"true") &&
                !Local.UseOrdinaryDefaults(captureArgs,"0"),"batch-only ordinary defaults");
            var capture=new Local(captureArgs,root);
            Check(capture[Local.Workload]==(capture.OrdinarySession ? Local.Workload.Default : 0) &&
                capture[rate]==(capture.OrdinarySession ? rate.Default : Local.ReferenceFps) &&
                capture[quality]==1 && capture[dynamic]==1,"isolated batch reference");
            Check(capture.TrySet(quality.Key,0) && capture.TrySet(rate.Key,30) &&
                new Local(empty,root).EffectiveRows()==live.EffectiveRows(),"no batch write to profile");
            var request=Path.Combine(root,"output.txt");
            File.WriteAllText(request,"pacing=30\nquality=0\ndynamicResolution=0\n");
            var session=new Local(new[]{"-batchmode","-ridge-local-settings",request},root);
            session.Reset();
            Check(!session.TrySet(rate.Key,0) && !session.TrySet(quality.Key,1) &&
                !session.TrySet(dynamic.Key,1) && session[rate]==30 && session[quality]==0 &&
                session[dynamic]==0 && new Local(empty,root).EffectiveRows()==live.EffectiveRows(),
                "locked output profile");
            live.Reset();
            live.Reset();
            Check(changed==4 && retunes==0 && new Local(empty,root).EffectiveRows()==new Local(empty).EffectiveRows(),
                "notify once on output reset");
        }

        private static void Layout()
        {
            var rows=new List<Rect>();
            foreach (var f in Local.Fields)
            {
                var row=DuelDesk.LocalRow(0,0,f);
                Check(row.x>=0 && row.xMax<=1344 && row.y>=119 && row.yMax<=633 && row.height>=22 &&
                    !rows.Exists(row.Overlaps),"visible device row "+f.Key);
                rows.Add(row);
            }
            foreach (var f in new[]{Local.Hdr,Local.Quality,Local.DynamicResolution})
            {
                var row=DuelDesk.LocalRow(0,0,f);
                var previous=row.x+433;
                for (int value=f.Min;value<=f.Max;value++)
                {
                    var box=DuelDesk.OutputOption(row,f,value);
                    Check(box.width>=56 && box.x>previous && box.xMax<=row.xMax &&
                        box.y>=row.y && box.yMax<=row.yMax,"visible option "+f.Key+value);
                    previous=box.xMax;
                }
            }
            var screen=DuelDesk.ScreenButton(0,0);
            var status=new Rect(684,527,660,96);
            Check(screen.x>=1132 && screen.xMax<=1344 && screen.yMax<=571 &&
                !rows.Exists(status.Overlaps),"display selector");
            Check(DuelDesk.RefreshCaption(0,0,0)=="Refresh unknown" &&
                DuelDesk.RefreshCaption(119.88,48,120).Contains("48–120 Hz"),"refresh evidence");
            var output=DuelDesk.OutputLine(0,0,false);
            var detail=DuelDesk.OutputLine(0,0,true);
            foreach (var box in new[]{output,detail})
                Check(box.x>=282 && box.xMax<=1112 && box.y>=0 && box.yMax<=54 &&
                    box.width>=720 && box.height>=22 && !output.Overlaps(detail),"output status space");
            var entry=DuelDesk.ControlsDeviceButton(0,0);
            Check(entry.x>630 && entry.xMax<876 && entry.y>640 && entry.yMax<=736,"Controls entry");
        }
    }
}
