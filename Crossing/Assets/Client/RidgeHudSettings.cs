#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
using static Crossing.FieldHud;

namespace Crossing
{
    internal enum HudProfile { Immersive, Balanced, Command, HighContrast, Cinematic, Custom }
    internal enum HudDensity { Compact, Balanced, Detailed }
    internal enum HudAnchor { LowerRight, UpperRight, UpperLeft }
    internal enum HudSurface { Resources, Navigation, Command, Map, Help, Focus, Warning }

    // Per desk, applied immediately. Only the selected preset and the independent
    // Custom values live in this file. Type size stays in the controls profile.
    internal sealed class RidgeHudSettings
    {
        internal const string FileName="RidgeHud.v1";
        private static readonly HudProfile[] presets=(HudProfile[])Enum.GetValues(typeof(HudProfile));
        private sealed class Option
        {
            internal readonly string Key,Label;
            private readonly int[] allowed;
            private readonly int balanced,immersive,command,contrast;
            internal int Custom,Value;
            internal bool Toggle { get; }
            internal int Next=>allowed[(Array.IndexOf(allowed,Value)+1)%allowed.Length];

            internal Option(string key,string label,int[] choices,int initial,int? minimal=null,int? detailed=null,int? strong=null)
            {
                Key=key; Label=label; allowed=choices;
                Custom=Value=balanced=initial;
                immersive=minimal??initial; command=detailed??initial; contrast=strong??initial;
                if (!Accepts(initial) || !Accepts(immersive) || !Accepts(command) || !Accepts(contrast))
                    throw new ArgumentException(key);
            }
            internal Option(string key,string label,bool minimal=false,bool detailed=false,bool strong=false)
                : this(key,label,new[]{0,1},0,minimal?1:0,detailed?1:0,strong?1:0) { Toggle=true; }
            internal bool Accepts(int value)=>Array.IndexOf(allowed,value)>=0;
            internal void Reset()=>Custom=Value=balanced;
            internal void Apply(HudProfile profile)=>Value=profile switch
            {
                HudProfile.Balanced=>balanced, HudProfile.Immersive=>immersive,
                HudProfile.Command=>command, HudProfile.HighContrast=>contrast,
                HudProfile.Custom=>Custom, _=>throw new ArgumentOutOfRangeException(nameof(profile))
            };
        }

        private readonly Option scale=new(nameof(ScalePercent),"HUD scale",new[]{85,90,100},90,minimal:85,detailed:100,strong:100);
        private readonly Option mapSize=new(nameof(MapPercent),"Map size",new[]{80,90,100},90,minimal:80,detailed:100,strong:100);
        private readonly Option density=new(nameof(Density),"Detail",
            new[]{(int)HudDensity.Compact,(int)HudDensity.Balanced,(int)HudDensity.Detailed},
            (int)HudDensity.Balanced,minimal:(int)HudDensity.Compact,detailed:(int)HudDensity.Detailed);
        private readonly Option anchor=new(nameof(MapAnchor),"Corner",
            new[]{(int)HudAnchor.LowerRight,(int)HudAnchor.UpperRight,(int)HudAnchor.UpperLeft},(int)HudAnchor.LowerRight);
        private readonly Option backing=new("OpacityPercent","Background",new[]{55,60,65,70},65,minimal:55,detailed:70);
        private readonly Option mapBacking=new("MapOpacityPercent","Map opacity",new[]{80,85,90,95},90,minimal:80,detailed:95);
        private readonly Option fade=new(nameof(AutoFade),"Fade optional hints",minimal:true);
        private readonly Option pin=new(nameof(Pinned),"Pin information",detailed:true);
        private readonly Option raised=new(nameof(RaisePanels),"Raise panels");
        private readonly Option swap=new(nameof(LeftHanded),"Swap lower sides");
        private readonly Option contrast=new(nameof(HighContrast),"High contrast",strong:true);
        private readonly Option reduced=new(nameof(ReducedEffects),"Reduce motion");
        private readonly Option[] rows;
        private string? path,typeNote;
        private int revision;
        internal string Status { get; private set; }="Changes apply to this session only.";
        internal HudProfile Profile { get; private set; }=HudProfile.Balanced;
        internal int ScalePercent=>scale.Value;
        internal int MapPercent=>mapSize.Value;
        internal HudDensity Density=>(HudDensity)density.Value;
        internal HudAnchor MapAnchor=>(HudAnchor)anchor.Value;
        internal bool AutoFade=>fade.Value!=0;
        internal bool Pinned=>pin.Value!=0;
        internal bool RaisePanels=>raised.Value!=0;
        internal bool LeftHanded=>MapAnchor==HudAnchor.LowerRight && swap.Value!=0;
        internal bool HighContrast=>contrast.Value!=0;
        internal bool ReducedEffects=>reduced.Value!=0;

        internal RidgeHudSettings()
        {
            rows=new[]{scale,mapSize,contrast, density,anchor,reduced, backing,mapBacking,fade, raised,swap,pin};
        }

        // Percent of the dark backing only. Keep warnings and focus distinct
        // even at minimum opacity. The map has its own control.
        internal float Opacity(HudSurface surface)
        {
            if(HighContrast) return 1f;
            int value=surface switch
            {
                HudSurface.Resources=>backing.Value, HudSurface.Navigation=>backing.Value-15,
                HudSurface.Command=>backing.Value+5, HudSurface.Help=>backing.Value-5,
                HudSurface.Map=>mapBacking.Value, HudSurface.Focus=>90, HudSurface.Warning=>95,
                _=>throw new ArgumentOutOfRangeException(nameof(surface))
            };
            return value/100f;
        }

        private void Apply(HudProfile profile)
        {
            foreach(var row in rows) row.Apply(profile);
            Profile=profile;
            revision++;
        }

        private void Change(Option option)
        {
            foreach(var row in rows) row.Custom=row.Value;
            option.Custom=option.Next;
            Apply(HudProfile.Custom);
            Save();
        }

        internal void Load(string profile)
        {
            foreach(var row in rows) row.Reset();
            Profile=HudProfile.Balanced;
            revision++;
            path=Path.Combine(profile,FileName);
            typeNote=null;
            Status="Changes save on this device.";
            if(!File.Exists(path)) return;
            try
            {
                // Fixed v1 rows let us reject missing, duplicate or unknown
                // settings as a unit, including a hidden invalid Custom preset.
                const int maxBytes=8192;
                if((File.GetAttributes(path)&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0 ||
                    new FileInfo(path).Length is <=0 or >maxBytes) throw new InvalidDataException();
                string[] lines=File.ReadAllLines(path,Encoding.ASCII);
                if(lines.Length!=rows.Length+1 || !Enum.TryParse<HudProfile>(lines[0],out var selected) ||
                    selected==HudProfile.Cinematic || !Enum.IsDefined(typeof(HudProfile),selected) ||
                    selected.ToString()!=lines[0]) throw new InvalidDataException();
                var saved=new int[rows.Length];
                for(int i=0;i<rows.Length;i++)
                {
                    string line=lines[i+1],key=rows[i].Key+"=";
                    if(!line.StartsWith(key,StringComparison.Ordinal) ||
                        !int.TryParse(line.Substring(key.Length),NumberStyles.None,CultureInfo.InvariantCulture,out saved[i]) ||
                        !rows[i].Accepts(saved[i])) throw new InvalidDataException();
                }
                for(int i=0;i<rows.Length;i++) rows[i].Custom=saved[i];
                Apply(selected);
                Status="Loaded from this device.";
            }
            catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException)
            { Status="Saved HUD unreadable. Using Balanced."; }
        }

        private void Save()
        {
            if(path==null) { Status="Changes apply to this session only."; return; }
            string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using(var output=new StreamWriter(new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None),Encoding.ASCII))
                {
                    output.WriteLine(Profile);
                    foreach(var row in rows) output.WriteLine(row.Key+"="+row.Custom.ToString(CultureInfo.InvariantCulture));
                }
                if(!File.Exists(path)) File.Move(temp,path);
                else if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0) throw new IOException();
                else File.Replace(temp,path,null);
                Status="HUD saved on this device.";
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException)
            { Status="Could not save HUD. Changes apply to this session."; }
            finally
            {
                try { if(File.Exists(temp)) File.Delete(temp); }
                catch(Exception e) when(e is IOException or UnauthorizedAccessException) { }
            }
        }

        private static string Title(HudProfile profile)=>profile==HudProfile.HighContrast ? "High contrast" : profile.ToString();
        private string Caption(Option row)
        {
            if(row==anchor) return MapAnchor switch
            {
                HudAnchor.UpperRight=>"Upper right", HudAnchor.UpperLeft=>"Upper left",
                _=>LeftHanded ? "Lower left" : "Lower right"
            };
            if(row==density) return Density.ToString();
            if(row==swap && MapAnchor!=HudAnchor.LowerRight) return "Lower map only";
            if(HighContrast && (row==backing || row==mapBacking)) return "100%";
            if(row.Toggle) return row.Value!=0 ? "On" : "Off";
            return row.Value+"%";
        }

        private void CycleTypeSize(RidgeBindings keys)
        {
            keys.TextSize=keys.TextSize switch {100=>115,115=>130,130=>150,_=>100};
            keys.Status="";
            keys.Save();
            typeNote=keys.Status.Length>0 ? keys.Status : null;
        }

        internal void Draw(FieldHud ui,RidgeBindings keys,bool canEnterCinematic,Action enterCinematic,Action back)
        {
            const float width=1100,height=736,pad=24,gap=10,inner=width-2*pad,column=(inner-2*gap)/3;
            float x=(ui.W-width)*.5f,y=(ui.H-height)*.5f;
            ui.Card(new Rect(x,y,width,height));
            x+=pad;
            Rect Cell(int slot,int top,int count,int tall=52)
            {
                float span=(inner+gap)/count;
                return new Rect(x+slot*span,y+top,span-gap,tall);
            }
            ui.Text(Cell(0,12,2),"Controls    /    Battlefield HUD",24,White,true);
            ui.Text(Cell(1,12,2),"Active    ·    "+Title(Profile),19,Mint,true,TextAnchor.MiddleRight);
            ui.Text(Cell(0,64,1,34),"Applies now. Editing a preset replaces Custom. Text size stays separate.",18,White);
            foreach(var profile in presets)
            {
                bool clean=profile==HudProfile.Cinematic;
                ui.Button(Cell((int)profile,111,presets.Length),Title(profile),()=>
                {
                    if(clean) { enterCinematic(); return; }
                    Apply(profile);
                    Save();
                },enabled:!clean || canEnterCinematic,active:Profile==profile,binding:new HudTarget((int)profile,revision:revision));
            }
            ui.Text(Cell(0,173,1,38),canEnterCinematic ? "Cinematic hides the HUD until you return. Esc restores your current preset." :
                "Cinematic is available during play. Your current preset stays active.",16,Quiet);
            ui.Text(Cell(0,220,3,38),"Panels",19,Mint,true);
            ui.Text(Cell(1,220,3,38),"Minimap",19,Mint,true);
            ui.Text(Cell(2,220,3,38),"Readability",19,Mint,true);
            for(int i=0;i<rows.Length;i++)
            {
                var row=rows[i];
                bool enabled=row==swap ? MapAnchor==HudAnchor.LowerRight :
                    !HighContrast || row!=backing && row!=mapBacking;
                ui.Button(Cell(i%3,264+(i/3)*64,3),row.Label+"    "+Caption(row),()=>Change(row),
                    enabled:enabled,active:enabled && row.Toggle && row.Value!=0,size:17,
                    binding:new HudTarget(i,row.Value,revision:revision));
            }
            ui.Text(Cell(0,517,1,36),HighContrast ? "High contrast keeps panel and map backgrounds opaque. Turn it off to edit opacity." :
                "Background sets the resource strip. Commands use a darker backing. Warnings stay prominent.",17,White);
            ui.Button(Cell(0,571,3),$"Text size    {keys.TextSize}%   ›",()=>CycleTypeSize(keys),
                size:17,binding:new HudTarget(keys.TextSize));
            ui.Text(new Rect(x+column+gap,y+571,inner-column-gap,52),typeNote??"F4 or Tab to browse    ·    Enter to choose    ·    Esc to return",17,Quiet);
            ui.Text(new Rect(x,y+650,inner-column-gap,60),Status,17,White,true);
            ui.Button(Cell(2,654,3),"‹    Controls    /    Esc",back,primary:true);
        }
    }

    internal sealed partial class DuelDesk
    {
        private readonly RidgeHudSettings hudSettings=new();
        private void DrawDisplay()=>hudSettings.Draw(ui,keys,CanEnterCinematic,EnterCinematic,CloseDisplay);
    }
}
