#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using static Crossing.FieldHud;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        private Texture2D? terrain;
        private Arena drawn;
        private (int X,int Y)[] relays = Array.Empty<(int,int)>();
        private static readonly Color Coral = new Color(.99f,.49f,.36f);

        private void MakeChart()
        {
            if (terrain) Destroy(terrain);
            terrain = new Texture2D(500,300,TextureFormat.RGBA32,false);
            Color32[] pixels = new Color32[500*300];
            var low = new Color(.065f,.19f,.215f);
            var high = new Color(.18f,.355f,.38f);
            for (int y=0; y<300; y++)
            for (int x=0; x<500; x++)
            {
                float h = .7f*Mathf.PerlinNoise(x*.016f,y*.016f) + .3f*Mathf.PerlinNoise(x*.05f,y*.05f);
                var c = Color.Lerp(low,high,h);
                if (h*13 % 1 < .09f) c *= 1.19f;
                if (x%25 == 0 || y%25 == 0) c *= 1.17f;
                if (Battlefield.Blocked(map,2*x,2*y))
                    c = (x+y)%9 == 0 ? Blue : Ink;
                c.a = 1;
                pixels[(299-y)*500+x] = c;
            }
            terrain.SetPixels32(pixels);
            terrain.Apply(false,true);
            drawn = map;
            relays = Battlefield.Sites(map);
        }

        private static Rect Center(Vector2 p, float size) =>
            new Rect(p.x-size/2,p.y-size/2,size,size);

        private void Line(Vector2 p, Vector2 q, Color color, float width = 1)
        {
            var old = GUI.matrix;
            Vector2 d = q-p;
            GUIUtility.RotateAroundPivot(Mathf.Atan2(d.y,d.x)*Mathf.Rad2Deg, p*Scale);
            ui.Fill(new Rect(p.x,p.y-width*.5f,d.magnitude,width),color);
            GUI.matrix = old;
        }

        private readonly List<Rect> healthBars = new List<Rect>();
        private void Meter(Rect bar,Contact u,Color color)
        {
            ui.Fill(new Rect(bar.x-1,bar.y-1,bar.width+2,bar.height+2),Ink);
            bar.width *= u.Health/(float)u.Maximum;
            ui.Fill(bar,color);
        }

        private void DrawMap(Rect area, DuelView? state)
        {
            if (!terrain) return;
            ui.Edge(area,Hair);
            if (state == null)
            {
                Rect miniature=new Rect(area.xMax-222,area.yMax-141,205,123);
                GUI.DrawTexture(ui.Actual(miniature),terrain!);
                ui.Edge(miniature,Hair);
                foreach(var site in relays)
                    ui.Fill(Center(miniature.position + new Vector2(site.X,site.Y)*.205f,5),Mint);
                return;
            }
            Vector2 origin = area.position;
            for (int i=0; i<relays.Length; i++)
            {
                var site = relays[i];
                var pos = origin + new Vector2(site.X,site.Y);
                int owner = state.Owners[i];
                var color = owner < 0 ? Quiet : owner == state!.Seat ? Mint : Coral;
                // Keep the capture area open so that a parked unit stays visible.
                for (int n=0;n<16;n++)
                {
                    float angle = n*Mathf.PI/8;
                    Vector2 mark = pos + new Vector2(Mathf.Cos(angle),Mathf.Sin(angle))*Duel.CaptureRadius;
                    ui.Fill(Center(mark,2),color);
                }
                pos.y += site.Y < 76 ? 39 : -39;
                var old = GUI.matrix;
                GUIUtility.RotateAroundPivot(45,pos*Scale);
                ui.Fill(Center(pos,21),Ink);
                ui.Edge(Center(pos,21),color,2);
                GUI.matrix = old;
                ui.Text(Center(pos,21),((char)('A'+i)).ToString(),13,color,true,TextAnchor.MiddleCenter);
            }
            foreach (var u in state.Units)
            {
                var p = origin + new Vector2(u.X,u.Y);
                if (selected.Contains(u.Id) && (u.X != u.TargetX || u.Y != u.TargetY))
                {
                    Vector2 q = origin + new Vector2(u.TargetX,u.TargetY);
                    ui.Edge(Center(q,9),Mint);
                    Line(p,q,Hair);
                }
                if (u.FiringAt >= 0)
                {
                    var t = Array.Find(state.Units, c => c.Id == u.FiringAt);
                    if (t != null)
                        Line(p,origin+new Vector2(t.X,t.Y),state.Tick%8<3 ? Amber : Hair,2);
                }
            }
            foreach (var u in state.Units)
            {
                var p = origin + new Vector2(u.X,u.Y);
                Color color = u.Seat == state.Seat ? Mint : Coral;
                int size = u.Kind == Hull.Base ? 38 : u.Kind == Hull.Heavy ? 21 : 16;
                float edge = size*.65f;
                // Separate the ownership mark at ground level from the health bar.
                ui.Fill(new Rect(p.x-edge,p.y+edge,edge*2,3),color);
                if (selected.Contains(u.Id)) ui.Edge(Center(p,edge*2+6),White,1.5f);
            }
            healthBars.Clear();
            foreach (var u in state.Units)
            {
                var p = origin + new Vector2(u.X,u.Y);
                bool own=u.Seat==state.Seat;
                Color color=own ? Mint : Coral;
                if (u.Kind == Hull.Base)
                {
                    float left = area.x + (own ? 465 : 738);
                    var header=new Rect(left,area.y-55,250,42);
                    ui.Text(header,(own ? "Your base" : "Enemy base") + $"    {u.Health} / {u.Maximum}",17,color,true);
                    Meter(new Rect(left,area.y-16,240,5),u,color);
                    continue;
                }
                if (u.Health == u.Maximum) continue;
                var bar=new Rect(Mathf.Clamp(p.x-10,area.x,area.xMax-20),
                    Mathf.Clamp(p.y-22,area.y+3,area.yMax-6),20,4);
                for(int n=0;n<10 && healthBars.Exists(r=>r.Overlaps(bar));n++)
                    bar.y = bar.y<area.y+11 ? p.y+19 : bar.y-7;
                healthBars.Add(bar);
                Meter(bar,u,color);
            }
            if (dragging) ui.Drag(Box((origin+start)*Scale,Pointer));
            ui.Label(area.x+16,area.y+12,"YOUR UNITS",Mint);
            ui.Label(area.x+134,area.y+12,"CONTACTS",Coral);
        }
    }
}
