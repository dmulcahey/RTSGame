#nullable enable
using System;
using UnityEngine;
using static Crossing.FieldHud;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        // Keep one drawing and hit rectangle per control. These positions use
        // the FieldHud 1440×810 minimum, with the Metal overlay above the map.
        private const float FieldMargin=16, HeaderY=14, HeaderHeight=52;
        private const float SelectionWidth=286, ActionWidth=800;
        private const float OrderHeight=56, TaskHeight=54, RowHeight=32;
        private const float CommandBody=OrderHeight+TaskHeight, CommandHeight=CommandBody+RowHeight;
        private const float InformationHeight=94, SelectionHeight=InformationHeight+RowHeight;
        private const float LedgerHeight=38;
        private float BottomEdge => ui.H-FieldMargin-(hudSettings.RaisePanels ? RowHeight : 0);
        private bool MirrorBottom => hudSettings.LeftHanded && hudSettings.MapAnchor==HudAnchor.LowerRight;
        private bool BriefHud => hudSettings.Density==HudDensity.Compact;
        private bool MoreHud => hudSettings.Pinned || hudSettings.Density==HudDensity.Detailed;
        private bool QuietHud => hudSettings.AutoFade && !ui.Browsing && !showFieldKeys && !MoreHud;
        private const float ToolTop=60, ToolDepth=42;
        private static Rect CompanyButton=>new Rect(FieldMargin,HeaderY,44,LedgerHeight);
        private static Rect LedgerSlot=>new Rect(CompanyButton.xMax+6,HeaderY,658,LedgerHeight);
        internal static Rect CompanySlot=>new Rect(LedgerSlot.xMax+8,HeaderY,200,LedgerHeight);

        // The complete advisory, including all incident actions, needs more
        // room than the gap before Admin. At native scale or above, dock it
        // over the tools only if the expanded company badge also fits. The
        // utility group then follows Operations, even when no alert is live.
        internal readonly struct HeaderControls
        {
            internal readonly Rect Advisory,View,Settings,Plan,Admin;
            internal HeaderControls(float width,bool solo,float scale)
            {
                const float gap=10, viewWidth=120, settingsWidth=88, adminWidth=88, planWidth=158;
                const float adminGap=4, planGap=8;
                float right=Mathf.Max(1440,width)-FieldMargin;
                float toolsEnd=ToolEdges[ToolEdges.Length-1]+gap;
                float available=1440-FieldMargin-toolsEnd;
                bool raised=scale>=1 && right-available>=CompanySlot.xMax+gap;
                Advisory=new Rect(right-available,raised ? HeaderY : ToolTop,available,ToolDepth);
                float y=raised ? ToolTop+(ToolDepth-LedgerHeight)*.5f : HeaderY;
                float viewX=raised ? toolsEnd+adminWidth+adminGap : right-viewWidth-settingsWidth;
                View=new Rect(viewX,y,viewWidth,LedgerHeight);
                Settings=new Rect(View.xMax,y,settingsWidth,LedgerHeight);
                Plan=solo ? new Rect(raised ? Settings.xMax+planGap : View.x-planGap-planWidth,
                    y,planWidth,LedgerHeight) : default;
                Admin=new Rect((solo && !raised ? Plan.x : View.x)-adminWidth-adminGap,y,adminWidth,LedgerHeight);
            }

            // Reserve only the second row in the marker field. The first
            // row is already above it. Keep the full expandable slot clear.
            internal void Reserve(MarkerLayout pins,FieldHud hud)
            {
                if(Advisory.y==ToolTop) { pins.Control(hud,Advisory); return; }
                pins.Control(hud,Admin);
                pins.Control(hud,View);
                pins.Control(hud,Settings);
                if(Plan.width>0) pins.Control(hud,Plan);
            }
        }
        private HeaderControls Rail=>new HeaderControls(ui.W,view!=null && SoloAdmin(view),Scale);
        private Rect FirstOrderArea=>Rail.Advisory;
        private Rect ViewButton=>HeaderLine(Rail.View,
            keys.Key(RidgeKey.Clean)!=RidgeBindings.Map[(int)RidgeKey.Clean].Default);
        private Rect ControlButton=>HeaderLine(Rail.Settings);
        private Rect SelectionArea=>new Rect(MirrorBottom ? ui.W-FieldMargin-SelectionWidth : FieldMargin,
            BottomEdge-SelectionHeight,SelectionWidth,SelectionHeight);
        private Rect ActionArea=>new Rect((ui.W-ActionWidth)*.5f,BottomEdge-CommandHeight,ActionWidth,CommandHeight);
        private Rect PlanButton=>Rail.Plan;
        private Rect AdminBadge=>HeaderLine(Rail.Admin);
        internal enum CommandTool { Orders, Roster, Services, Crossings, Tactics, Works, Operations }
        private static readonly int[] ToolEdges={16,108,198,302,418,542,680,821};
        // At the eight-pixel font floor, Dawn 100% needs 46 device pixels
        // including Fit's padding. Move the following two tools together
        // into spare space before the advisory. Never depend on live weather.
        private const int WeatherCaptionPixels=46;
        internal static Rect ToolArea(CommandTool tool,FieldHud hud)
        {
            const int tactics=(int)CommandTool.Tactics;
            int i=(int)tool;
            float left=ToolEdges[i],right=ToolEdges[i+1];
            float scale=hud.PixelScale;
            if(i>=tactics && hud.W>1440 && scale>0 && CompactAt(scale))
            {
                float span=Mathf.Round(ToolEdges[tactics+1]*scale)-Mathf.Round(ToolEdges[tactics]*scale);
                float need=WeatherCaptionPixels+2*StackMargin(scale);
                float extra=Mathf.Clamp((need-span)/scale,0,hud.W-1440);
                if(i>tactics) left+=extra;
                right+=extra;
            }
            return new Rect(left,ToolTop,right-left,ToolDepth);
        }

        // Small engraved silhouettes. Bake the vector masters once, outside
        // gameplay state, and sample one shared mipmapped texture per sign.
        // The slab faces have different coverage, so they also read in mono.
        private enum Sign { Arcade, Vane, Alloy, Rare, Force, Queue, Group, Worker,
            Guard, Scout, Heavy, Depot, Tower, Base, Dock, Skimmer, Cutter, Ferry, Halt, Focus }
        private const int SignColumns=5, SignRows=4, SignPixels=96;
        private Texture2D? signs;
        private static Texture2D MakeSigns()
        {
            const int width=SignColumns*SignPixels,height=SignRows*SignPixels;
            var pixels=new Color32[width*height];
            var clear=new Color32(255,255,255,0);
            for(int i=0;i<pixels.Length;i++) pixels[i]=clear;
            int ox=0,oy=0;
            void Begin(Sign symbol)
            {
                ox=(int)symbol%SignColumns*SignPixels;
                oy=(int)symbol/SignColumns*SignPixels;
            }
            // Coordinates lie in a 32-unit square, with y down as on the HUD.
            const int scale=SignPixels/32;
            const byte lit=255, face=183, shade=102;
            void Stroke(float x,float y,float u,float v,float weight=2,byte value=lit)
            {
                float r=weight*.5f,dx=u-x,dy=v-y;
                float inverse=1/Mathf.Max(.001f,dx*dx+dy*dy);
                int left=Mathf.Max(0,Mathf.FloorToInt((Mathf.Min(x,u)-r)*scale));
                int right=Mathf.Min(SignPixels,Mathf.CeilToInt((Mathf.Max(x,u)+r)*scale));
                int first=Mathf.Max(0,Mathf.FloorToInt((Mathf.Min(y,v)-r)*scale));
                int last=Mathf.Min(SignPixels,Mathf.CeilToInt((Mathf.Max(y,v)+r)*scale));
                for(int j=first;j<last;j++)
                for(int i=left;i<right;i++)
                {
                    float a=(i+.5f)/scale-x,b=(j+.5f)/scale-y;
                    float t=Mathf.Clamp01((a*dx+b*dy)*inverse);
                    a-=t*dx; b-=t*dy;
                    if(a*a+b*b<=r*r) pixels[(height-1-oy-j)*width+ox+i].a=value;
                }
            }
            void Bar(int x,int y,int w,int h,byte value=lit)
            {
                for(int j=y*scale;j<(y+h)*scale;j++)
                for(int i=x*scale;i<(x+w)*scale;i++)
                    pixels[(height-1-oy-j)*width+ox+i].a=value;
            }
            void Path(float weight,byte value,params int[] points)
            {
                for(int i=2;i<points.Length;i+=2)
                    Stroke(points[i-2],points[i-1],points[i],points[i+1],weight,value);
            }
            Begin(Sign.Arcade);
            for(int i=0;i<3;i++)
            {
                int r=13-5*i, top=4+5*i;
                Path(i==0 ? 2.4f : 2, i==2 ? face : lit,
                    16-r,27,16-r,top+6,16-r/2,top,16+r/2,top,16+r,top+6,16+r,27);
            }
            Begin(Sign.Vane);
            Path(2.2f,lit,3,22,3,10,16,27,29,10,29,22);
            Path(2,face,9,6,16,26,23,6);
            Stroke(16,4,16,27,2.6f);

            Begin(Sign.Alloy);
            void Ingot(int x,int y)
            {
                Bar(x,y,11,6,face);
                Bar(x+1,y-2,9,3);
                Bar(x+9,y+1,2,5,shade);
            }
            Ingot(4,18); Ingot(17,18); Ingot(11,8);
            Begin(Sign.Rare);
            Path(2.1f,lit,16,3,27,15,16,29,5,15,16,3);
            Path(3,face,16,10,20,15,16,22,12,15,16,10);
            Stroke(16,4,16,11,1.6f);
            Begin(Sign.Force);
            Path(2.5f,lit,5,13,16,6,27,13);
            Path(2.5f,lit,5,20,16,13,27,20);
            Path(2.5f,face,5,27,16,20,27,27);
            Begin(Sign.Queue);
            for(int i=0;i<3;i++)
            {
                Bar(5,7+7*i,3,3,face);
                Bar(11,7+7*i,16-4*i,3);
            }
            Begin(Sign.Group);
            for(int i=0;i<3;i++)
            {
                int x=6+10*i,y=i==1 ? 6 : 12;
                Stroke(x,y,x,y+1,6,i==1 ? lit : face);
                Bar(x-3,y+6,7,9,i==1 ? lit : face);
            }
            Begin(Sign.Worker);
            Path(3,face,5,21,5,14,9,10,21,10,26,15,26,20);
            Bar(3,20,26,4);
            Bar(11,5,9,3);
            Bar(10,13,5,5,shade);
            Bar(17,13,5,5);
            Bar(6,25,6,2,face); Bar(20,25,6,2,face);
            Begin(Sign.Guard);
            Path(2.5f,lit,5,8,16,4,27,8,25,20,16,28,7,20,5,8);
            Path(3,face,11,17,16,12,21,17);
            Begin(Sign.Scout);
            Path(2.5f,lit,4,26,16,4,28,26,16,20,4,26);
            Stroke(16,12,16,19,2);
            Begin(Sign.Heavy);
            Bar(4,10,5,17,face); Bar(23,10,5,17,face);
            Bar(11,11,10,13); Bar(14,15,4,6,shade);
            Bar(14,3,4,10);
            Begin(Sign.Depot);
            Path(2.5f,lit,4,26,4,13,16,6,28,13,28,26);
            Bar(9,14,14,3); Bar(9,19,14,3,face); Bar(9,24,14,3,shade);
            Begin(Sign.Tower);
            Path(2.6f,lit,8,27,13,14,19,14,24,27);
            Bar(7,10,18,4); Bar(11,6,9,3,face); Bar(18,6,11,2);
            Bar(13,20,6,3,face); Bar(5,26,22,2);
            Begin(Sign.Base);
            Bar(4,13,5,14,face); Bar(23,13,5,14,face);
            Path(2.5f,lit,12,26,12,10,16,5,20,10,20,26);
            Bar(14,14,4,4,shade);
            Begin(Sign.Dock);
            Bar(5,8,3,16); Bar(24,8,3,16);
            Bar(4,13,24,3); Bar(10,6,12,5,face);
            Path(2,lit,4,26,10,24,16,26,22,24,28,26);
            void Boat(Sign kind)
            {
                Begin(kind);
                Path(2.4f,lit,4,18,28,16,23,23,9,23,4,18);
                Bar(6,26,20,2,face);
            }
            Boat(Sign.Skimmer);
            Bar(9,11,11,5,face); Bar(12,7,5,4);
            Boat(Sign.Cutter);
            Bar(11,9,6,8,face); Bar(16,10,11,2);
            Boat(Sign.Ferry);
            Bar(6,9,5,7); Bar(13,9,5,7,face); Bar(20,9,5,7);
            Begin(Sign.Halt);
            Path(2.7f,lit,4,11,11,4,21,4,28,11,28,21,21,28,11,28,4,21,4,11);
            Bar(11,11,10,10);
            Begin(Sign.Focus);
            Path(2.5f,lit,4,12,4,4,12,4);
            Path(2.5f,lit,20,4,28,4,28,12);
            Path(2.5f,lit,28,20,28,28,20,28);
            Path(2.5f,lit,12,28,4,28,4,20);
            Bar(13,13,6,6);
            var texture=new Texture2D(width,height,TextureFormat.RGBA32,true,true)
            {
                name="Command marks", filterMode=FilterMode.Trilinear, wrapMode=TextureWrapMode.Clamp
            };
            texture.SetPixels32(pixels);
            texture.Apply(true,true);
            return texture;
        }

        private void SignAt(Sign symbol,Vector2 center,float side,Color tint)
        {
            if(Event.current?.type!=EventType.Repaint) return;
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            if(ui.LayoutOnly) return;
#endif
            if(!signs) signs=MakeSigns();
            var uv=new Rect((int)symbol%SignColumns/(float)SignColumns,
                1-((int)symbol/SignColumns+1)/(float)SignRows,1f/SignColumns,1f/SignRows);
            var previous=GUI.color;
            GUI.color=tint.linear;
            GUI.DrawTextureWithTexCoords(ui.Actual(Center(center,side)),signs,uv);
            GUI.color=previous;
        }

        private static Sign Insignia(Hull kind)=>kind switch
        {
            Hull.Base=>Sign.Base, Hull.Tower=>Sign.Tower, Hull.Depot=>Sign.Depot, Hull.Dock=>Sign.Dock,
            Hull.Worker=>Sign.Worker, Hull.Patrol=>Sign.Guard, Hull.Scout=>Sign.Scout, Hull.Heavy=>Sign.Heavy,
            Hull.Ferry=>Sign.Ferry, Hull.Skimmer=>Sign.Skimmer, Hull.Cutter=>Sign.Cutter, _=>Sign.Focus
        };


        private static readonly Color Enamel=new Color32(13,28,41,255), Cap=new Color32(37,58,73,255),
            Steel=new Color32(173,200,218,255), Snow=new Color32(236,243,249,255),
            Lagoon=new Color32(28,52,66,255), Glaze=new Color32(100,168,209,255);
        private static Color FactionInk(Side side)=>side==Side.FarShore ? Amber : new Color32(130,206,255,255);

        // A reflection can lift the navigation backing past the text
        // contrast limit. Darken the label bed locally, leaving transparent
        // space and the surrounding navigation face unchanged.
        internal static float LabelBacking(float navigation,float command) =>
            navigation>=command ? 0 : (command-navigation)/(1-navigation);
        private const float LabelInset=3;
        private void ProtectLabel(Rect box,HudSurface baseLayer=HudSurface.Navigation)
        {
            float alpha=LabelBacking(hudSettings.Opacity(baseLayer),hudSettings.Opacity(HudSurface.Focus));
            if(alpha<=0) return;
            var shade=Enamel;
            shade.a=alpha;
            ui.Fill(new Rect(box.x+LabelInset,box.y+LabelInset,box.width-2*LabelInset,box.height-2*LabelInset),shade);
        }

        private void PanelFace(Rect area,HudSurface surface,Color fill,bool block=false)
        {
            ui.Fill(area,ui.Tint(fill,surface));
            ui.Fill(new Rect(area.x,area.y,area.width,1),Rule);
            if(block) ui.Block(area);
        }

        private void Plate(Rect area,Color fill,bool block=false)
        {
            ui.Fill(area,fill);
            ui.Fill(new Rect(area.x,area.y,area.width,1),Rule);
            ui.Fill(new Rect(area.x,area.yMax-1,area.width,1),Ink);
            if(block) ui.Block(area);
        }

        private void KeyStamp(Rect cell,string key,Color ink)
        {
            if(key.Length==0) return;
            if(!CompactCommands)
            {
                var cap=new Rect(cell.x+1,cell.center.y-11,cell.width-2,22);
                ui.Fill(cap,Cap);
                ui.Fill(new Rect(cap.x,cap.yMax-1,cap.width,1),Hair);
            }
            ui.Fit(cell,key,15,ink,true,TextAnchor.MiddleCenter,minimum:12);
        }

        private bool QuietTools=>!showFieldKeys && !ordersOpen && !rosterOpen && !utilitiesOpen &&
            !crossingsOpen && !tacticsOpen && !campusOpen && !operationsOpen && !planning && !placement.HasValue;

        // Below this scale even a 12-point label reaches FieldHud's eight-pixel floor.
        private static bool CompactAt(float scale)=>scale<2f/3f;
        private bool CompactCommands=>CompactAt(Scale);

        private const float ToolTitleHeight=22;
        internal const int ToolDetailSize=16;

        // Keep every slot centre and width. A single title needs the two
        // backing insets plus one more for the active underline. Preserve at
        // least the shortcut row's native pointer height where space permits.
        internal static Rect HeaderLine(Rect slot,float scale,int textSize,bool expanded)
        {
            if(expanded || textSize>100 || scale<=0) return slot;
            float height=Mathf.Max(ToolTitleHeight+3*LabelInset,RowHeight/scale);
            if(height>=slot.height) return slot;
            return new Rect(slot.x,slot.center.y-height*.5f,slot.width,height);
        }
        private Rect HeaderLine(Rect slot,bool stacked=false)=>
            HeaderLine(slot,Scale,keys.TextSize,stacked || showFieldKeys || MoreHud || hudSettings.HighContrast);

        // Reserve the same lane in all interaction states so focus and hover
        // cannot move a label. Leave a full device pixel after its snapped edge.
        private static float StackMargin(float scale)=>StackRail(scale)+1;
        private static Rect ClearSideRule(Rect cell,Rect content,float scale)
        {
            if(scale<=0) return content;
            float margin=StackMargin(scale);
            content.xMin=Mathf.Max(content.xMin,(Mathf.Round(cell.x*scale)+margin)/scale);
            content.xMax=Mathf.Min(content.xMax,(Mathf.Round(cell.xMax*scale)-margin)/scale);
            return content;
        }

        internal static (Rect Inner,Rect Detail) ToolText(CommandTool tool,FieldHud hud,bool stacked=true)
        {
            float scale=hud.PixelScale;
            var area=ToolArea(tool,hud);
            float pad=CompactAt(scale) ? 3 : 8;
            var inner=new Rect(area.x+pad,area.y,area.width-2*pad,area.height);
            if(stacked) inner=ClearSideRule(area,inner,scale);
            return (inner,new Rect(inner.x,inner.y+ToolTitleHeight-2,inner.width,20));
        }

        private void CommandLine(Rect box,string text,int size,Color color,bool bold=false,string compact="")
        {
            if(compact.Length>0 && ui.LabelWidth(text,size,bold)>box.width) text=compact;
            ui.Text(box,text,size,color,bold);
        }

        // Continuous dark label bed. The paired stops mark command, terrain
        // and production groups without changing the actual button boundaries.
        private void NavigationFace(Rect area,CommandTool tool,bool warning)
        {
            bool start=tool is CommandTool.Orders or CommandTool.Crossings or CommandTool.Works;
            bool terrain=tool is CommandTool.Crossings or CommandTool.Tactics;
            var metal=terrain ? Lagoon : Enamel;
            var surface=warning ? HudSurface.Warning : HudSurface.Navigation;
            ui.Fill(area,ui.Tint(metal,surface));
            if(!warning)
            {
                var bed=Enamel;
                bed.a=LabelBacking(hudSettings.Opacity(surface),hudSettings.Opacity(HudSurface.Focus));
                if(bed.a>0) ui.Fill(new Rect(area.x,area.y+LabelInset,area.width,area.height-2*LabelInset),bed);
            }
            ui.Fill(new Rect(area.x,area.y,area.width,1),warning ? Amber : Rule);
            ui.Fill(new Rect(area.x,area.yMax-1,area.width,1),Ink);
            if(!start) { Divider(area); return; }
            // Match the engraved metal stops around the faction mark.
            ui.Fill(new Rect(area.x,area.y,1,area.height),Ink);
            var rim=warning ? Amber : Steel;
            var rule=CellRule(area,true);
            ui.Fill(Rect.MinMaxRect(rule.x,area.y+2,rule.xMax,rule.y),rim);
            ui.Fill(Rect.MinMaxRect(rule.x,rule.yMax,rule.xMax,area.yMax-2),rim);
        }

        private void CommandTab(CommandTool tool,string key,string label,Action activate,
            bool open,string detail="",bool warning=false)
        {
            bool status=detail.Length>0;
            var area=HeaderLine(ToolArea(tool,ui),status || warning);
            var binding=new HudTarget((int)tool,open ? 1 : 0);
            NavigationFace(area,tool,warning);
            if(!showFieldKeys) key="";
            // Give a remapped key its own line when there is no live status.
            var (inner,subtitle)=ToolText(tool,ui,status || key.Length>0);
            float keyWidth=key.Length==0 ? 0 : Mathf.Max(24,ui.LabelWidth(key,15,true)+8);
            bool split=keyWidth>0 && ui.LabelWidth(label,15,true)+keyWidth>inner.width;
            if(split) keyWidth=0;
            Color title=ui.Cell(area,activate,current:open,warning:warning,binding:binding,stacked:status || split);
            float height=status || split ? ToolTitleHeight : area.height;
            var name=new Rect(inner.x,area.y,inner.width-keyWidth,height);
            ui.Fit(name,label,status ? 17 : 18,title,status || open,TextAnchor.MiddleCenter,minimum:13);
            if(keyWidth>0)
            {
                var cue=new Rect(name.xMax,name.y,keyWidth,height);
                if(status) ui.Fit(cue,key,15,Steel,true,TextAnchor.MiddleCenter);
                else KeyStamp(cue,key,Snow);
            }
            if(status || split)
                ui.Fit(subtitle,status ? detail : key,ToolDetailSize,
                    warning ? Amber : Steel,align:TextAnchor.MiddleCenter);
        }

        // CU-W01 arcades and FS-W01 folded vanes identify factions. The
        // colours for control and hostility remain independent on the map.
        private void FactionMark(Vector2 p,Side side,bool seated=false)
        {
            Color tint=FactionInk(side);
            if(seated)
            {
                Color ground=side==Side.FarShore ? new Color32(67,47,31,255) : new Color32(21,58,87,255);
                ui.Fill(new Rect(p.x-22,p.y-LedgerHeight*.5f,44,LedgerHeight),ui.Tint(ground,HudSurface.Resources));
                ui.Fill(new Rect(p.x-22,p.y-LedgerHeight*.5f,44,2),tint);
            }
            SignAt(side==Side.FarShore ? Sign.Vane : Sign.Arcade,p,seated ? 29 : 27,tint);
        }

        // Measure the actual native label and amount together. Narrow cells
        // wrap the pair instead of replacing a resource name with a pictogram.
        internal readonly struct StockLine
        {
            internal readonly Rect Symbol,Caption,Amount;
            internal readonly bool Stacked,Bold;
            internal StockLine(FieldHud hud,Rect slot,string label,string amount)
            {
                const float inset=5,gap=4,mark=21;
                float labelWidth=Mathf.Ceil(hud.LabelWidth(label,15,false));
                float numberWidth=Mathf.Ceil(hud.LabelWidth(amount,18,true));
                float left=slot.x+inset,right=slot.xMax-inset;
                float space=right-left-mark-2*gap;
                Stacked=labelWidth+numberWidth>space;
                int panel=hud.Display?.ScalePercent??100;
                if(hud.TextSize>panel)
                {
                    int size=FieldHud.RequestedSize(15,hud.TextSize,panel);
                    labelWidth=Mathf.Ceil(hud.LabelWidth(label,size,false));
                }
                Bold=true;
                if(!Stacked)
                {
                    Symbol=Center(new Vector2(left+mark*.5f,slot.center.y),mark);
                    Caption=new Rect(Symbol.xMax+gap,slot.y,Mathf.Min(labelWidth,space-numberWidth),slot.height);
                    Amount=Rect.MinMaxRect(Caption.xMax+gap,slot.y,right,slot.yMax);
                    return;
                }
                float head=Mathf.Floor(slot.height*.47f);
                float side=Mathf.Min(mark,head-1);
                float text=Mathf.Min(labelWidth,right-left-side-gap);
                float x=slot.center.x-(side+gap+text)*.5f;
                Symbol=Center(new Vector2(x+side*.5f,slot.y+head*.5f),side);
                Caption=new Rect(Symbol.xMax+gap,slot.y,text,head);
                // At the native eight-pixel floor favor the complete caption
                // over its redundant pictogram, and digits over their weight.
                if(hud.LabelWidth(label,10,false)>Caption.width)
                {
                    Symbol=default;
                    Caption=new Rect(left,slot.y,right-left,head);
                }
                Amount=Rect.MinMaxRect(left,Caption.yMax,right,slot.yMax);
                Bold=hud.LabelWidth(amount,10,true)<=Amount.width;
            }
        }

        private void StockValue(Rect area,Sign icon,string label,string value,Color tint)
        {
            var line=new StockLine(ui,area,label,value);
            var accent=icon==Sign.Rare ? Amber : icon==Sign.Worker ? tint : Steel;
            if(line.Symbol.width>0) SignAt(icon,line.Symbol.center,line.Symbol.width,accent);
            ui.Fit(line.Caption,label,line.Stacked ? 13 : 15,Snow,
                align:TextAnchor.MiddleCenter,minimum:10);
            ui.Fit(line.Amount,value,line.Stacked ? 14 : 20,tint,line.Bold,
                line.Stacked ? TextAnchor.MiddleCenter : TextAnchor.MiddleRight,minimum:10);
        }

        // Queued orders reserve capacity but do not count as live units.
        // Keep exact counts even when a rule change lowers the current cap.
        internal static (string Label,string Value) UnitLedger(RidgeRecruitment roster,int capacity)=>
            (roster.Full ? "Units · cap full" : "Units",$"{roster.Live}/{capacity}");

        private void UnitStock(Rect slot,RidgeRecruitment roster,int capacity,string? reserved)
        {
            var entry=UnitLedger(roster,capacity);
            var track=new Rect(slot.x+6,slot.yMax-2,slot.width-12,2);
            var body=slot;
            body.yMax=track.y;
            StockValue(body,Sign.Force,reserved??entry.Label,entry.Value,roster.Full ? Amber : White);
            float live=track.width*Mathf.Clamp01((float)roster.Live/capacity);
            float used=track.width*Mathf.Clamp01((float)roster.Occupied/capacity);
            ui.Fill(track,Hair);
            if(live>0) ui.Fill(new Rect(track.x,track.y,live,track.height),Mint);
            if(used>live) ui.Fill(new Rect(track.x+live,track.y,used-live,track.height),Amber);
        }

        // When even the short form cannot fit, place the reservation
        // count with Units. The ID stays above its actionable explanation.
        internal static (string Heading,string? Reserved) QueueAlert(FieldHud hud,float width,int id,int count)
        {
            string label=$"#{id} · {count} queued";
            if(hud.LabelWidth(label,13,false)<=width) return (label,null);
            label=$"#{id} · Q {count}";
            return hud.LabelWidth(label,10,false)<=width ? (label,null) : ($"#{id}",$"Units Q{count}");
        }

        internal static string QueueIssue(FieldHud hud,float width,bool blocked)
        {
            string label=blocked ? "Exit blocked" : "Needs worker";
            return hud.LabelWidth(label,10,true)<=width ? label : blocked ? "Blocked" : "Unstaffed";
        }

        internal static string StockAmount(int paid,int fraction)=>
            fraction==0 ? paid.ToString() : $"{paid}.{fraction:00}";

        private void Divider(Rect cell)=>ui.Fill(new Rect(cell.x,cell.y+7,1,cell.height-14),Rule);

        private static float KeyInset(float scale)=>CompactAt(scale) ? 1 : 6;
        internal static (Rect Name,Rect Detail) KeyText(Rect cell,float scale,float keyWidth,bool stacked)
        {
            float inset=KeyInset(scale);
            var name=new Rect(cell.x+inset,cell.y,cell.width-2*inset,cell.height);
            if(stacked) name=ClearSideRule(cell,name,scale);
            name.width-=keyWidth;
            if(!stacked) return (name,default);
            name.height*=.5f;
            return (name,new Rect(name.x,name.yMax,name.width,name.height));
        }

        private void CommandKey(Rect cell,string label,string key,Action action,bool enabled=true,
            bool active=false,bool alert=false,bool secondary=false,string detail="",HudTarget? binding=null,bool permanent=false)
        {
            if(cell.height<=ToolDepth) ProtectLabel(cell);
            if(!showFieldKeys && !permanent) key="";
            float keyWidth=key.Length==0 ? 0 : Mathf.Max(CompactCommands ? 14 : 25,
                ui.LabelWidth(key,15,true)+(CompactCommands ? 0 : 8));
            bool stacked=keyWidth>0 && ui.LabelWidth(label,15,active)>cell.width-2*KeyInset(Scale)-keyWidth;
            if(stacked) keyWidth=0;
            bool twoLines=detail.Length>0 || stacked;
            var color=ui.Cell(cell,action,enabled,active,alert,binding,stacked:twoLines);
            bool quiet=secondary && !active && !alert && !cell.Contains(Pointer/Scale);
            // An enabled secondary action must remain distinct from the
            // disabled steel controls even against sunlit water.
            if(quiet && enabled) color=Snow;
            var (name,subtitle)=KeyText(cell,Scale,keyWidth,twoLines);
            if(twoLines)
                ui.Fit(subtitle,detail.Length==0 ? key : detail,15,color,align:TextAnchor.MiddleCenter);
            ui.Fit(name,label,18,color,active,TextAnchor.MiddleCenter);
            if(keyWidth>0) KeyStamp(new Rect(name.xMax,cell.y,keyWidth,cell.height),key,
                enabled ? Snow : Steel);
        }
    }
}
