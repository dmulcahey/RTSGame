#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Crossing
{
    // Names are stable preference IDs. Button activation, text editing and
    // recovery keys stay available even with an unreadable preference file.
    internal enum RidgeKey
    {
        AttackMove, Aim, Pick, NextContact, Append, Exact, Focus, HQ, Idle, Army, Scouts,
        Orders, Operations, Campus, Tactics, Crossings, Roster, Utilities, Clean,
        Plan, Save, Admin, Sound, Window, North, West, South, East, Rise, Lower,
        Left, Right, ZoomIn, ZoomOut, Lead, Overview, Upstream, Downstream,
        Coordinates, ResetAngle, Align, Traffic, Guns, Sight, Previous, Next,
        FullMap, WestView, EastView, WestBase, EastBase, Play, Back, Step,
        History, Urgent, NextIncident, Acknowledge, ReturnView, Confirm, Cancel, Controls, Browse, Unpin, PreviousSite, NextSite, All, Group, MenuNext, LibraryUp, LibraryDown
    }

    [Flags] internal enum RidgeFocus
    {
        Game=1, Plan=2, Placement=4, Watch=8, Menu=16, Admin=32, Library=64, Text=128, Controls=256,
        Field=Game|Plan|Placement, Camera=Field|Watch|Admin, Global=Camera|Menu|Library
    }

    internal sealed class RidgeBindings
    {
        internal readonly struct Binding
        {
            internal readonly RidgeKey Id;
            internal readonly string Label;
            internal readonly KeyCode Default;
            internal readonly RidgeFocus Scope;
            internal Binding(RidgeKey id,string label,KeyCode key,RidgeFocus scope=RidgeFocus.Field)
            { Id=id; Label=label; Default=key; Scope=scope; }
        }

        // A single map drives dispatch, the conflict test, the help page and
        // the file format. Watch can share game shortcuts but not camera keys.
        internal static readonly Binding[] Map={
            new(RidgeKey.AttackMove,"Attack-move",KeyCode.X),
            new(RidgeKey.Aim,"Keyboard pointer",KeyCode.C),
            new(RidgeKey.Pick,"Select at pointer",KeyCode.Y),
            new(RidgeKey.NextContact,"Next visible contact",KeyCode.Semicolon),
            new(RidgeKey.Append,"Toggle queue / add",KeyCode.F9),
            new(RidgeKey.Exact,"Arm exact move",KeyCode.F10),
            new(RidgeKey.Focus,"Follow selection",KeyCode.Space),
            new(RidgeKey.HQ,"Headquarters",KeyCode.B),
            new(RidgeKey.Idle,"Idle worker",KeyCode.I),
            new(RidgeKey.Army,"Army",KeyCode.F),
            new(RidgeKey.Scouts,"Scouts",KeyCode.G),
            new(RidgeKey.Orders,"Orders",KeyCode.O),
            new(RidgeKey.Operations,"Operations",KeyCode.L),
            new(RidgeKey.Campus,"Campus",KeyCode.V),
            new(RidgeKey.Tactics,"Tactics",KeyCode.T),
            new(RidgeKey.Crossings,"Crossings",KeyCode.K),
            new(RidgeKey.Roster,"Roster",KeyCode.J),
            new(RidgeKey.Utilities,"Utilities",KeyCode.U),
            new(RidgeKey.Clean,"Clean / tactical view",KeyCode.H),
            new(RidgeKey.Plan,"Pause / send plan",KeyCode.P),
            new(RidgeKey.Save,"Save match",KeyCode.F5),
            new(RidgeKey.Admin,"Rules",KeyCode.F2,RidgeFocus.Menu|RidgeFocus.Field|RidgeFocus.Admin),
            new(RidgeKey.Sound,"Sound",KeyCode.M,RidgeFocus.Global),
            new(RidgeKey.Window,"Window",KeyCode.F11,RidgeFocus.Global),
            new(RidgeKey.North,"Pan up",KeyCode.W,RidgeFocus.Camera),
            new(RidgeKey.West,"Pan left",KeyCode.A,RidgeFocus.Camera),
            new(RidgeKey.South,"Pan down",KeyCode.S,RidgeFocus.Camera),
            new(RidgeKey.East,"Pan right",KeyCode.D,RidgeFocus.Camera),
            new(RidgeKey.Rise,"Tilt up",KeyCode.UpArrow,RidgeFocus.Camera),
            new(RidgeKey.Lower,"Tilt down",KeyCode.DownArrow,RidgeFocus.Camera),
            new(RidgeKey.Left,"Orbit left",KeyCode.Q,RidgeFocus.Camera),
            new(RidgeKey.Right,"Orbit right",KeyCode.E,RidgeFocus.Camera),
            new(RidgeKey.ZoomIn,"Zoom in",KeyCode.Equals,RidgeFocus.Camera),
            new(RidgeKey.ZoomOut,"Zoom out",KeyCode.Minus,RidgeFocus.Camera),
            new(RidgeKey.Lead,"Next lead",KeyCode.Tab,RidgeFocus.Camera),
            new(RidgeKey.Overview,"Overview",KeyCode.Home,RidgeFocus.Camera),
            new(RidgeKey.Upstream,"West view",KeyCode.LeftBracket,RidgeFocus.Camera),
            new(RidgeKey.Downstream,"East view",KeyCode.RightBracket,RidgeFocus.Camera),
            new(RidgeKey.Coordinates,"Enter coordinates",KeyCode.N,RidgeFocus.Placement),
            new(RidgeKey.ResetAngle,"Reset heading",KeyCode.R,RidgeFocus.Placement),
            new(RidgeKey.Align,"Align heading",KeyCode.Z,RidgeFocus.Placement),
            new(RidgeKey.Traffic,"Traffic guides",KeyCode.F6,RidgeFocus.Placement),
            new(RidgeKey.Guns,"Weapon guides",KeyCode.F7,RidgeFocus.Placement),
            new(RidgeKey.Sight,"Sight guides",KeyCode.F8,RidgeFocus.Placement),
            new(RidgeKey.Previous,"Turn / previous row",KeyCode.Comma),
            new(RidgeKey.Next,"Turn / next row",KeyCode.Period),
            new(RidgeKey.FullMap,"Watch all",KeyCode.Alpha1,RidgeFocus.Watch),
            new(RidgeKey.WestView,"Player 1 report",KeyCode.Alpha2,RidgeFocus.Watch),
            new(RidgeKey.EastView,"Player 2 report",KeyCode.Alpha3,RidgeFocus.Watch),
            new(RidgeKey.WestBase,"Player 1 base",KeyCode.Alpha4,RidgeFocus.Watch),
            new(RidgeKey.EastBase,"Player 2 base",KeyCode.Alpha5,RidgeFocus.Watch),
            new(RidgeKey.Play,"Play / pause",KeyCode.Space,RidgeFocus.Watch),
            new(RidgeKey.Back,"Previous tick",KeyCode.Comma,RidgeFocus.Watch),
            new(RidgeKey.Step,"Next tick",KeyCode.Period,RidgeFocus.Watch),
            new(RidgeKey.History,"Recent orders",KeyCode.F3),
            new(RidgeKey.Urgent,"Most urgent incident",KeyCode.PageUp),
            new(RidgeKey.NextIncident,"Next incident",KeyCode.PageDown),
            new(RidgeKey.Acknowledge,"Acknowledge warning",KeyCode.Slash),
            new(RidgeKey.ReturnView,"Return to previous view",KeyCode.F12),
            new(RidgeKey.Confirm,"Confirm",KeyCode.Return,RidgeFocus.Global|RidgeFocus.Text|RidgeFocus.Controls),
            new(RidgeKey.Cancel,"Cancel",KeyCode.Escape,RidgeFocus.Global|RidgeFocus.Text|RidgeFocus.Controls),
            new(RidgeKey.Controls,"Controls",KeyCode.F1,RidgeFocus.Global|RidgeFocus.Controls),
            new(RidgeKey.Browse,"Browse HUD",KeyCode.F4,RidgeFocus.Global|RidgeFocus.Controls),
            new(RidgeKey.Unpin,"Clear position",KeyCode.Backspace,RidgeFocus.Placement),
            new(RidgeKey.PreviousSite,"Previous site",KeyCode.LeftArrow,RidgeFocus.Placement),
            new(RidgeKey.NextSite,"Next site",KeyCode.RightArrow,RidgeFocus.Placement),
            new(RidgeKey.All,"Select all (Ctrl/Cmd)",KeyCode.A),
            new(RidgeKey.Group,"Groups",KeyCode.Alpha1),
            new(RidgeKey.MenuNext,"Browse menu",KeyCode.Tab,RidgeFocus.Menu|RidgeFocus.Library|RidgeFocus.Controls),
            new(RidgeKey.LibraryUp,"Previous recording",KeyCode.UpArrow,RidgeFocus.Library),
            new(RidgeKey.LibraryDown,"Next recording",KeyCode.DownArrow,RidgeFocus.Library)
        };

        internal const int Editable=(int)RidgeKey.Confirm;
        private readonly KeyCode[] assigned=new KeyCode[Map.Length];
        internal RidgeFocus Context=RidgeFocus.Game;
        internal int TextSize=100, Motion=100;
        internal bool TapAttack, KeyHints, QuietAttacks;
        internal string Status="";
        private string? path;
        internal RidgeBindings()=>Reset();
        internal void Reset()
        {
            foreach(var b in Map) assigned[(int)b.Id]=b.Default;
            TextSize=Motion=100;
            TapAttack=KeyHints=QuietAttacks=false;
        }
        internal static bool Modifier=>Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl) ||
            Input.GetKey(KeyCode.LeftCommand) || Input.GetKey(KeyCode.RightCommand);
        internal static bool Alt=>Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
        internal static bool Shift=>Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
        internal KeyCode Key(RidgeKey id)=>assigned[(int)id];
        internal bool Available(RidgeKey id)=>(Map[(int)id].Scope&Context)!=0;
        internal bool Down(RidgeKey id)=>Available(id) &&
            ((Context&RidgeFocus.Field)==0 || id==RidgeKey.All || !Modifier) && (Input.GetKeyDown(Key(id)) ||
            id==RidgeKey.Confirm && Input.GetKeyDown(KeyCode.KeypadEnter));
        internal bool Held(RidgeKey id)=>Available(id) && (Input.GetKey(Key(id)) || Input.GetKeyDown(Key(id)));
        internal int Axis(RidgeKey positive,RidgeKey negative)=>(Held(positive)?1:0)-(Held(negative)?1:0);
        internal string Name(RidgeKey id)=>Name(Key(id));
        internal static string Name(KeyCode k)=>k switch
        {
            >=KeyCode.Alpha0 and <=KeyCode.Alpha9=>((int)k-(int)KeyCode.Alpha0).ToString(),
            KeyCode.Comma=>",", KeyCode.Period=>".", KeyCode.Semicolon=>";", KeyCode.Slash=>"/",
            KeyCode.Minus=>"-", KeyCode.Equals=>"=", KeyCode.LeftBracket=>"[", KeyCode.RightBracket=>"]",
            KeyCode.UpArrow=>"↑",KeyCode.DownArrow=>"↓",KeyCode.LeftArrow=>"←",KeyCode.RightArrow=>"→",
            KeyCode.PageUp=>"PgUp", KeyCode.PageDown=>"PgDn", KeyCode.Return=>"Enter", KeyCode.Escape=>"Esc", _=>k.ToString()
        };
        internal static bool Bindable(KeyCode k)=>k is >=KeyCode.A and <=KeyCode.Z or
            >=KeyCode.Alpha0 and <=KeyCode.Alpha9 or >=KeyCode.F1 and <=KeyCode.F12 or
            KeyCode.Comma or KeyCode.Period or KeyCode.Slash or KeyCode.Semicolon or
            KeyCode.LeftBracket or KeyCode.RightBracket or KeyCode.Equals or KeyCode.Minus or
            KeyCode.UpArrow or KeyCode.DownArrow or KeyCode.LeftArrow or KeyCode.RightArrow or
            KeyCode.Tab or KeyCode.Space or KeyCode.Home or KeyCode.End or KeyCode.PageUp or KeyCode.PageDown;

        internal bool Assign(RidgeKey id,KeyCode key)
        {
            if((uint)id>=Editable || !Bindable(key))
            { Status="Reserved key. Try a letter, punctuation or function key."; return false; }
            var scope=Map[(int)id].Scope;
            if((scope&RidgeFocus.Field)!=0 && key>=KeyCode.Alpha1 && key<=KeyCode.Alpha9)
            { Status="Conflict with groups 1–9 in play."; return false; }
            foreach(var b in Map)
                if(b.Id!=id && b.Id!=RidgeKey.All && b.Id!=RidgeKey.Group &&
                    (b.Scope&scope)!=0 && Key(b.Id)==key)
                { Status=$"Conflict with {b.Label} ({Name(key)}). Choose another key."; return false; }
            assigned[(int)id]=key;
            Status=$"{Map[(int)id].Label}  ·  {Name(key)}";
            return true;
        }

        // Store only overrides. Validate the entire map together, so a swap
        // made via a spare key survives a restart regardless of binding order.
        internal void Load(string profile)
        {
            Reset();
            Status="";
            path=Path.Combine(profile,"RidgeControls.v1");
            if(!File.Exists(path)) return;
            try
            {
                if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0 || new FileInfo(path).Length>8192)
                    throw new InvalidDataException();
                string[] lines=File.ReadAllLines(path);
                if(lines.Length<3 || !int.TryParse(lines[0],out TextSize) || TextSize is not (100 or 115 or 130 or 150)
                    || !int.TryParse(lines[1],out Motion) || Motion is not (25 or 50 or 75 or 100 or 125 or 150)
                    || !bool.TryParse(lines[2],out TapAttack)) throw new InvalidDataException();
                bool seenHints=false,seenQuiet=false;
            var seen=new HashSet<RidgeKey>();
                for(int i=3;i<lines.Length;i++)
                {
                    string[] row=lines[i].Split('=');
                    if(row.Length==2 && row[0]==nameof(KeyHints))
                    {
                        if(seenHints || !bool.TryParse(row[1],out KeyHints)) throw new InvalidDataException();
                        seenHints=true;
                        continue;
                    }
                    if(row.Length==2 && row[0]==nameof(QuietAttacks))
                    {
                        if(seenQuiet || !bool.TryParse(row[1],out QuietAttacks)) throw new InvalidDataException();
                        seenQuiet=true;
                        continue;
                    }
                if(row.Length!=2 || !Enum.TryParse<RidgeKey>(row[0],out var id) || (uint)id>=Editable ||
                        id.ToString()!=row[0] || !seen.Add(id) || !Enum.TryParse<KeyCode>(row[1],out var key) || key.ToString()!=row[1]) throw new InvalidDataException();
                    assigned[(int)id]=key;
                }
                // A saved explicit shortcut takes priority over a newly
                // offered incident default. Never erase an unrelated binding.
                for(int row=(int)RidgeKey.Urgent;row<=(int)RidgeKey.ReturnView;row++)
                {
                    var id=(RidgeKey)row;
                    if(seen.Contains(id) || Assign(id,Key(id))) continue;
                    bool placed=false;
                    foreach(KeyCode spare in Enum.GetValues(typeof(KeyCode)))
                        if(Bindable(spare) && Assign(id,spare)) { placed=true; break; }
                    if(!placed) throw new InvalidDataException();
                }
                foreach(var id in seen) if(!Assign(id,Key(id))) throw new InvalidDataException();
                Status="";
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException)
            { Reset(); Status="Saved controls unreadable. Using defaults."; }
        }

        internal void Save()
        {
            if(path==null) return;
            string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using(var output=new StreamWriter(new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)))
                {
                    output.WriteLine(TextSize);
                    output.WriteLine(Motion);
                    output.WriteLine(TapAttack);
                    if(KeyHints) output.WriteLine(nameof(KeyHints)+"="+KeyHints);
                    if(QuietAttacks) output.WriteLine(nameof(QuietAttacks)+"="+QuietAttacks);
                    foreach(var b in Map)
                        if(Key(b.Id)!=b.Default) output.WriteLine(b.Id+"="+Key(b.Id));
                }
                if(!File.Exists(path)) File.Move(temp,path);
                else if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0) throw new IOException();
                else File.Replace(temp,path,null);
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException)
            { Status="Could not save controls. Changes apply to this session."; }
            finally
            {
                try { if(File.Exists(temp)) File.Delete(temp); }
                catch(Exception e) when(e is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
