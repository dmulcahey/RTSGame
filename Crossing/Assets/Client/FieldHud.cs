#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Crossing
{
    // Rectangles are specified in design points. Text is rasterized at the actual
    // pixel size so a large desktop window does not upscale a small text atlas.
    internal sealed class FieldHud
    {
        public static readonly Color Mint = Rgb(0x79F1CF), Amber = Rgb(0xFFD085),
            Ink = Rgb(0x07191F), White = Rgb(0xF2F5EF), Quiet = Rgb(0xB0C7CA),
            Hair = Rgb(0x58777C, .7f), Blue = Rgb(0x18323B);
        // URP composites IMGUI in display nits before the output transfer.
        // Under HDR even a small leak of a bright reflection can wash out
        // paper-white text. Only the text backings need to be opaque.
        internal static Color PanelColor(bool hdr) => Rgb(0x0B1B22, hdr ? 1 : .95f);
        internal static Color SlateColor(bool hdr) => Rgb(0x0A1820, hdr ? 1 : .91f);
        public static Color Panel => PanelColor(RidgeDisplay.Active);
        public static Color Slate => SlateColor(RidgeDisplay.Active);
        private readonly Dictionary<int, GUIStyle> styles = new Dictionary<int, GUIStyle>();
        internal interface IOrders { void Issue(Directive order); }

        // The method identifies the control. These values identify its
        // changing subject and arguments, independent of its caption or slot.
        internal readonly struct HudTarget
        {
            private readonly int actor,choice,target,state,revision;
            private readonly long sighting;
            // Keep the existing recording identifier and the method behind
            // a guard when applicable, never its owner or captured callback.
            private readonly string? recording;
            private readonly System.Reflection.MethodInfo? handler;
            internal HudTarget(int actor,int choice=0,int target=0,int state=0,int revision=0,long sighting=0,
                string? recording=null,Action? guarded=null)
            {
                this.actor=actor; this.choice=choice; this.target=target;
                this.state=state; this.revision=revision; this.sighting=sighting;
                this.recording=recording; handler=guarded?.Method;
            }
            internal bool Same(in HudTarget other) => actor==other.actor && choice==other.choice &&
                target==other.target && state==other.state && revision==other.revision && sighting==other.sighting &&
                recording==other.recording && handler==other.handler;
        }

        // A captured callback can denote a different resident after a
        // repaint even when its method and rectangle are identical. Order
        // controls carry the exact value used by dispatch. Other closures
        // with unproved captures cannot replay across presentations.
        internal readonly struct HitKey
        {
            internal readonly Rect Box;
            internal readonly Directive? Order;
            private readonly System.Reflection.MethodInfo? method;
            private readonly HudTarget? binding;
            private readonly bool captured;
            internal HitKey(Rect box,Action? action,Directive? order=null,HudTarget? binding=null)
            {
                Box=box;
                Order=order;
                method=action?.Method;
                this.binding=binding;
                captured=!binding.HasValue && action?.Target is { } target && target is not DuelDesk;
            }

            internal bool Matches(in HitKey next,bool delayed)
            {
                if(Box!=next.Box || method!=next.method || Order.HasValue!=next.Order.HasValue ||
                    binding.HasValue!=next.binding.HasValue ||
                    binding.HasValue && !binding.Value.Same(next.binding.GetValueOrDefault()) ||
                    delayed && (captured || next.captured)) return false;
                if(!Order.HasValue) return true;
                var a=Order.Value;
                var b=next.Order.GetValueOrDefault();
                return a.Action==b.Action && a.Unit==b.Unit && a.X==b.X && a.Y==b.Y &&
                    a.Heading==b.Heading && a.Flags==b.Flags && a.X2==b.X2 && a.Y2==b.Y2;
            }
        }

        private readonly List<(HitKey key,Action? action,IOrders? receiver)> hits=new(100);
        private Font sans = null!, mono = null!, title = null!;
        private Vector2 pointer;
        internal int TextSize=100;
        private HitKey? focus;
        private ulong layout,focusedLayout;
        internal bool Browsing=>focus.HasValue;
        internal void Blur() => focus=null;

        // Reuse the exact painted hit list, including disabled controls and
        // opaque panels. A covered or replaced cell cannot receive Enter.
        private int Top(Vector2 at)
        {
            for(int i=hits.Count-1;i>=0;--i)
                if(hits[i].key.Box.Contains(at)) return i;
            return -1;
        }

        private int Focused()
        {
            if(focus==null) return -1;
            int i=Top(focus.Value.Box.center);
            return i>=0 && focus.Value.Matches(hits[i].key,delayed:focusedLayout!=layout) ? i : -1;
        }

        internal bool Traverse(int direction)
        {
            int pos=Focused(),n=hits.Count;
            if(pos<0 && direction<0) pos=0;
            for(int step=1;step<=n;step++)
            {
                int i=(pos+step*direction+n)%n;
                var (key,action,receiver)=hits[i];
                var box=key.Box;
                if(action==null && receiver==null || box.width<=0 || box.height<=0 || box.center.x<0 || box.center.y<0 ||
                    box.center.x>=W || box.center.y>=H || Top(box.center)!=i) continue;
                focus=key;
                focusedLayout=layout;
                return true;
            }
            Blur();
            return false;
        }

        internal bool Activate()
        {
            int i=Focused();
            Blur();
            return i>=0 && Hit(hits[i].key.Box.center*scale,true);
        }

        internal void DrawFocus()
        {
            int i=Focused();
            if(i<0) { Blur(); return; }
            Rect box=hits[i].key.Box;
            Edge(box,Ink,5);
            Edge(box,White,3);
            Fill(new Rect(box.x+4,box.center.y-5,7,10),White);
        }

        internal Font InspectorFont => sans;
        public bool Diagnose { get; set; }
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
        // Watch and Editor checks exercise the real controls, repaint
        // focus and handler ordering outside an IMGUI drawing context.
        internal bool LayoutOnly { get; set; }
        private float layoutHeight;
#endif
        // A layout-only camera can render to a larger surface than the
        // batch window. Its hit areas and projected marks share the exact
        // same surface as the pointer. A window keeps its live dimensions.
        internal float PixelScale
        {
            get
            {
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                if (LayoutOnly && scale>0) return scale;
#endif
                return LayoutScale(Screen.width,Screen.height);
            }
        }

        internal Vector2 HudPixel(Vector2 pixel)
        {
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            if (LayoutOnly && scale>0) return new Vector2(pixel.x,layoutHeight-pixel.y);
#endif
            return new Vector2(pixel.x,Screen.height-pixel.y);
        }

        private readonly List<Rect> pins = new List<Rect>(15);
        public void Reserve(Rect area) => pins.Add(area);
        public bool Place(ref Rect tag)
        {
            tag.x = Mathf.Clamp(tag.x, 5, W - tag.width - 5);
            for (int tries = 0; tries < 5; tries++)
            {
                bool clear = true;
                foreach (Rect pin in pins)
                {
                    if (!pin.Overlaps(tag)) continue;
                    tag.y = pin.y - tag.height - 3;
                    clear = false;
                }
                if (tag.y < 68) return false;
                if (clear)
                {
                    pins.Add(tag);
                    return true;
                }
            }
            return false;
        }
        private float scale;
        internal Vector2 PressPoint { get; private set; }
        public float W { get; private set; }
        public float H { get; private set; }
        internal static float LayoutScale(float width, float height) =>
            Mathf.Min(width / 1440f, height / 810f);
        private static Color Rgb(int rgb, float alpha = 1) =>
            new Color((rgb >> 16) / 255f, (rgb >> 8 & 255) / 255f, (rgb & 255) / 255f, alpha);

        public void Begin(Vector2 mouse)
        {
            if (!sans)
            {
                sans = Font.CreateDynamicFontFromOSFont(new[] { "Helvetica Neue", "Arial" }, 16);
                mono = Font.CreateDynamicFontFromOSFont(new[] { "Menlo", "Courier New" }, 14);
                title = Font.CreateDynamicFontFromOSFont(new[] { "Avenir Next", "Helvetica Neue", "Arial" }, 24);
            }
            BeginLayout(Screen.width,Screen.height,mouse);
        }

        internal void BeginLayout(float width,float height,Vector2 mouse)
        {
            layout++;
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            layoutHeight=height;
#endif
            scale = LayoutScale(width,height);
            W = width / scale;
            H = height / scale;
            pointer = mouse / scale;
            hits.Clear();
            pins.Clear();
        }

        // A retired field click must never press a newly painted control.
        // Match the focus rule without retaining actions or report closures.
        internal void SaveHits(List<HitKey> boxes)
        {
            foreach(var entry in hits) boxes.Add(entry.key);
        }

        internal bool SameHit(List<HitKey> boxes,Vector2 mouse)
        {
            if(scale<=0) return boxes.Count==0 && hits.Count==0;
            var point=mouse/scale;
            int current=Top(point);
            for(int i=boxes.Count-1;i>=0;i--)
                if(boxes[i].Box.Contains(point)) return current>=0 && boxes[i].Matches(hits[current].key,delayed:true);
            return current<0;
        }

        public bool Hit(Vector2 mouse, bool press)
        {
            if (scale == 0) return false;
            for (int i = hits.Count - 1; i >= 0; i--)
            {
                var entry = hits[i];
                if (!entry.key.Box.Contains(mouse / scale)) continue;
                if (press)
                {
                    PressPoint = mouse / scale;
                    if (Diagnose) Debug.Log($"HUD HIT point={mouse / scale} box={entry.key.Box} active={entry.action != null || entry.receiver!=null}");
                    if(entry.key.Order is { } order) entry.receiver!.Issue(order);
                    else entry.action?.Invoke();
                }
                return true;
            }
            return false;
        }

        public void Block(Rect box,Action? action=null,HudTarget? binding=null) =>
            hits.Add((new HitKey(box,action,binding:binding),action,null));
        internal void OrderHit(Rect box,IOrders receiver,Directive order) =>
            hits.Add((new HitKey(box,null,order),null,receiver));
        public Rect Actual(Rect box) => new Rect(Mathf.Round(box.x * scale), Mathf.Round(box.y * scale),
            Mathf.Ceil(box.width * scale), Mathf.Ceil(box.height * scale));
        public void Fill(Rect box, Color color)
        {
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            if(LayoutOnly) return;
#endif
            GUI.color = color.linear;
            GUI.DrawTexture(Actual(box), Texture2D.whiteTexture);
            GUI.color = Color.white;
        }
        public void Edge(Rect box, Color color, float size = 1)
        {
            Fill(new Rect(box.x, box.y, box.width, size), color);
            Fill(new Rect(box.x, box.yMax - size, box.width, size), color);
            Fill(new Rect(box.x, box.y, size, box.height), color);
            Fill(new Rect(box.xMax - size, box.y, size, box.height), color);
        }
        public void Card(Rect box)
        {
            Fill(new Rect(box.x + 2, box.y + 4, box.width, box.height), Rgb(0x040A0C, .3f));
            Fill(box, Panel);
            Edge(box, Hair);
            Block(box);
        }

        private GUIStyle Style(int size,bool bold,TextAnchor align,bool fixedWidth)
        {
            int pixels = Mathf.Max(8, Mathf.RoundToInt(size * scale));
            int key = pixels * 100 + (bold ? 10 : 0) + (fixedWidth ? 20 : 0) + (int)align;
            if (!styles.TryGetValue(key, out var style))
            {
                style = new GUIStyle
                {
                    font = fixedWidth ? mono : bold ? title : sans, fontSize = pixels,
                    alignment = align, clipping = TextClipping.Clip,
                    fontStyle = bold ? FontStyle.Bold : FontStyle.Normal
                };
                styles.Add(key, style);
            }
            return style;
        }

        public void Text(Rect box, string text, int size, Color color, bool bold = false,
            TextAnchor align = TextAnchor.MiddleLeft, bool fixedWidth = false)
        {
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            if(LayoutOnly) return;
#endif
            // Enlarge in the available space without clipping a label at
            // small resolutions. Keep the original metrics for standard text.
            if(TextSize>100)
            {
                var bounds=Actual(box);
                measure.text=text;
                int target=Mathf.RoundToInt(size*TextSize*.01f);
                for(;target>size;--target)
                {
                    var extent=Style(target,bold,align,fixedWidth).CalcSize(measure);
                    if(extent.x<=bounds.width-2 && extent.y<=bounds.height) break;
                }
                size=target;
            }
            var style=Style(size,bold,align,fixedWidth);
            style.normal.textColor = color;
            GUI.Label(Actual(box), text, style);
        }

        // Quotes, rank names and fractional balances vary with the rules.
        // Measure with the same OS face and pixel size as the final label.
        private readonly GUIContent measure = new GUIContent();
        internal float LabelWidth(string text,int size,bool bold,bool fixedWidth=false)
        {
            measure.text=text;
            return (Style(size,bold,TextAnchor.MiddleCenter,fixedWidth).CalcSize(measure).x+2)/scale;
        }
        public void Fit(Rect box,string text,int size,Color color,bool bold=false,
            TextAnchor align=TextAnchor.MiddleLeft,int minimum=13)
        {
            measure.text=text;
            float width=Actual(box).width-2;
            while(size>minimum && Style(size,bold,align,false).CalcSize(measure).x>width) size--;
            Text(box,text,size,color,bold,align);
        }

        // Command surfaces leave the world visible between independent
        // groups. Only a painted rectangle can consume a pointer event.
        public static readonly Color Rule=Rgb(0xABCED4,.24f);
        public void Surface(Rect area)
        {
            Fill(area,Slate);
            Fill(new Rect(area.x,area.y,area.width,1),Rule);
            Block(area);
        }

        public Color Cell(Rect area,Action action,bool enabled=true,bool current=false,bool warning=false,
            HudTarget? binding=null)
        {
            bool over=enabled && area.Contains(pointer);
            if(over || current) Fill(area,over ? Rgb(0x35555F) : Rgb(0x1C4148));
            else if(!enabled) Fill(area,Rgb(0x041218,.48f));
            if(current || over || warning)
                Fill(new Rect(area.x+5,area.yMax-3,area.width-10,3),warning ? Amber : Mint);
            Block(area,enabled ? action : null,binding);
            return !enabled ? Quiet : warning ? Amber : over || current ? Mint : White;
        }

        public void Label(float x, float y, string text, Color color, float width = 240) =>
            Text(new Rect(x, y, width, 22), text, 13, color, false, TextAnchor.MiddleLeft, true);

        public void Button(Rect area, string text, Action action, bool primary = false, bool enabled = true,
            bool active = false, int size = 16,HudTarget? binding=null)
        {
            PaintButton(area,text,primary,enabled,active,size);
            Block(area, enabled ? action : null,binding);
        }

        internal void Button(Rect area,string text,IOrders receiver,Directive order,bool enabled=true,
            bool active=false,int size=16)
        {
            PaintButton(area,text,false,enabled,active,size);
            if(enabled) OrderHit(area,receiver,order);
            else Block(area);
        }

        private void PaintButton(Rect area,string text,bool primary,bool enabled,bool active,int size)
        {
            bool hover = enabled && area.Contains(pointer);
            Color background = !enabled ? Ink : primary ? (hover ? White : Mint) :
                hover ? Rgb(0x34565C) : active ? Rgb(0x235054) : Blue;
            Fill(area, background);
            if (active || hover || !primary) Edge(area, active || hover ? Mint : Hair);
            if(active) Fill(new Rect(area.x+4,area.yMax-4,area.width-8,3),primary ? Ink : White);
            Color color = !enabled ? Quiet : primary ? Ink : active ? Mint : White;
            Text(area, text, size, color, true, TextAnchor.MiddleCenter);
        }

        public void Drag(Rect box)
        {
            Fill(new Rect(box.x / scale, box.y / scale, box.width / scale, box.height / scale), Rgb(0x51F8CC, .12f));
            Edge(new Rect(box.x / scale, box.y / scale, box.width / scale, box.height / scale), Mint);
        }

        public bool Project(Camera camera, Vector3 world, out Vector2 point)
        {
            Vector3 screen = camera.WorldToScreenPoint(world);
            point = HudPixel(screen) / scale;
            return screen.z > 0 && point.x > 12 && point.x < W - 12 && point.y > 74 && point.y < H - 142;
        }
    }
}
