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
        private readonly List<(long Distance,int Id)> woodlots=new List<(long,int)>();
        private int woodWorker,woodChoice=-1,woodIndex,woodJob=-1;
        private RidgeFellOffer woodOffer;

        private void ToggleTactics()
        {
            if(!CanCommand) return;
            campusOpen=false;tacticsOpen=!tacticsOpen;
            woodWorker=0;
            crossingsOpen=ordersOpen=utilitiesOpen=rosterOpen=clean=dragging=false;
            painted=Sheet.None;
        }

        private static bool CanEquip(DuelView v,Contact w,Contact? c)
        {
            if(w.Kind!=Hull.Worker || w.Cargo!=0 || c==null || c.Seat!=v.Seat ||
               c.BuildTicks!=0 || c.Health<=0 || c.Id==w.ResupplyId) return false;
            if(RidgeStanding.Producer(c.Kind))
                return w.AmmoPack>0 && c.AmmoPack<RidgeConfig.MagazineLimit && c.GridHeld==0;
            return c.Kind==Hull.Heavy && c.Rounds<v.Config.Magazine && c.State!=Work.Move &&
                !v.Units.Exists(q=>q.Seat==v.Seat && q.ResupplyId==c.Id) &&
                (w.AmmoPack>0 || v.Stock>=v.Config.PackCost ||
                    v.Units.Exists(q=>q.Seat==v.Seat && RidgeStanding.Producer(q.Kind) && q.AmmoPack>0));
        }
        private static bool CanClear(DuelView v,Contact u,int id)
        {
            if((uint)id>=v.Features.Length || !v.Features[id].Seen || v.Features[id].Health==0 ||
                !RidgeStats.Mobile(u.Kind) || u.State!=Work.Idle || u.Damage<=0 ||
                u.Kind==Hull.Heavy && u.Rounds==0 || id==RidgeFeature.Service(v.BankOf(v.Seat))) return false;
            var p=RidgeFeature.Point(v.Layout,id,u.X,u.Y);
            if (v.Layout.WorldScale) return RidgeTargeting.Within(v.Layout,u,p.X,p.Y,u.Reach);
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
                Maneuver.ClearSite=>u.Kind==Hull.Worker ?
                    RidgeFelling.Preview(v,u.Id,d.X).Allowed : CanClear(v,u,d.X),
                _=>false
            };
        }
        private void FieldCommand(Directive d)
        {
            if(!CanCommand || !tacticsOpen || view==null || !selected.Contains(d.Unit)) return;
            var actor=RidgeSelection.Find(view,d.Unit);
            if(actor==null || !TacticalValid(view,actor,d)) { Acknowledge("Order unavailable. Check position and supplies.");return; }
            if(SendField(d)) Acknowledge(d.Action==Maneuver.ClearSite && actor.Kind==Hull.Worker ?
                $"Clearing requested   ·   Worker #{d.Unit}   ·   Woodlot #{d.X+1}" :
                planning?"Tactical order added.":"Order sent. Check the crew response.");
        }

        private Contact? TacticalActor(DuelView v)
        {
            Contact? actor=null;
            foreach(var c in v.Units)
                if(c.Seat==v.Seat && c.Health>0 && selected.Contains(c.Id) && RidgeStats.Mobile(c.Kind))
                {
                    if(actor!=null) return null;
                    actor=c;
                }
            return actor;
        }

        // The panel and the ground outline consume one current, seat-filtered
        // quote. Only the selected woodlot needs a route and a work face.
        private void DrawFellingPreview(DuelView v)
        {
            woodlots.Clear();
            if(!tacticsOpen || !CanCommand || !v.Layout.Wilds) return;
            var u=TacticalActor(v);
            if(u==null || u.Kind!=Hull.Worker) { woodWorker=0; return; }
            int job=u.State==Work.Fell ? u.AimSite : -1;
            if(woodWorker!=u.Id || job!=woodJob) woodChoice=job;
            woodWorker=u.Id;
            woodJob=job;
            if(u.State==Work.Fell && !RidgeFelling.Visible(v,job)) return;
            for(int id=RidgeFeature.Fixed;id<v.Features.Length;id++)
                if(RidgeFelling.Visible(v,id))
                    woodlots.Add((RidgeOrders.GroveDistance2(v,u,id),id));
            if(woodlots.Count==0) { woodChoice=-1; return; }
            woodlots.Sort();
            woodIndex=Math.Max(0,woodlots.FindIndex(t=>t.Id==woodChoice));
            woodChoice=woodlots[woodIndex].Id;
            woodOffer=RidgeFelling.Preview(v,u.Id,woodChoice);
            var scene=ridge;
            if(scene==null) return;
            DrawWoodlot(scene,v.Layout,woodChoice,woodOffer.Allowed ? Mint : Amber);
            if(!woodOffer.Allowed ||
                !ui.Project(scene.Lens,scene.Ground(woodOffer.X,woodOffer.Y),out var point) ||
                !ridgePins.OnField(Center(point,10))) return;
            ui.Fill(Center(point,10),Ink);
            ui.Fill(Center(point,6),Mint);
            RidgeTag(null,0,point,10,$"Cut #{woodChoice+1}",76,Mint,true);
        }

        // The public work faces already omit seams inside the stand. Use
        // exactly those edges for the single selectable woodlot outline.
        private void DrawWoodlot(RidgeField scene,RidgeMap map,int id,Color tint)
        {
            if(!map.Estuary)
            {
                var g=RidgeFeature.Woodlot(map,id);
                DrawSiteFootprint(new RidgeSite(id,RidgeFeature.Bank(id),default,g.X,g.Y,g.Width,g.Depth),tint);
                return;
            }
            var lens=scene.Lens;
            Vector3 Pixel(int x,int y)=>lens.WorldToScreenPoint(scene.Ground(x,y));
            foreach(var face in map.GroveLips(id))
                DrawSiteStroke(Pixel(face.L,face.T),Pixel(face.R,face.B),lens.nearClipPlane,tint);
        }

        private void FellingControls(DuelView v,Contact u)
        {
            void Row(int y,string line,Color color,bool bold=false) =>
                ui.Fit(new Rect(31,y,534,25),line,16,color,bold);
            bool SameCrew() => tacticsOpen && CanCommand && view!=null && view.Seat==v.Seat &&
                view.ConfigRevision==v.ConfigRevision && view.Layout.Fingerprint==v.Layout.Fingerprint &&
                TacticalActor(view)?.Id==u.Id;
            void StopCut()
            {
                if(!SameCrew()) return;
                var now=RidgeSelection.Find(view!,u.Id);
                if(now!=null && now.State==Work.Fell && now.AimSite==u.AimSite &&
                    Send(new Directive(Maneuver.Stop,u.Id))) Acknowledge($"Stop requested   ·   Worker #{u.Id}");
            }
            ui.Fill(new Rect(31,414,533,1),Hair);
            if(u.State==Work.Fell && !RidgeFelling.Visible(v,u.AimSite))
            {
                Row(424,"Clearing order    ·    Woodlot out of sight",White,true);
                Row(456,"Your worker still has the order. Scout the site to inspect it.",Quiet);
                ui.Button(new Rect(317,481,247,36),"Stop clearing",StopCut,size:15,binding:new HudTarget(u.Id,target:u.AimSite));
            }
            else if(woodlots.Count==0)
            {
                Row(424,"Clear land    ·    No woodlots in sight",White,true);
                Row(456,"Scout a blocking woodlot, then right-click it with an empty worker.",Quiet);
                Row(488,"Trees over rock are cover. The rock stays in place.",Quiet);
            }
            else
            {
                int id=woodChoice;
                int next=woodlots[(woodIndex+1)%woodlots.Count].Id;
                bool active=u.State==Work.Fell && u.AimSite==id;
                double distance=Math.Sqrt(woodlots[woodIndex].Distance)*.001;
                Row(420,$"Woodlot #{id+1}    ·    {distance:0.#} m to edge    ·    {woodIndex+1} of {woodlots.Count} visible",White,true);
                Row(448,active ? u.WorkTicks>0 ? $"Clearing   ·   {JobTime(u.WorkTicks)} left" : "Heading to the edge." :
                    woodOffer.Allowed ? $"{JobTime(woodOffer.Ticks)} on site   ·   No alloy cost or yield." :
                    woodOffer.Reason,active || woodOffer.Allowed ? Mint : Amber);
                bool Current() => SameCrew() && woodChoice==id && RidgeFelling.Visible(view!,id);
                ui.Button(new Rect(31,481,152,36),"Next woodlot",()=>
                {
                    if(Current() && RidgeFelling.Visible(view!,next)) woodChoice=next;
                },enabled:woodlots.Count>1,size:15,binding:new HudTarget(u.Id,id,next));
                ui.Button(new Rect(191,481,118,36),"Locate",()=>
                {
                    if(!Current()) return;
                    var map=view!.Layout;
                    var envelope=RidgeFeature.Woodlot(map,id);
                    var body=RidgeSelection.NearestGroveBody(map,id,envelope.X,envelope.Y);
                    ridge?.CameraPath.SurveyFocus(body.X,body.Y);
                },size:15,binding:new HudTarget(u.Id,target:id));
                ui.Button(new Rect(317,481,247,36),active ? "Stop clearing" : "Clear woodlot",()=>
                {
                    if(!Current()) { Notice("Recheck the selected worker and woodlot."); return; }
                    if(active) StopCut();
                    else FieldCommand(new Directive(Maneuver.ClearSite,u.Id,id));
                },enabled:active || woodOffer.Allowed,active:active,size:15,binding:new HudTarget(u.Id,active ? 1 : 0,id));
                Row(521,"Right-click a woodlot to clear it. Rock stays in place.",Quiet);
            }
            Row(550,"O    Local resupply         U    Recover a wreck",Quiet);
        }

        private static readonly string[] Compass={"N","NE","E","SE","S","SW","W","NW"};
        private static string ArmourDirection(Contact u)
        {
            int dir=Mathf.RoundToInt(Mathf.Atan2(u.FaceX,-u.FaceY)*4/Mathf.PI);
            return Compass[(dir+8)%8];
        }
        // A prospective angle says nothing about a future interception or
        // a component. Only the original rules guarantee chip damage.
        internal static string IncomingEffect(int percent,RidgeCombatRules rules,bool compact)
        {
            if(percent>0) return compact ? $"{percent}%" : $"{percent}% damage";
            int floor=RidgeConfig.PositiveHitFloor(rules);
            if(floor==0) return compact ? "0 damage" : "No hull damage";
            return compact ? $"{floor} per hit" : $"{floor} damage per hit";
        }

        private static string IncomingText(DuelView v,Contact u)
        {
            var hit=RidgeTactics.Incoming(v,u);
            if(hit.Source==0) return "";
            string arc=u.Kind==Hull.Heavy ? hit.Sector>0 ? "front · " : hit.Sector<0 ? "rear · " : "side · " : "";
            string effect=IncomingEffect(hit.Percent,v.CombatRules,false);
            return $"Aimed at by #{hit.Source}   ·   {arc}{(hit.Covered?"cover":"open angle")}   ·   {effect}";
        }
        private static string HeavyStatus(DuelView v,Contact u)
        {
            string face=ArmourDirection(u);
            if(u.Rounds==0) return $"{face} · Empty · Worker + T to supply";
            string action=u.AimSite>=0 ? "Clearing #"+(u.AimSite+1) :
                u.FiringAt>0 ? "Firing" : u.State==Work.Attack ? "Attacking" :
                u.State==Work.Breach ? "Breaching" : u.State==Work.Move ? "Moving" :
                u.State==Work.Blocked || u.RouteHeld ? "Held" : "Ready";
            var hit=RidgeTactics.Incoming(v,u);
            if(hit.Source>0)
            {
                string side=hit.Sector>0?"Front":hit.Sector<0?"Rear":"Side";
                action=side+(hit.Covered?" + cover ":" ")+IncomingEffect(hit.Percent,v.CombatRules,true);
            }
            return $"{face} · {u.Rounds}/{v.Config.Magazine} rounds · {action}";
        }
        internal static readonly Rect TacticsCard=new(16,161,566,425);

        // Preserve the incoming weather and time. Spend the remaining
        // space on current conditions only when the requested type fits.
        internal static string TacticsStatus(FieldHud hud,string sky,int light,string next,int seconds)
        {
            string current=$"{sky} {light}%";
            if(seconds<=0 || seconds>15) return current;
            var box=ToolText(CommandTool.Tactics,hud).Detail;
            float width=hud.Actual(box).width/hud.PixelScale;
            int size=Mathf.RoundToInt(ToolDetailSize*Mathf.Max(100,hud.TextSize)*.01f);
            string forecast=$"→{next} {seconds}s";
            string full=current+forecast;
            if(hud.LabelWidth(full,size,false)<=width) return full;
            string brief=sky+forecast;
            return hud.LabelWidth(brief,size,false)<=width ? brief : forecast;
        }

        private void TacticalPanel(DuelView v)
        {
            if(!CanCommand) return;
            var cfg=v.Config;
            int stage=RidgeTactics.Phase(cfg,v.Tick),light=RidgeTactics.Light(cfg,v.Tick);
            int remains=cfg.WeatherTicks==0?0:cfg.WeatherTicks-v.Tick%cfg.WeatherTicks;
            string sky=RidgeTactics.Sky(stage);
            string next=RidgeTactics.Sky((stage+1)%4);
            int seconds=(remains+Duel.Rate-1)/Duel.Rate;
            string status=TacticsStatus(ui,sky,light,next,seconds);
            CommandTab(CommandTool.Tactics,Shortcut(RidgeKey.Tactics),"Tactics",ToggleTactics,tacticsOpen,status);
            if(!tacticsOpen) return;
            var actor=TacticalActor(v);
            ui.Card(TacticsCard);
            void Line(int y,string t,Color col,int size=16,bool strong=false,string compact="")=>
                CommandLine(new Rect(31,y,536,26),t,size,col,strong,compact);
            Line(170,$"{sky}   ·   {light}% sight    ·    downhill up to +{cfg.HighSight}%    ·    edge −{cfg.CoverGuard}%",White,16,true,
                $"{sky} · {light}% sight · downhill up to +{cfg.HighSight}% · edge −{cfg.CoverGuard}%");
            string incoming=actor==null?"":IncomingText(v,actor);
            if(incoming.Length!=0) ui.Fit(new Rect(31,198,536,26),incoming,16,Amber,true);
            else Line(198, cfg.WeatherTicks==0?"Clear daylight fixed in Admin":
                $"Next  {next}   ·   {seconds}s    ·    weapon range unchanged",Quiet);
            if(actor==null)
            {
                Line(248,"Select one mobile unit to give field orders.",White,18,true);
                Line(295,"Heavy     Face its armour toward an approach.",Quiet);
                Line(330,v.Layout.Wilds ? "Worker   Clear a visible woodlot or move ammunition." :
                    "Worker   Bring ammunition or return a paid pack.",Quiet);
                Line(365,"Scout      Hide at a wooded edge, scan or jam.",Quiet);
                Line(400,"Gun         Strip a nearby screen or cut a civil relay.",Quiet);
                Line(460,"Use U at a wreck to strip scrap or rebuild the chassis.",Mint,15);
                return;
            }
            Contact u=actor;
            int actorId=u.Id;
            int elevation=RidgeStats.Marine(u.Kind) ? RidgeCoast.Water : v.Layout.Grade(u.X,u.Y);
            Line(232,$"#{u.Id}    {RidgeTitle(u.Kind,v.Own)}   ·   {elevation/1000f:0.0} m elevation   ·   {RidgeAdvance.Sight(v,u)/1000f:0.#} m level sight",Mint,17,true);
            if(u.Kind is Hull.Skimmer or Hull.Ferry)
            {
                Line(270,VesselStatus(v,u),White,17,true);
                if(u.Kind==Hull.Ferry)
                {
                    Line(311,"Choose a landing on the command bar. Wait for the ramp.",Quiet);
                    Line(342,"Select ground units and right-click the ferry to board.",Quiet);
                    Line(373,$"Heavy units take {RidgeFleet.Weight(Hull.Heavy)} spaces. Leave a clear beach to unload.",Quiet);
                }
                else
                {
                    Line(311,"Right-click a visible shoal to collect alloy.",Quiet);
                    Line(342,"Stop keeps the load. Use Return load to resume delivery.",Quiet);
                    Line(373,"Your stock increases when the skimmer reaches a dock.",Quiet);
                }
                Line(426,"To repair, right-click your dock with this vessel selected.",White);
                Line(457,"Once berthed, select a worker and right-click the vessel.",Quiet);
                return;
            }
            if(u.Kind==Hull.Heavy)
            {
                Line(265,$"Facing {ArmourDirection(u)}    ·   {u.Rounds}/{cfg.Magazine} rounds    ·    front −{cfg.FrontalGuard}%    rear +{cfg.FlankExposure}%",White);
                for(int i=0;i<8;i++)
                {
                    float angle=i*Mathf.PI/4;
                    var dir=new Directive(Maneuver.Face,u.Id,u.X+Mathf.RoundToInt(1200*Mathf.Sin(angle)),u.Y-Mathf.RoundToInt(1200*Mathf.Cos(angle)));
                    ui.Button(new Rect(31+i*67,302,62,38),Compass[i],()=>FieldCommand(dir),enabled:TacticalValid(v,u,dir),
                        active:ArmourDirection(u)==Compass[i],size:15,binding:new HudTarget(u.Id,i,dir.X,dir.Y));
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
                    ui.Button(new Rect(31,332,175,37),"Next receiver",()=>supplyTarget=after,enabled:targets.Count>1,size:15,
                        binding:new HudTarget(u.Id,target:after));
                    ui.Button(new Rect(214,332,350,37),heavy?"Deliver ammunition":"Return pack to stores",()=>FieldCommand(order),
                        enabled:TacticalValid(v,u,order),size:15,binding:new HudTarget(u.Id,target:recipient.Id));
                }
                else Line(305,"No Heavy needs ammunition.",Quiet);
                Line(384,u.ResupplyId>0?$"Serving #{u.ResupplyId}. Stop keeps collected rounds.":"Unload ore first. The receiving Heavy must stop.",Quiet,15);
                if(v.Layout.Wilds) { FellingControls(v,u); return; }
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
                ui.Button(new Rect(31,301,298,39),u.Jamming?"Return to listening":"Jam opposing scans",()=>FieldCommand(d),
                    active:u.Jamming,enabled:TacticalValid(v,u,d),binding:new HudTarget(u.Id,d.X));
                Line(354,$"Close {cfg.CloseDetect/1000f:0.#} m   ·   scan {cfg.ScanRadius/1000f:0.#} m   ·   jam {cfg.JamRadius/1000f:0.#} m",Mint);
                if(u.JammerId>0)
                {
                    Line(391,$"Scan jammed by scout #{u.JammerId}   ·   close detection works",Amber,16,true);
                    Line(422,"Approach the target or send a guard after the jammer.",White);
                }
                else
                {
                    Line(391,u.Detail.Deployed ? $"Reporting   ·   +{cfg.OpticsPercent}% base sight while stationed" :
                        "Stop to scan for concealed scouts within sight.",White);
                    Line(422,"Opposing signals suppress long scans.",Quiet);
                }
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
                ui.Button(new Rect(31,474,168,37),"Next site",()=>terrainTarget=following,enabled:total>1,size:15,
                    binding:new HudTarget(actorId,target:following));
                var d=new Directive(Maneuver.ClearSite,actorId,choice);
                ui.Button(new Rect(208,474,352,37),u.AimSite==choice?"Firing   ·   Stop to cancel":"Attack "+item.ToLowerInvariant(),()=>FieldCommand(d),
                    active:u.AimSite==choice,enabled:u.AimSite!=choice,size:15,binding:new HudTarget(actorId,target:choice));
            }
            Line(533,v.Layout.Wilds?"Clear a blocking grove to pass. Rock under tree screens stays solid.":
                "Trees hide scouts. Relays watch the bank. Rock stays solid.",Quiet,15,
                compact:v.Layout.Wilds ? "Clear groves to pass. Rock under tree screens stays solid." : "");
        }
    }
}
