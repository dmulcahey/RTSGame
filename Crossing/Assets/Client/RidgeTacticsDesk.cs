#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using static Crossing.FieldHud;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        private bool tacticsOpen;
        private int supplyTarget=-1, terrainTarget=-1;

        private void ToggleTactics()
        {
            if(!CanCommand) return;
            campusOpen=false;tacticsOpen=!tacticsOpen;
            crossingsOpen=ordersOpen=utilitiesOpen=rosterOpen=clean=dragging=false;
            painted=Sheet.None;
        }

        private static bool CanRestore(DuelView v,Wreck w)
        {
            if(!w.Reusable || v.Stock<RidgeGrid.CaptureCost(v.Config.Price(w.Kind),v.Config) ||
                v.Rare<RidgeGrid.CaptureCost(v.Config.RareCost(w.Kind),v.Config)) return false;
            return Array.Exists(v.Units,c=>c.Seat==v.Seat && c.BuildTicks==0 &&
                RidgeStanding.Producer(c.Kind) && RidgeAdvance.CanTrain(v,c.Kind,w.Kind));
        }
        private static bool CanEquip(DuelView v,Contact w,Contact? c)
        {
            if(w.Kind!=Hull.Worker || w.Cargo!=0 || c==null || c.Seat!=v.Seat ||
               c.BuildTicks!=0 || c.Health<=0 || c.Id==w.ResupplyId) return false;
            if(RidgeStanding.Producer(c.Kind))
                return w.AmmoPack>0 && c.AmmoPack<RidgeConfig.MagazineLimit && c.GridHeld==0;
            return c.Kind==Hull.Heavy && c.Rounds<v.Config.Magazine && c.State!=Work.Move &&
                !Array.Exists(v.Units,q=>q.Seat==v.Seat && q.ResupplyId==c.Id) &&
                (w.AmmoPack>0 || v.Stock>=v.Config.PackCost ||
                    Array.Exists(v.Units,q=>q.Seat==v.Seat && RidgeStanding.Producer(q.Kind) && q.AmmoPack>0));
        }
        private static bool CanClear(DuelView v,Contact u,int id)
        {
            if((uint)id>=v.Features.Length || !v.Features[id].Seen || v.Features[id].Health==0 ||
                !RidgeStats.Mobile(u.Kind) || u.State!=Work.Idle || u.Damage<=0 ||
                u.Kind==Hull.Heavy && u.Rounds==0 || id==RidgeFeature.Service(v.Seat)) return false;
            var p=RidgeFeature.Point(v.Layout,id,u.X,u.Y);
            long x=u.X-p.X,y=u.Y-p.Y;
            return x*x+y*y<=(long)u.Reach*u.Reach && v.Layout.FireLine(u.X,u.Y,p.X,p.Y);
        }
        private static bool TacticalValid(DuelView v,Contact u,Directive d)
        {
            if(u.Seat!=v.Seat || u.Id!=d.Unit || u.Health<=0 || u.BuildTicks>0 ||
                !RidgeStanding.Valid(d.Action,u.Id,d.X,d.Y)) return false;
            return d.Action switch
            {
                Maneuver.Face=>u.Kind==Hull.Heavy && u.State==Work.Idle &&
                    RidgeTactics.CanFace(v.Layout,u.X,u.Y,d.X,d.Y),
                Maneuver.Signal=>u.Kind==Hull.Scout && u.State==Work.Idle && u.Jamming!=(d.X!=0),
                Maneuver.Resupply=>CanEquip(v,u,RidgeSelection.Find(v,d.X)),
                Maneuver.ClearSite=>CanClear(v,u,d.X),
                _=>false
            };
        }
        private void FieldCommand(Directive d)
        {
            if(!CanCommand || !tacticsOpen || view==null || !selected.Contains(d.Unit)) return;
            var actor=RidgeSelection.Find(view,d.Unit);
            if(actor==null || !TacticalValid(view,actor,d)) { Acknowledge("Order unavailable. Check position and supplies.");return; }
            if(Send(d)) Acknowledge(planning?"Tactical order added.":"Order sent. Check the crew response.");
        }

        private static readonly string[] Compass={"N","NE","E","SE","S","SW","W","NW"};
        private static string ArmourDirection(Contact u)
        {
            int dir=Mathf.RoundToInt(Mathf.Atan2(u.FaceX,-u.FaceY)*4/Mathf.PI);
            return Compass[(dir+8)%8];
        }
        private void TacticalPanel(DuelView v)
        {
            if(rosterOpen || ordersOpen || utilitiesOpen || crossingsOpen || !CanCommand) return;
            var cfg=v.Config;
            int stage=RidgeTactics.Phase(cfg,v.Tick),light=RidgeTactics.Light(cfg,v.Tick);
            int remains=cfg.WeatherTicks==0?0:cfg.WeatherTicks-v.Tick%cfg.WeatherTicks;
            string sky=RidgeTactics.Sky(stage);
            string next=remains>0 && remains<=Duel.Rate*15?
                $" → {RidgeTactics.Sky((stage+1)%4)} {(remains+Duel.Rate-1)/Duel.Rate}s":"";
            ui.Button(new Rect(448,119,352,33),$"{(tacticsOpen?"Hide tactics":"Tactics")}   T    {sky} {light}%{(tacticsOpen?"":next)}",
                ToggleTactics,active:tacticsOpen,size:15);
            if(!tacticsOpen) return;
            Contact? actor=null;
            foreach(var c in v.Units)
                if(c.Seat==v.Seat && selected.Contains(c.Id) && RidgeStats.Mobile(c.Kind))
                {
                    if(actor!=null){ actor=null;break; }
                    actor=c;
                }
            ui.Card(new Rect(16,161,566,425));
            void Line(int y,string t,Color col,int size=16,bool strong=false)=>
                ui.Text(new Rect(31,y,536,26),t,size,col,strong);
            Line(170,$"{sky}   ·   {light}% sight    ·    downhill up to +{cfg.HighSight}%    ·    edge −{cfg.CoverGuard}%",White,16,true);
            Line(198, cfg.WeatherTicks==0?"Clear daylight fixed in Admin":
                $"Next  {RidgeTactics.Sky((stage+1)%4)}   ·   {(remains+Duel.Rate-1)/Duel.Rate}s    ·    weapon range unchanged",Quiet);
            if(actor==null)
            {
                Line(248,"Select one mobile unit to give field orders.",White,18,true);
                Line(295,"Heavy     Face its armour toward an approach.",Quiet);
                Line(330,"Worker   Bring ammunition or return a paid pack.",Quiet);
                Line(365,"Scout      Hide at a wooded edge, scan or jam.",Quiet);
                Line(400,"Gun         Strip a nearby screen or cut a civil relay.",Quiet);
                Line(460,"Use U at a wreck to strip scrap or rebuild the chassis.",Mint,15);
                return;
            }
            Contact u=actor;
            int actorId=u.Id;
            Line(232,$"#{u.Id}    {RidgeTitle(u.Kind,v.Own)}   ·   {v.Layout.Grade(u.X,u.Y)/1000f:0.0} m elevation   ·   {RidgeAdvance.Sight(v,u.Kind)/1000f:0.#} m level sight",Mint,17,true);
            if(u.Kind==Hull.Heavy)
            {
                Line(265,$"Facing {ArmourDirection(u)}    ·   {u.Rounds}/{cfg.Magazine} rounds    ·    front −{cfg.FrontalGuard}%    rear +{cfg.FlankExposure}%",White);
                for(int i=0;i<8;i++)
                {
                    float angle=i*Mathf.PI/4;
                    var dir=new Directive(Maneuver.Face,u.Id,u.X+Mathf.RoundToInt(1200*Mathf.Sin(angle)),u.Y-Mathf.RoundToInt(1200*Mathf.Cos(angle)));
                    ui.Button(new Rect(31+i*67,302,62,38),Compass[i],()=>FieldCommand(dir),enabled:TacticalValid(v,u,dir),
                        active:ArmourDirection(u)==Compass[i],size:15);
                }
                Line(355,u.Rounds==0?"Empty. Stop here, then select a worker and open T.":
                    "Stop to face. Travel turns the hull. Firing leaves it fixed.",u.Rounds==0?Amber:Quiet);
                Line(383,"Compass uses map north. Each protected arc spans 90°.",Quiet,15);
            }
            else if(u.Kind==Hull.Worker)
            {
                var targets=new List<Contact>();
                foreach(var c in v.Units)
                    if(c.Seat==v.Seat && c.BuildTicks==0 &&
                       (c.Kind==Hull.Heavy && c.Rounds<cfg.Magazine || u.AmmoPack>0 && RidgeStanding.Producer(c.Kind))) targets.Add(c);
                Line(264,$"Carrying {u.AmmoPack} rounds   ·   full pack {cfg.PackCost} alloy   ·   stores first",White);
                if(targets.Count>0)
                {
                    int index=Math.Max(0,targets.FindIndex(c=>c.Id==supplyTarget));
                    var recipient=targets[index]; supplyTarget=recipient.Id;
                    int after=targets[(index+1)%targets.Count].Id;
                    bool heavy=recipient.Kind==Hull.Heavy;
                    var order=new Directive(Maneuver.Resupply,u.Id,recipient.Id);
                    Line(297,$"#{recipient.Id}   {recipient.Kind}   ·   "+(heavy?$"{recipient.Rounds}/{cfg.Magazine} rounds":$"{recipient.AmmoPack} stored"),Mint);
                    ui.Button(new Rect(31,332,175,37),"Next receiver",()=>supplyTarget=after,enabled:targets.Count>1,size:15);
                    ui.Button(new Rect(214,332,350,37),heavy?"Deliver ammunition":"Return pack to stores",()=>FieldCommand(order),
                        enabled:TacticalValid(v,u,order),size:15);
                }
                else Line(305,"No Heavy needs ammunition.",Quiet);
                Line(384,u.ResupplyId>0?$"Serving #{u.ResupplyId}. Stop keeps collected rounds.":"Unload ore first. The receiving Heavy must stop.",Quiet,15);
                Line(431,"Standing orders   O    Assign Service for local resupply.",White,16,true);
                Line(467,"After collection the pack travels with its worker.",Quiet);
                Line(497,"Stop and bring leftovers back to a powered producer.",Quiet);
                Line(528,"Use U at a visible wreck for rebuilding or scrap.",Quiet);
                return;
            }
            else if(u.Kind==Hull.Scout)
            {
                var d=new Directive(Maneuver.Signal,u.Id,u.Jamming?0:1);
                Line(267,u.Jamming?"Broadcasting   ·   concealment and scan offline":u.Concealed?"Hidden in cover unless detected":"Exposed   ·   stop near a wooded outcrop",White);
                ui.Button(new Rect(31,301,298,39),u.Jamming?"Return to listening":"Jam opposing scans",()=>FieldCommand(d),active:u.Jamming,enabled:TacticalValid(v,u,d));
                Line(354,$"Close {cfg.CloseDetect/1000f:0.#} m   ·   scan {cfg.ScanRadius/1000f:0.#} m   ·   jam {cfg.JamRadius/1000f:0.#} m",Mint);
                Line(391,"A stationary scout detects concealed scouts in sight.",White);
                Line(422,"A jammer suppresses long scans on both banks.",Quiet);
                Line(451,"No signal passes through a ridge. Movement ends jamming.",Quiet,15);
                Line(484,$"Stop within {cfg.EdgeDepth/1000f:0.#} m of an intact wooded edge to hide.",Quiet);
                Line(518,"An exposed unit can still go unseen in fog.",Quiet);
                return;
            }
            else
            {
                Line(270,$"Shot {u.Damage}    ·    reach {u.Reach/1000f:0.#} m    ·    {u.Fire}",White);
                Line(309,"The near wooded edge protects against fire from its side.",Quiet);
                Line(344,"Flank the screen or approach with a gun and clear it.",Quiet);
            }
            var options=new List<int>();
            for(int id=0;id<v.Features.Length;id++)
                if(CanClear(v,u,id)) options.Add(id);
            int total=options.Count;
            int at=Math.Max(0,options.IndexOf(terrainTarget));
            int choice=total==0?-1:options[at], following=total==0?-1:options[(at+1)%total];
            if(choice<0)
            {
                Line(443,"No hostile relay or wooded edge in range.",Quiet);
                Line(479,"Stop an armed unit close to the outside of the rock.",Quiet);
            }
            else
            {
                terrainTarget=choice;
                var p=RidgeFeature.Point(v.Layout,choice,u.X,u.Y);
                float dist=Vector2.Distance(new Vector2(p.X,p.Y),new Vector2(u.X,u.Y))*.001f;
                string item=RidgeFeature.Relay(choice)?"Civil relay":RidgeFeature.IsGrove(choice)?"Blocking grove":"Tree screen";
                Line(438,$"{item} #{choice+1}   ·   {dist:0.0} m   ·   {v.Features[choice].Health} HP",White,17,true);
                ui.Button(new Rect(31,474,168,37),"Next site",()=>terrainTarget=following,enabled:total>1,size:15);
                var d=new Directive(Maneuver.ClearSite,actorId,choice);
                ui.Button(new Rect(208,474,352,37),u.AimSite==choice?"Firing   ·   Stop to cancel":"Attack "+item.ToLowerInvariant(),()=>FieldCommand(d),
                    active:u.AimSite==choice,enabled:u.AimSite!=choice,size:15);
            }
            Line(533,v.Layout.Wilds?"Clear a blocking grove to pass. Rock under tree screens stays solid.":
                "Trees hide scouts. Relays watch the bank. Rock stays solid.",Quiet,15);
        }
    }
}
