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
        private const float CommandHeight=120, SelectionWidth=332, ActionWidth=800;
        private static readonly Rect FirstOrderArea=new Rect(736,76,442,37);
        private Rect SelectionArea=>new Rect(FieldMargin,ui.H-FieldMargin-CommandHeight,SelectionWidth,CommandHeight);
        private Rect ActionArea=>new Rect((ui.W-1440)*.5f+360,SelectionArea.y,ActionWidth,CommandHeight);
        private enum CommandTool { Orders, Roster, Services, Crossings, Tactics, Works, Operations }
        private static readonly int[] ToolEdges={16,97,173,270,378,502,622,728};
        private static Rect ToolArea(CommandTool tool)
        {
            int i=(int)tool;
            return new Rect(ToolEdges[i],73,ToolEdges[i+1]-ToolEdges[i],42);
        }

        // Small line symbols use the same pixel-snapped strokes as the survey.
        // Each retains a text name and a keyboard cue independently of colour.
        private void ToolMark(CommandTool tool,Vector2 p,Color ink)
        {
            void Bar(int x,int y,int w,int h)=>ui.Fill(new Rect(p.x+x,p.y+y,w,h),ink);
            void Stroke(int x,int y,int u,int v)=>Line(p+new Vector2(x,y),p+new Vector2(u,v),ink,1.6f);
            switch(tool)
            {
                case CommandTool.Orders:
                    Bar(-7,-8,2,16);
                    Bar(-5,-8,9,2);
                    Stroke(4,-7,8,-4);
                    Stroke(8,-4,4,0);
                    Bar(-5,-1,9,2);
                    break;
                case CommandTool.Roster:
                    for(int i=-5;i<=5;i+=5)
                    {
                        Bar(-7,i-1,2,2);
                        Bar(-2,i-1,10,2);
                    }
                    break;
                case CommandTool.Services:
                    Stroke(-8,0,0,-7);
                    Stroke(0,-7,8,0);
                    Bar(-6,0,2,7);
                    Bar(4,0,2,7);
                    Bar(-1,-1,2,7);
                    Bar(-3,1,6,2);
                    break;
                case CommandTool.Crossings:
                    Bar(-8,0,16,2);
                    Bar(-6,-6,2,13);
                    Bar(4,-6,2,13);
                    Stroke(-5,-5,0,-2);
                    Stroke(0,-2,5,-5);
                    break;
                case CommandTool.Tactics:
                    Bar(-1,-8,2,5);
                    Bar(-1,3,2,5);
                    Bar(-8,-1,5,2);
                    Bar(3,-1,5,2);
                    Bar(-1,-1,2,2);
                    break;
                case CommandTool.Works:
                    Bar(-7,-7,2,14);
                    Bar(-7,5,15,2);
                    Bar(6,-1,2,8);
                    Stroke(-6,0,0,-4);
                    Bar(-1,-4,2,5);
                    Stroke(0,0,7,-3);
                    break;
                case CommandTool.Operations:
                    Bar(-8,-6,16,2);
                    Bar(-8,4,16,2);
                    Bar(-4,-8,3,6);
                    Bar(2,2,3,6);
                    break;
            }
        }

        private bool QuietTools=>!showFieldKeys && !ordersOpen && !rosterOpen && !utilitiesOpen &&
            !crossingsOpen && !tacticsOpen && !campusOpen && !operationsOpen && !planning && !placement.HasValue;

        // Below this scale even a 12-point label reaches FieldHud's eight-pixel floor.
        private bool CompactCommands=>Scale<2f/3f;

        private void CommandLine(Rect box,string text,int size,Color color,bool bold=false,string compact="")
        {
            if(compact.Length>0 && ui.LabelWidth(text,size,bold)>box.width) text=compact;
            ui.Text(box,text,size,color,bold);
        }

        private void CommandTab(CommandTool tool,string key,string label,Action activate,
            bool open,string detail="",bool warning=false)
        {
            var area=ToolArea(tool);
            var binding=new HudTarget((int)tool,open ? 1 : 0);
            bool compact=CompactCommands;
            if(key.Length>1)
            {
                // Named keys such as Space and PgDn need the width of the
                // whole line. Preserve an active hold or other status below.
                ui.Fill(area,Slate);
                if(tool!=CommandTool.Orders) Divider(area);
                Color ink=ui.Cell(area,activate,current:open,warning:warning,binding:binding);
                var head=new Rect(area.x+1,area.y+1,area.width-2,20);
                string both=label+"  "+key;
                bool statusHere=detail.Length>0;
                ui.Fit(head,statusHere && ui.LabelWidth(both,12,true)<=head.width ? both : label,14,ink,true,
                    TextAnchor.MiddleCenter,minimum:12);
                ui.Fit(new Rect(head.x,area.y+21,head.width,20),statusHere ? detail : key,14,
                    warning ? Amber : statusHere ? Quiet : Mint,align:TextAnchor.MiddleCenter,minimum:12);
                return;
            }
            void CompactTitle(Rect row,Color name,Color hint)
            {
                // At 640 px the regular title needs 40 px and the key needs six.
                const float keyWidth=14;
                ui.Fit(new Rect(row.x,row.y,row.width-keyWidth,row.height),
                    label,14,name,align:TextAnchor.MiddleCenter);
                ui.Text(new Rect(row.xMax-keyWidth,row.y,keyWidth,row.height),key,13,
                    hint,true,TextAnchor.MiddleCenter,true);
            }
            if(QuietTools && !open && !warning && detail.Length==0)
            {
                // Leave real gaps above and below. The active panel, key
                // guide and all alerts still use the full two-line controls.
                var button=new Rect(area.x+1,area.y+5,area.width-2,area.height-10);
                ui.Fill(button,Slate);
                var ink=ui.Cell(button,activate,binding:binding);
                bool over=button.Contains(Pointer/Scale);
                if(compact)
                {
                    CompactTitle(button,over ? ink : White,over ? White : Quiet);
                    return;
                }
                ui.Fit(new Rect(button.x+3,button.y,button.width-26,button.height),
                    label,14,over ? ink : White,align:TextAnchor.MiddleCenter,minimum:12);
                ui.Text(new Rect(button.xMax-25,button.y,22,button.height),key,13,
                    over ? White : Quiet,true,TextAnchor.MiddleCenter,true);
                return;
            }
            ui.Fill(area,Slate);
            if(tool!=CommandTool.Orders) Divider(area);
            Color title=ui.Cell(area,activate,current:open,warning:warning,binding:binding);
            // Never squeeze a glyph, its name and its hotkey into 88 points.
            // Keep the name present when a hazard needs the second line.
            float x=area.center.x, y=area.y+11;
            bool status=detail.Length>0;
            if(compact && status)
            {
                CompactTitle(new Rect(area.x+1,y-10,area.width-2,20),title,open ? White : Mint);
                ui.Fit(new Rect(area.x+1,area.y+20,area.width-2,19),detail,14,
                    warning ? Amber : Quiet,align:TextAnchor.MiddleCenter,minimum:12);
                return;
            }
            if(!status || area.width>=135)
                ToolMark(tool,new Vector2(x-(status?53:13),y),open || warning ? title : Quiet);
            if(status)
                ui.Fit(new Rect(x-47,y-10,76,20),label,14,title,true,TextAnchor.MiddleCenter,minimum:12);
            var cue=new Rect(x+(status?27:4),y-10,18,20);
            ui.Text(cue,key,14,open ? White : Mint,true,TextAnchor.MiddleCenter,true);
            ui.Fit(new Rect(area.x+4,area.y+20,area.width-8,19),status ? detail : label,14,
                status ? warning ? Amber : Quiet : title,align:TextAnchor.MiddleCenter,minimum:12);
        }

        // Guide 1.0 CU-W01 arcades and FS-W01 folded vanes. These are
        // identifiers for a faction, distinct from the seat's map colour.
        private void FactionMark(Vector2 p,Side side)
        {
            Color tint=side==Side.FarShore ? Amber : new Color(.56f,.81f,1);
            void Stroke(float x,float y,float u,float v)=>Line(p+new Vector2(x,y),p+new Vector2(u,v),tint,2);
            if(side==Side.FarShore)
            {
                Stroke(-11,6,-12,-4);
                Stroke(-12,-4,0,8);
                Stroke(-7,-9,0,8);
                Stroke(0,-11,0,8);
                Stroke(7,-9,0,8);
                Stroke(12,-4,0,8);
                Stroke(11,6,12,-4);
            }
            else
            {
                for(int row=0;row<2;row++)
                {
                    float r=row==0 ? 11 : 6;
                    Stroke(-r,9,-r,0);
                    Stroke(-r,0,-r*.55f,-r*.75f);
                    Stroke(-r*.55f,-r*.75f,r*.55f,-r*.75f);
                    Stroke(r*.55f,-r*.75f,r,0);
                    Stroke(r,0,r,9);
                }
            }
        }

        private enum StockMark { Alloy, Rare, Force, Queue }

        private void StockSymbol(StockMark mark,Vector2 p,Color tint)
        {
            void Bar(int x,int y,int w,int h)=>ui.Fill(new Rect(p.x+x,p.y+y,w,h),tint);
            switch(mark)
            {
                case StockMark.Alloy:
                    Bar(-4,-6,9,5);
                    Bar(-10,1,9,5);
                    Bar(1,1,9,5);
                    break;
                case StockMark.Rare:
                    for(int sign=-1;sign<=1;sign+=2)
                    {
                        Line(p+new Vector2(0,-9),p+new Vector2(7*sign,0),tint,2);
                        Line(p+new Vector2(7*sign,0),p+new Vector2(0,9),tint,2);
                    }
                    Bar(-1,-3,2,6);
                    break;
                case StockMark.Force:
                    Bar(-2,-8,5,5);
                    Bar(-9,-1,5,5);
                    Bar(5,-1,5,5);
                    Bar(-2,3,5,5);
                    break;
                case StockMark.Queue:
                    Bar(-7,-6,15,2);
                    Bar(-7,-1,11,2);
                    Bar(-7,4,7,2);
                    break;
            }
        }

        private void StockValue(Rect area,StockMark icon,string label,string value,Color tint)
        {
            StockSymbol(icon,new Vector2(area.x+21,area.center.y),tint);
            ui.Text(new Rect(area.x+38,area.y+3,area.width-40,18),label,14,Quiet);
            ui.Fit(new Rect(area.x+38,area.y+19,area.width-43,30),value,22,tint,true);
        }

        private static string StockAmount(int paid,int fraction)=>
            fraction==0 ? paid.ToString() : $"{paid}.{fraction:00}";

        private void Divider(Rect cell)=>ui.Fill(new Rect(cell.x,cell.y+7,1,cell.height-14),Rule);

        private void CommandKey(Rect cell,string label,string key,Action action,bool enabled=true,
            bool active=false,bool alert=false,bool secondary=false,string detail="",HudTarget? binding=null)
        {
            var color=ui.Cell(cell,action,enabled,active,alert,binding);
            bool quiet=secondary && !active && !alert && !cell.Contains(Pointer/Scale);
            if(quiet) color=Quiet;
            float keyWidth=key.Length==0 ? 0 : CompactCommands ? ui.LabelWidth(key,13,true,true) : key.Length*9+13;
            float inset=CompactCommands ? 1 : 4;
            var name=new Rect(cell.x+inset,cell.y,cell.width-2*inset-keyWidth,cell.height);
            if(detail.Length>0)
            {
                name.height*=.5f;
                ui.Fit(new Rect(name.x,name.yMax,name.width,name.height),detail,14,color,
                    align:TextAnchor.MiddleCenter);
            }
            ui.Fit(name,label,15,color,active,TextAnchor.MiddleCenter);
            if(keyWidth>0)
                ui.Text(new Rect(name.xMax,cell.y,keyWidth-inset*.5f,cell.height),key,13,
                    enabled && !quiet ? Mint : Quiet,true,TextAnchor.MiddleCenter,true);
        }
    }
}
