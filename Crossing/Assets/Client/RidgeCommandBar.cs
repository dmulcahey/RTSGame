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
        private const float CommandBody=OrderHeight+TaskHeight, CommandHeight=CommandBody+4+RowHeight;
        private const float InformationHeight=94, SelectionHeight=InformationHeight+RowHeight;
        private const float LedgerHeight=38;
        private float BottomEdge => ui.H-FieldMargin-(hudSettings.RaisePanels ? RowHeight : 0);
        private bool MirrorBottom => hudSettings.LeftHanded && hudSettings.MapAnchor==HudAnchor.LowerRight;
        private bool BriefHud => hudSettings.Density==HudDensity.Compact;
        private bool MoreHud => hudSettings.Pinned || hudSettings.Density==HudDensity.Detailed;
        private bool QuietHud => hudSettings.AutoFade && !ui.Browsing && !showFieldKeys && !MoreHud;
        private const float ToolTop=60, ToolDepth=42;
        private static Rect CompanyButton=>new Rect(FieldMargin,HeaderY-6,48,LedgerHeight+8);
        // Preserve the full keyboard, enlarged and pinned layouts. The
        // ordinary strip stays put when balances change or a job stalls.
        internal static bool CompactStrip(FieldHud hud,bool shortcuts=false)=>
            !shortcuts && hud.TextSize<=100 && hud.Display is { Pinned:false,HighContrast:false } options &&
            options.Density!=HudDensity.Detailed && hud.PixelScale>=hud.SurfaceScale(960,540);

        private static readonly int[] FullLedger={0,133,259,417,545,658};
        private static readonly int[] ShortLedger={0,110,220,374,502,592};
        private static Rect CompanyAt(float edge)=>new Rect(edge+8,HeaderY,200,LedgerHeight);
        private static float LedgerStart=>CompanyButton.xMax+2;
        internal static Rect CompanySlot=>CompanyAt(LedgerStart+FullLedger[FullLedger.Length-1]);

        internal readonly struct LedgerFields
        {
            internal readonly Rect Area,Alloy,Rare,Units,Queue,Idle,Badge;
            internal Rect Supplies=>Rect.MinMaxRect(Area.x,Area.y,Rare.xMax,Area.yMax);
            internal bool Split=>Rare.xMax<Units.x;
            internal void Block(FieldHud hud)
            {
                if(!Split) { hud.Block(Area); return; }
                hud.Block(Supplies);
                hud.Block(Rect.MinMaxRect(Units.x,Area.y,Area.xMax,Area.yMax));
            }
            internal Rect Identity=>new Rect(Badge.x,Badge.y,94,Badge.height);
            internal Rect Surrender=>Rect.MinMaxRect(Identity.xMax+4,Badge.y,Badge.xMax,Badge.yMax);
            internal LedgerFields(FieldHud hud,bool shortcuts,bool flagged)
            {
                bool compact=CompactStrip(hud,shortcuts);
                var edges=compact ? ShortLedger : FullLedger;
                var slot=new Rect(LedgerStart,HeaderY,edges[edges.Length-1],LedgerHeight);
                var line=HeaderLine(slot,hud.PixelScale,hud.TextSize,flagged || !compact);
                Rect Field(int i)=>new Rect(line.x+edges[i],line.y,edges[i+1]-edges[i],line.height);
                Area=line;
                Alloy=Field(0);
                // Give supplies their own plate. Take the seam from passive
                // figures only. Neither a stalled queue nor Idle can move.
                var rare=Field(1);
                if(compact) rare.xMax-=12;
                Rare=rare;
                Units=Field(2);
                Queue=Field(3);
                Idle=Field(4);
                Badge=CompanyAt(line.xMax);
            }
        }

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
        private static readonly int[] ShortTools={16,94,166,270,386};
        internal static Rect ToolArea(CommandTool tool,FieldHud hud,bool shortcuts=false)
        {
            const int tactics=(int)CommandTool.Tactics;
            int i=(int)tool;
            var edges=i<tactics && CompactStrip(hud,shortcuts) ? ShortTools : ToolEdges;
            float left=edges[i],right=edges[i+1];
            float scale=hud.PixelScale;
            if(i>=tactics && hud.W>1440 && scale>0 && CompactAt(scale))
            {
                float span=Mathf.Round(ToolEdges[tactics+1]*scale)-Mathf.Round(ToolEdges[tactics]*scale);
                // A fractional glyph advance needs the next whole pixel.
                // Translate the two adjacent tools by the same native offset
                // so neither can lose a pixel when a half-edge rounds inward.
                float need=hud.WidestPixels(weatherCaptions,TacticsType(hud))+2*StackMargin(scale);
                float extra=Mathf.Min(need-span,Mathf.Floor((hud.W-1440)*scale));
                if(extra>0)
                {
                    if(i>tactics) left=(Mathf.Round(left*scale)+extra)/scale;
                    right=(Mathf.Round(right*scale)+extra)/scale;
                }
            }
            return new Rect(left,ToolTop,right-left,ToolDepth);
        }

        // The gap between quiet navigation and status is playable field.
        // Reserve the same two runs that are painted, including snapped edges.
        internal static void ReserveTools(MarkerLayout pins,FieldHud hud,bool shortcuts)
        {
            var first=ToolArea(CommandTool.Orders,hud,shortcuts);
            var crossing=ToolArea(CommandTool.Crossings,hud,shortcuts);
            var tactics=ToolArea(CommandTool.Tactics,hud,shortcuts);
            var last=ToolArea(CommandTool.Operations,hud,shortcuts);
            if(crossing.xMax<tactics.x)
            {
                pins.Control(hud,Rect.MinMaxRect(first.x,first.y,crossing.xMax,crossing.yMax));
                first=tactics;
            }
            pins.Control(hud,Rect.MinMaxRect(first.x,first.y,last.xMax,last.yMax));
        }

        // Small engraved silhouettes. Bake the vector masters once, outside
        // gameplay state, and sample one shared mipmapped texture per sign.
        // The slab faces have different coverage, so they also read in mono.
        private enum Sign { Arcade, Vane, Alloy, Rare, Force, Queue, Group, Worker,
            Guard, Scout, Heavy, Depot, Tower, Base, Dock, Skimmer, Cutter, Ferry, Halt, Focus, Lock }
        private const int SignColumns=7, SignRows=(int)Sign.Lock/SignColumns+1, SignPixels=96;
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
            // A closed shackle must read at half the ordinary emblem size.
            // Leave a clear slot through the body on monochrome displays.
            Begin(Sign.Lock);
            Path(4,lit,9,15,9,9,12,5,20,5,23,9,23,15);
            Bar(4,13,24,16);
            Bar(14,17,4,8,0);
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
            if(ui.LayoutOnly || Event.current?.type!=EventType.Repaint) return;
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

        // The match crest and the current selection use the same die-cut
        // colour plate. It identifies the company, never an order result.
        // All cuts lie inside the existing, fully painted control face.
        private void CommandStamp(Rect plate,Sign sign,Color metal)
        {
            const float cut=3;
            ui.Fill(new Rect(plate.x+cut,plate.y,plate.width-cut,cut),metal);
            ui.Fill(new Rect(plate.x,plate.y+cut,plate.width,plate.height-2*cut),metal);
            ui.Fill(new Rect(plate.x,plate.yMax-cut,plate.width-cut,cut),metal);
            SignAt(sign,plate.center,Mathf.Min(plate.width,plate.height)-3,Enamel);
        }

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

        private const float ToolTitleHeight=22,HeaderBedInset=2;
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
        internal static Rect HeaderTarget(FieldHud hud,Rect slot,bool expanded)
        {
            var line=HeaderLine(slot,hud.PixelScale,hud.TextSize,expanded);
            // Set short navigation on the same title line as a two-line
            // live status. Keep a clear seam below the Match disclosure.
            if(!expanded && slot.y>=ToolTop && CompactStrip(hud))
                line.y=Mathf.Max(CompanyButton.yMax+1,ToolTop+(ToolTitleHeight-line.height)*.5f);
            return line;
        }
        private Rect HeaderLine(Rect slot,bool stacked=false)=>
            HeaderTarget(ui,slot,stacked || showFieldKeys || MoreHud || hudSettings.HighContrast);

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

        internal static (Rect Inner,Rect Detail) ToolText(CommandTool tool,FieldHud hud,bool stacked=true,bool shortcuts=false)
        {
            float scale=hud.PixelScale;
            var area=ToolArea(tool,hud,shortcuts);
            float pad=CompactAt(scale) ? 3 : (tool is CommandTool.Orders or CommandTool.Roster) &&
                CompactStrip(hud,shortcuts) ? 5 : 8;
            var inner=new Rect(area.x+pad,area.y,area.width-2*pad,area.height);
            if(stacked) inner=ClearSideRule(area,inner,scale);
            // Lift the baseline without shrinking type. Keep the descenders
            // of "Pick supply" on the reading surface at the smallest scale.
            return (inner,new Rect(inner.x,inner.y+ToolTitleHeight-HeaderBedInset,
                inner.width,inner.height-ToolTitleHeight));
        }

        private void CommandLine(Rect box,string text,int size,Color color,bool bold=false,string compact="")
        {
            if(compact.Length>0 && ui.LabelWidth(text,size,bold)>box.width) text=compact;
            ui.Text(box,text,size,color,bold);
        }

        private static readonly Color CaptionInk=new Color32(202,220,230,255),
            ChartMetal=new Color32(10,38,49,255), Caution=new Color32(53,36,24,255);

        // Keep one continuous reading surface across each instrument group.
        // The rim retains the player's opacity. Protect the lettering from
        // specular peaks on the harbour, including the active HDR path.
        private void CommandSurface(Rect area,HudSurface surface,Color metal,bool first,bool last)
        {
            ui.Fill(area,ui.Tint(metal,surface));
            float alpha=LabelBacking(hudSettings.Opacity(surface),
                Mathf.Max(hudSettings.Opacity(HudSurface.Focus),Slate.a));
            if(alpha>0)
            {
                float left=first ? HeaderBedInset : 0,right=last ? HeaderBedInset : 0;
                metal.a=alpha;
                ui.Fill(new Rect(area.x+left,area.y+HeaderBedInset,area.width-left-right,area.height-2*HeaderBedInset),metal);
            }
            // On the short second row the hit extends a little higher than
            // the live two-line tabs. Align the lip, not the field boundary.
            float lip=area.y>CompanyButton.yMax && area.y<ToolTop ? ToolTop : area.y;
            ui.Fill(new Rect(area.x,lip,area.width,1),Rule);
        }

        // Crew controls, terrain and production share a title baseline.
        private void NavigationFace(Rect area,CommandTool tool,bool warning)
        {
            bool compact=CompactStrip(ui,showFieldKeys);
            bool first=tool==CommandTool.Orders || compact && tool==CommandTool.Tactics;
            bool last=tool==CommandTool.Operations || compact && tool==CommandTool.Crossings;
            bool instruments=tool is CommandTool.Tactics or CommandTool.Works or CommandTool.Operations;
            CommandSurface(area,warning ? HudSurface.Warning : HudSurface.Navigation,
                warning ? Caution : instruments ? ChartMetal : Enamel,first,last);
            if(!first && !warning) Divider(area);
            if(!warning) return;
            // Join the ends of the active side rule clear of both text lines.
            var rule=CellRule(area,true);
            ui.Fill(Rect.MinMaxRect(rule.x,area.y+2,rule.xMax,rule.y),Amber);
            ui.Fill(Rect.MinMaxRect(rule.x,rule.yMax,rule.xMax,area.yMax-2),Amber);
        }

        private void CommandTab(CommandTool tool,string key,string label,Action activate,
            bool open,string detail="",bool warning=false)
        {
            bool status=detail.Length>0;
            var area=HeaderLine(ToolArea(tool,ui,showFieldKeys),status || warning);
            var binding=new HudTarget((int)tool,open ? 1 : 0);
            NavigationFace(area,tool,warning);
            if(!showFieldKeys) key="";
            // Give a remapped key its own line when there is no live status.
            var (inner,subtitle)=ToolText(tool,ui,status || key.Length>0,showFieldKeys);
            float keyWidth=key.Length==0 ? 0 : Mathf.Max(24,ui.LabelWidth(key,15,true)+8);
            bool split=keyWidth>0 && ui.LabelWidth(label,15,true)+keyWidth>inner.width;
            // A live second line takes precedence. Drop the keycap padding
            // before dropping a long remapped hint at the font floor.
            if(split && status)
            {
                keyWidth=ui.LabelWidth(key,13,true);
                split=ui.LabelWidth(label,13,true)+keyWidth>inner.width;
            }
            if(split) keyWidth=0;
            Color title=ui.Cell(area,activate,current:open,warning:warning,binding:binding,stacked:status || split);
            float height=status || split ? ToolTitleHeight : area.height;
            var name=new Rect(inner.x,area.y,inner.width-keyWidth,height);
            bool emphasis=open || status || warning || !CompactStrip(ui,showFieldKeys);
            bool quiet=!emphasis && !CompactCommands && !ui.Highlight(area);
            ui.Fit(name,label,quiet ? 15 : status || split || !emphasis ? 17 : 19,
                quiet ? CaptionInk : title,emphasis,TextAnchor.MiddleCenter,minimum:13);
            if(keyWidth>0)
            {
                var cue=new Rect(name.xMax,name.y,keyWidth,height);
                if(status) ui.Fit(cue,key,15,CaptionInk,true,TextAnchor.MiddleCenter);
                else KeyStamp(cue,key,Snow);
            }
            if(status || split)
                ui.Fit(subtitle,status ? detail : key,ToolDetailSize,
                    !warning ? CaptionInk : CompactStrip(ui,showFieldKeys) ? Snow : Amber,align:TextAnchor.MiddleCenter);
        }

        // CU-W01 arcades and FS-W01 folded vanes identify factions. The
        // colours for control and hostility remain independent on the map.
        private void FactionMark(Vector2 p,Side side,Action? match=null,HudTarget? target=null)
        {
            Color tint=FactionInk(side);
            if(match!=null)
            {
                Color ground=side==Side.FarShore ? new Color32(67,47,31,255) : new Color32(21,58,87,255);
                var mount=CompanyButton;
                ui.Fill(mount,ui.Tint(ground,HudSurface.Resources));
                ProtectLabel(mount,HudSurface.Resources);
                ui.Cell(mount,match,current:showCompany,binding:target);
                CommandStamp(new Rect(mount.x+2,mount.y+1,mount.width-4,24),
                    side==Side.FarShore ? Sign.Vane : Sign.Arcade,tint);
                var caption=new Rect(mount.x,mount.y+25,mount.width,18);
                string text=ui.LabelWidth("Match",10,false)*ui.PixelScale<=ui.Actual(caption).width ? "Match" : "…";
                ui.Fit(caption,text,15,Snow,
                    align:TextAnchor.MiddleCenter,minimum:10);
                return;
            }
            SignAt(side==Side.FarShore ? Sign.Vane : Sign.Arcade,p,27,tint);
        }

        // The amount belongs next to its own mark. A short balance at the
        // far edge of a slot looked like the count for the next resource.
        private const int BalanceSize=23,CaptionSize=16;
        internal readonly struct StockLine
        {
            internal readonly Rect Symbol,Caption,Amount;
            internal readonly bool Stacked,Bold;
            internal StockLine(FieldHud hud,Rect slot,string label,string amount,bool compact=false)
            {
                const float inset=5;
                float gap=compact ? 3 : 4,mark=compact ? 21 : 23;
                int panel=hud.Display?.ScalePercent??100;
                int caption=FieldHud.RequestedSize(CaptionSize,100,panel);
                float labelWidth=Mathf.Ceil(hud.LabelWidth(label,caption,false));
                float numberWidth=Mathf.Ceil(hud.LabelWidth(amount,18,true));
                float left=slot.x+inset,right=slot.xMax-inset;
                float space=right-left-mark-2*gap;
                // Keep the Units label at the same reading size as its
                // neighbours before spending spare width on large digits.
                Stacked=labelWidth+numberWidth>space &&
                    Mathf.Ceil(hud.LabelWidth(label,15,false))+numberWidth>space;
                Bold=true;
                if(!Stacked)
                {
                    int size=FieldHud.RequestedSize(BalanceSize,hud.TextSize,panel);
                    float measured=Mathf.Ceil(hud.LabelWidth(amount,size,true));
                    Symbol=Center(new Vector2(left+mark*.5f,slot.center.y),mark);
                    float room=Mathf.Max(numberWidth,space-labelWidth);
                    Amount=new Rect(Symbol.xMax+gap,slot.y,Mathf.Min(measured,room),slot.height);
                    Caption=Rect.MinMaxRect(Amount.xMax+gap,slot.y,right,slot.yMax);
                    return;
                }
                if(hud.TextSize>100)
                    labelWidth=Mathf.Ceil(hud.LabelWidth(label,FieldHud.RequestedSize(CaptionSize,hud.TextSize,panel),false));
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
            var line=new StockLine(ui,area,label,value,CompactStrip(ui,showFieldKeys));
            var accent=icon==Sign.Rare ? Amber : icon==Sign.Worker ? tint : Steel;
            if(line.Symbol.width>0) SignAt(icon,line.Symbol.center,line.Symbol.width,accent);
            ui.Fit(line.Amount,value,line.Stacked ? 14 : BalanceSize,tint,line.Bold,
                line.Stacked ? TextAnchor.MiddleCenter : TextAnchor.MiddleLeft,minimum:10);
            // Small instrument captions separate static names from changing
            // balances. Preserve full labels, including custom bindings and
            // capacity warnings, whenever the capitals would cost type size.
            int size=line.Stacked ? 13 : CaptionSize;
            if(!line.Stacked && CompactStrip(ui,showFieldKeys) && ui.PixelScale>=1)
            {
                string? mark=label switch
                {
                    "Alloy"=>"ALLOY", "Rare"=>"RARE", "Units"=>"UNITS",
                    "Queued"=>"QUEUED", "Idle"=>"IDLE", _=>null
                };
                if(mark!=null && ui.LabelWidth(mark,13,false)<=line.Caption.width)
                {
                    label=mark;
                    size=13;
                }
            }
            ui.Fit(line.Caption,label,size,CaptionInk,
                align:line.Stacked ? TextAnchor.MiddleCenter : TextAnchor.MiddleLeft,minimum:10);
        }

        // Queued orders reserve capacity but do not count as live units.
        // Keep exact counts even when a rule change lowers the current cap.
        internal static (string Label,string Value) UnitLedger(RidgeRecruitment roster)=>
            (roster.Full ? "Units · cap full" : "Units",$"{roster.Live}/{roster.MobileLimit}");

        // The rule for a single type and the remaining shared pool are
        // different constraints. A paid placement still claims a site.
        internal static string SiteLedger(RidgeRecruitment roster)=>
            $"Shared sites {roster.SiteClaims}/{roster.SiteLimit}";

        private void UnitStock(Rect slot,RidgeRecruitment roster,string? reserved)
        {
            var entry=UnitLedger(roster);
            var track=new Rect(slot.x+6,slot.yMax-2,slot.width-12,2);
            var body=slot;
            body.yMax=track.y;
            StockValue(body,Sign.Force,reserved??entry.Label,entry.Value,roster.Full ? Amber : White);
            ui.Fill(track,Hair);
            int capacity=roster.MobileLimit;
            if(capacity==0) return;
            float live=track.width*Mathf.Clamp01((float)roster.Live/capacity);
            float used=track.width*Mathf.Clamp01((float)roster.Occupied/capacity);
            if(live>0) ui.Fill(new Rect(track.x,track.y,live,track.height),Mint);
            if(used>live) ui.Fill(new Rect(track.x+live,track.y,used-live,track.height),Amber);
        }

        // When even the short form cannot fit, place the reservation
        // count with Units. The ID stays above its actionable explanation.
        internal static Rect QueueHeading(Rect slot,float scale)=>
            ClearSideRule(slot,new Rect(slot.x,slot.y,slot.width,18),scale);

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

        // Pair a quieter verb with its destination, or a group name with
        // its count. The two weights share one line and one target.
        // If they cannot fit, let Fit use the entire original label.
        internal static (Rect Lead,Rect Value) CommandPair(FieldHud hud,Rect box,string label,string value,
            int size,int strong,bool centered)
        {
            const float gap=5;
            int panel=hud.Display?.ScalePercent??100;
            float Width(string word,int points,bool bold)=>Mathf.Ceil(hud.LabelWidth(word,
                FieldHud.RequestedSize(points,hud.TextSize,panel),bold));
            float left=Width(label,size,false),right=Width(value,strong,true);
            float available=box.width-gap;
            if(left+right>available)
            {
                float small=Mathf.Ceil(hud.LabelWidth(label,13,false));
                float large=Mathf.Ceil(hud.LabelWidth(value,14,true));
                if(small+large>available) return (box,default);
                left=Mathf.Clamp(available*left/(left+right),small,available-large);
                right=available-left;
            }
            float start=centered ? box.center.x-(left+gap+right)*.5f : box.x;
            var lead=new Rect(start,box.y,left,box.height);
            return (lead,new Rect(lead.xMax+gap,box.y,right,box.height));
        }

        private enum KeySurface { Single, Strip, Surrender, Locate }

        // The alert's camera action has its own inset, inside the original
        // target. Keep the keyboard/hover rail exposed. The focus sight is
        // optional, the verb and the distinction from Top alert are not.
        internal static (Rect Face,Rect Icon,Rect Text) LocateLabel(FieldHud hud,Rect slot,string label)
        {
            var face=Rect.MinMaxRect(slot.x+3,slot.y+4,slot.xMax-3,CellRule(slot,false).y-1);
            float text=Mathf.Ceil(hud.LabelWidth(label,15,true));
            const float icon=17,gap=2;
            float margin=(face.width-text-icon-gap)*.5f;
            if(margin<1) return (face,default,face);
            var sight=Center(new Vector2(face.x+margin+icon*.5f,face.center.y),icon);
            return (face,sight,new Rect(sight.xMax+gap,face.y,text,face.height));
        }

        // Keep the optional flag away from the focus bracket. It gives
        // way to larger text or the player's actual cancel key.
        internal static (Rect Flag,Rect Name) SurrenderText(FieldHud hud,Rect cell,Rect name,
            string label,bool hasKey)
        {
            if(hasKey) return (default,name);
            int size=RequestedSize(18,hud.TextSize,hud.Display?.ScalePercent??100);
            float width=Mathf.Ceil(hud.LabelWidth(label,size,false));
            const float space=22,edge=12;
            if(width+space>cell.width-2*edge) return (default,name);
            float x=name.center.x-(width+space)*.5f;
            return (new Rect(x,name.center.y-8,16,17),new Rect(x+space,name.y,width,name.height));
        }

        // The emblem is an optional reading aid. The full name, live
        // quantity and currently bound key always have first claim.
        internal static (Rect Icon,Rect Text) GroupLabel(FieldHud hud,Rect area,string label,string number)
        {
            const float icon=19,gap=3;
            float needed=Mathf.Ceil(hud.LabelWidth(label,15,false));
            if(number.Length!=0) needed+=5+Mathf.Ceil(hud.LabelWidth(number,16,true));
            if(needed+icon+gap>area.width) return (default,area);
            var mark=new Rect(area.x,area.center.y-icon*.5f,icon,icon);
            area.xMin=mark.xMax+gap;
            return (mark,area);
        }

        private void CommandKey(Rect cell,string label,string key,Action action,bool enabled=true,
            bool active=false,bool alert=false,bool secondary=false,string detail="",HudTarget? binding=null,
            bool permanent=false,KeySurface surface=KeySurface.Single,int count=-1,Sign? glyph=null)
        {
            if(cell.height<=ToolDepth && surface==KeySurface.Single) ProtectLabel(cell);
            if(!showFieldKeys && !permanent) key="";
            float keyWidth=key.Length==0 ? 0 : Mathf.Max(CompactCommands ? 14 : 25,
                ui.LabelWidth(key,15,true)+(CompactCommands ? 0 : 8));
            string number=count>=0 ? count.ToString() : "";
            string caption=count>=0 && keyWidth>0 ? label+" "+number : label;
            bool stacked=keyWidth>0 && ui.LabelWidth(caption,15,active)>cell.width-2*KeyInset(Scale)-keyWidth;
            if(stacked) keyWidth=0;
            bool twoLines=detail.Length>0 || stacked;
            var color=ui.Cell(cell,action,enabled,active,alert,binding,stacked:twoLines);
            if(surface==KeySurface.Locate && enabled && !twoLines && keyWidth==0 &&
                CompactStrip(ui,showFieldKeys) && !CompactCommands)
            {
                var locate=LocateLabel(ui,cell,label);
                ui.Fill(locate.Face,ui.Highlight(cell) ? White : CaptionInk);
                if(locate.Icon.width>0) SignAt(Sign.Focus,locate.Icon.center,locate.Icon.width,Enamel);
                ui.Fit(locate.Text,label,15,Enamel,true,TextAnchor.MiddleCenter);
                return;
            }
            bool quiet=secondary && !active && !alert && !cell.Contains(Pointer/Scale);
            // An enabled secondary action must remain distinct from the
            // disabled steel controls even against sunlit water.
            if(quiet && enabled) color=Snow;
            var (name,subtitle)=KeyText(cell,Scale,keyWidth,twoLines);
            if(glyph.HasValue && !twoLines && keyWidth==0 && CompactStrip(ui,showFieldKeys))
            {
                var group=GroupLabel(ui,name,label,number);
                if(group.Icon.width>0)
                {
                    SignAt(glyph.Value,group.Icon.center,group.Icon.width,enabled ? CaptionInk : Steel);
                    name=group.Text;
                }
            }
            if(twoLines)
                ui.Fit(subtitle,detail.Length==0 ? key : detail,15,color,align:TextAnchor.MiddleCenter);
            if(count>=0 && !twoLines)
            {
                var pair=CommandPair(ui,name,label,number,17,19,true);
                if(pair.Value.width>0)
                {
                    ui.Fit(pair.Lead,label,17,color);
                    ui.Fit(pair.Value,number,19,enabled ? Snow : Steel,true);
                }
                else ui.Fit(name,keyWidth>0 ? caption : label+" "+number,18,color,align:TextAnchor.MiddleCenter,minimum:10);
            }
            else
            {
                if(surface==KeySurface.Surrender)
                {
                    var sign=SurrenderText(ui,cell,name,label,key.Length!=0);
                    if(sign.Flag.width>0)
                    {
                        float x=sign.Flag.x,y=sign.Flag.y;
                        ui.Fill(new Rect(x,y,2,sign.Flag.height),CaptionInk);
                        ui.Fill(new Rect(x+2,y,11,9),Snow);
                        ui.Fill(new Rect(x+13,y+2,3,7),CaptionInk);
                        name=sign.Name;
                    }
                }
                ui.Fit(name,caption,secondary && !active ? 16 : 18,color,active,TextAnchor.MiddleCenter);
            }
            if(keyWidth>0) KeyStamp(new Rect(name.xMax,cell.y,keyWidth,cell.height),key,
                enabled ? Snow : Steel);
        }
    }
}
