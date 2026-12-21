#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Crossing
{
    // One instance per desk. Launch overrides never enter the saved layer,
    // match rules, reports or recording. Checks uses this same file directly.
    internal sealed class RidgeLocalSettings
    {
        // Local output preference. Auto follows the presenting display.
        // A temporary SDR fallback never rewrites the saved intent.
        internal enum HdrPreference { Auto=0, On=1, Off=2 }

        internal sealed class Field
        {
            internal readonly string Key, Label;
            internal readonly int Min, Max, Default, Step, Index;
            private readonly string suffix;

            internal Field(int index,string key,string label,int initial,int min,int max,int step,string unit)
            {
                Key=key; Label=label; Default=initial; Min=min; Max=max; Step=step; suffix=unit;
                Index=index;
                if (!Accepts(initial) || step<1) throw new ArgumentException(key);
            }

            internal bool Order => this==Pitch || this==regional || this==rings || this==Preview;
            internal bool Link => this==ReferenceDepth || this==PatchPercent;
            internal bool Output => this==Pacing || this==Quality || this==DynamicResolution;
            internal bool ControlsWorkload => !Output && !Order && !Link && this!=EffectsDetail && this!=Hdr &&
                this!=Hitch && this!=History && this!=Recovery;
            // Step is the +/- control's stride. Exact input uses integer units.
            internal bool Accepts(int value) => value>=Min && value<=Max &&
                (this!=Pacing || Array.BinarySearch(rates,value)>=0);
            internal IReadOnlyList<string>? Choices => this==Workload ? modes : this==EffectsDetail ? details :
                this==Hdr ? hdrNames : this==Quality ? qualities : this==DynamicResolution ? scaling : null;
            internal IReadOnlyList<int>? AllowedValues => this==Pacing ? rates : null;
            internal int Adjust(int value,int steps) => this==Pacing ?
                rates[Math.Clamp(Array.BinarySearch(rates,value)+steps,0,rates.Length-1)] :
                Math.Clamp(value+steps*Step,Min,Max);
            internal string Format(int value) => this==Pacing && value==0 ? "Auto" :
                Choices?[value-Min] ?? value.ToString(CultureInfo.InvariantCulture)+suffix;
            internal string Hint()
            {
                if (this==Pacing) return "0 Auto   "+string.Join(" ",new ArraySegment<int>(rates,1,rates.Length-1));
                if (Choices==null) return $"Enter a whole number from {Min} to {Max}";
                var text=new StringBuilder();
                for (int i=Min;i<=Max;i++) text.Append(i).Append(' ').Append(Format(i)).Append("   ");
                return text.ToString();
            }
        }

        private static readonly List<Field> catalogue=new();
        private static readonly Dictionary<string,Field> byKey=new(StringComparer.Ordinal);
        private static readonly string[] modes={ "fixed", "adaptive", "memory", "both" };
        private static readonly string[] details={ "Off", "Reduced", "Full" };
        private static readonly string[] hdrNames=Enum.GetNames(typeof(HdrPreference));
        private static readonly string[] qualities={ "Performance", "High" };
        private static readonly string[] scaling={ "Off", "Auto" };
        // Explicit pacing choices use whole frames per second. Auto follows
        // the presenting display, including refresh rates outside this list.
        internal const int ReferenceFps=60;
        private static readonly int[] rates={ 0,30,40,45,48,50,ReferenceFps,72,75,90,100,120,144,165,180,200,240,360,480 };

        private static Field Define(string key,string label,int initial,int min,int max,int step=1,string unit="")
        {
            var field=new Field(catalogue.Count,key,label,initial,min,max,step,unit);
            byKey.Add(key,field);
            catalogue.Add(field);
            return field;
        }

        internal static readonly Field Hdr=Define("hdr","HDR output",(int)HdrPreference.Auto,0,hdrNames.Length-1);
        internal static readonly Field Pacing=Define("pacing","Frame pacing",0,0,rates[rates.Length-1],1," fps");
        internal static readonly Field Quality=Define("quality","Visual quality",1,0,qualities.Length-1);
        internal static readonly Field DynamicResolution=Define("dynamicResolution","Dynamic resolution",1,0,scaling.Length-1);
        internal static readonly Field Workload=Define("workload","Workload",3,0,modes.Length-1);
        internal static readonly Field EffectsDetail=Define("effectsDetail","Effects detail",2,0,details.Length-1);
        internal static readonly Field QualityFloor=Define("qualityFloor","Minimum quality",75,50,100,1,"%");
        internal static readonly Field QualityStep=Define("qualityStepPermille","Reduction per level",125,1,250,5,"‰");
        internal static readonly Field Reduce=Define("reduceMs","Reduce after",500,250,2000,50," ms");
        internal static readonly Field Restore=Define("restoreMs","Restore after",3000,2001,15000,250," ms");
        internal static readonly Field SampleCap=Define("sampleCapMs","Maximum sample",125,10,250,5," ms");
        internal static readonly Field OverBudget=Define("overBudget","Over frame budget",108,101,200,1,"%");
        internal static readonly Field UnderBudget=Define("underBudget","Under frame budget",85,1,99,1,"%");
        internal static readonly Field CpuSteps=Define("cpuSteps","CPU levels",2,1,4);
        internal static readonly Field GpuSteps=Define("gpuSteps","GPU levels",3,1,4);
        internal static readonly Field FoliageGrace=Define("foliageGrace","Foliage levels spared",1,0,3);
        internal static readonly Field MirrorGrace=Define("mirrorGrace","Reflection levels spared",1,0,3);
        internal static readonly Field ReferenceDepth=Define("referenceFrames","Report history",ReportPolicy.DefaultDepth,1,ReportPolicy.AnchorInterval,1," views");
        internal static readonly Field PatchPercent=Define("patchPercent","Maximum patch",ReportPolicy.DefaultPercent,0,ReportPolicy.FullPercent,5,"%");
        internal ReportPolicy Reports => new ReportPolicy(this[ReferenceDepth],this[PatchPercent]);
        internal static readonly Field ThermalSteps=Define("thermalSteps","Thermal levels",3,1,4);
        internal static readonly Field ThermalHigh=Define("thermalHigh","Heat threshold",2,2,3);
        internal static readonly Field ThermalLow=Define("thermalLow","Cool threshold",0,0,1);
        internal static readonly Field MemoryHigh=Define("memoryHigh","Reclaim at",90,80,100,1,"%");
        internal static readonly Field MemoryLow=Define("memoryLow","Release below",70,10,79,1,"%");
        internal static readonly Field MemoryHold=Define("memoryHoldMs","Hold memory warning",4000,250,15000,250," ms");
        internal static readonly Field TrimInterval=Define("trimMs","Reclaim interval",250,50,5000,50," ms");
        internal static readonly Field PressurePoll=Define("pressurePollMs","Sensor interval",250,50,2500,50," ms");
        internal static readonly Field Hitch=Define("hitchMs","Record stalls from",MatchIssue.HitchMs,1,10000,5," ms");
        internal static readonly Field History=Define("historyFrames","Before a stall",MatchIssue.HistoryFrames,1,MatchIssue.HistoryFrames,10," frames");
        internal static readonly Field Recovery=Define("recoveryFrames","After a stall",MatchIssue.RecoveryFrames,0,MatchIssue.RecoveryFrames,5," frames");

        internal static readonly Field Pitch=Define("defaultPitch","Minimum land spacing",RidgeFormation.DefaultPitch,500,12000,100," mm");
        private static readonly Field regional=Define("regionalMinimum","Use regions from",RidgeFormation.RegionalMinimum,2,256,1," units");
        private static readonly Field rings=Define("diamondRings","Search rings",RidgeFormation.DiamondRings,1,64);
        internal static readonly Field Preview=Define("previewMs","Order preview",3000,250,10000,50," ms");
        internal static readonly IReadOnlyList<Field> Fields=catalogue.AsReadOnly();

        private readonly int[] personal=new int[Fields.Count];
        private readonly int?[] launch=new int?[Fields.Count];
        // A clean Watch session uses ordinary defaults without becoming a
        // personal session. Keep the disk boundary independent of the preset.
        private static readonly string? defaultsRequest=Environment.GetEnvironmentVariable("CROSSING_WATCH_DEFAULTS");
        private static bool Batch(string[] args)=>Array.IndexOf(args,"-batchmode")>=0;
        internal static bool UseOrdinaryDefaults(string[] args,string? request)=>request=="1" && Batch(args);
        internal static bool OrdinaryDefaults { get; }=UseOrdinaryDefaults(Environment.GetCommandLineArgs(),defaultsRequest);
        internal bool OrdinarySession { get; }
        private readonly bool fixedReference;
        private readonly string? path;
        internal event Action? PresentationChanged;
        internal event Action? HdrChanged;
        internal event Action? OutputChanged;
        internal HdrPreference HdrMode => (HdrPreference)this[Hdr];
        internal string Status { get; private set; }="";
        internal int this[Field field] => launch[field.Index] ?? personal[field.Index];
        internal int this[string key] => this[byKey[key]];
        internal int DefaultPitch => this[Pitch];
        internal int RegionalMinimum => this[regional];
        internal int DiamondRings => this[rings];
        internal static bool TryField(string key,out Field field) => byKey.TryGetValue(key,out field!);
        internal bool IsLocked(string key) => launch[byKey[key].Index].HasValue;
        internal int Initial(Field field) => fixedReference && field==Workload ? 0 :
            fixedReference && field==Pacing ? ReferenceFps : field.Default;

        // A temporary display ceiling is never saved over the user's request.
        // Unknown refresh has a reference budget, not an inferred display mode.
        internal int TargetFps(double refreshHz)
        {
            int requested=this[Pacing];
            if (!double.IsFinite(refreshHz) || refreshHz<1 || refreshHz>int.MaxValue)
                return requested==0 ? ReferenceFps : requested;
            int ceiling=(int)Math.Round(refreshHz,MidpointRounding.AwayFromZero);
            return requested==0 ? ceiling : Math.Min(requested,ceiling);
        }

        internal RidgeLocalSettings(string[] args,string? profile=null)
        {
            bool batch=Batch(args);
            OrdinarySession=UseOrdinaryDefaults(args,defaultsRequest);
            fixedReference=batch && !OrdinarySession;
            foreach (var f in Fields) personal[f.Index]=Initial(f);

            const string option="-ridge-local-settings";
            bool importing=Array.IndexOf(args,option)>=0;
            if (importing)
            {
                string file=Argument(option);
                if (!Path.IsPathFullyQualified(file)) throw new InvalidDataException("Expected an absolute local settings path.");
                foreach (var pair in Read(file)) launch[pair.Key.Index]=pair.Value;
            }
            else if (!batch && profile!=null)
            {
                path=Path.Combine(profile,"RidgeLocal.v1");
                if (File.Exists(path))
                {
                    try { foreach (var pair in Read(path)) personal[pair.Key.Index]=pair.Value; }
                    catch (InvalidDataException) { Status="Saved settings unreadable. Using defaults."; }
                }
            }

            Override("-ridge-workload",Workload,0);
            Override("-ridge-quality-floor",QualityFloor,QualityFloor.Max);

            string Argument(string name)
            {
                int i=Array.IndexOf(args,name);
                return i>=0 && i+1<args.Length && i==Array.LastIndexOf(args,name) ? args[i+1] : "";
            }

            void Override(string name,Field field,int fallback)
            {
                if (Array.IndexOf(args,name)<0) return;
                string raw=Argument(name);
                int n=field==Workload ? Array.IndexOf(modes,raw) : int.TryParse(raw,out int number) ? number : -1;
                if (importing && (IsLocked(field.Key) || !field.Accepts(n)))
                    throw new InvalidDataException("Conflicting or invalid "+name+".");
                launch[field.Index]=field.Accepts(n) ? n : fallback;
            }
        }

        // Parse all rows before applying any. An invalid import aborts the
        // trial. A broken personal profile can still be reset from the desk.
        private static Dictionary<Field,int> Read(string file)
        {
            const int maximum=8192;
            try
            {
                if ((File.GetAttributes(file)&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0 ||
                    new FileInfo(file).Length is <=0 or >maximum) throw new InvalidDataException("Invalid local settings file.");
                byte[] bytes=File.ReadAllBytes(file);
                if (bytes.Length>maximum) throw new InvalidDataException("Local settings file too large.");
                string text=Encoding.ASCII.GetString(bytes).Replace("\r\n","\n");
                if (text.EndsWith("\n",StringComparison.Ordinal)) text=text.Substring(0,text.Length-1);
                var result=new Dictionary<Field,int>();
                foreach (var row in text.Split('\n'))
                {
                    int i=row.IndexOf('=');
                    if (i<=0 || !byKey.TryGetValue(row.Substring(0,i),out var f) ||
                        !int.TryParse(row.Substring(i+1),NumberStyles.None,CultureInfo.InvariantCulture,out int value) ||
                        row.IndexOf('\0')>=0 || !f.Accepts(value) || result.ContainsKey(f))
                        throw new InvalidDataException("Unknown, duplicate or invalid local setting.");
                    result.Add(f,value);
                }
                return result;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            { throw new InvalidDataException("Cannot read local settings.",e); }
        }

        internal bool TrySet(string key,int value)
        {
            if (key==null || !byKey.TryGetValue(key,out var f) || !f.Accepts(value) || IsLocked(key)) return false;
            if (personal[f.Index]==value) return true;
            personal[f.Index]=value;
            if (f.ControlsWorkload) PresentationChanged?.Invoke();
            if (f==Hdr) HdrChanged?.Invoke();
            if (f.Output) OutputChanged?.Invoke();
            Save();
            return true;
        }

        internal void Reset()
        {
            var previous=HdrMode;
            bool retune=false,output=false;
            foreach (var f in Fields)
                if (!IsLocked(f.Key) && personal[f.Index]!=Initial(f))
                {
                    personal[f.Index]=Initial(f);
                    retune|=f.ControlsWorkload;
                    output|=f.Output;
                }
            if (retune) PresentationChanged?.Invoke();
            if (previous!=HdrMode) HdrChanged?.Invoke();
            if (output) OutputChanged?.Invoke();
            Save();
        }

        internal string EffectiveRows() => Rows(true);
        private string Rows(bool effective)
        {
            var text=new StringBuilder();
            foreach (var f in Fields)
                text.Append(f.Key).Append('=').Append((effective ? this[f] : personal[f.Index])
                    .ToString(CultureInfo.InvariantCulture)).Append('\n');
            return text.ToString();
        }

        private void Save()
        {
            if (path==null) { Status="Session only."; return; }
            string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using (var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    byte[] bytes=Encoding.ASCII.GetBytes(Rows(false));
                    file.Write(bytes,0,bytes.Length);
                }
                if (!File.Exists(path)) File.Move(temp,path);
                else if ((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0) throw new IOException();
                else File.Replace(temp,path,null);
                Status="Saved on this device.";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { Status="Could not save. Changes apply to this session."; }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
