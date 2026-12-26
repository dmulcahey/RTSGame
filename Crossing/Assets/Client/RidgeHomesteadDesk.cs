#nullable enable
using UnityEngine;
using static Crossing.FieldHud;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        private bool choosingHome,homePending,homePinned;
        private float homeSent;
        private RidgeHomestead? homePreview;
        private Contact? openingHQ;
        private int homeCrew;
        private (int X,int Y)? crewAim;

        private void ResetHomestead()
        {
            if (choosingHome) ResetAim();
            homeCrew=0;
            crewAim=null;
            choosingHome=homePending=homePinned=false;
            homePreview=null;
            openingHQ=null;
        }

        private static bool HomeReady(DuelView? v) => v!=null && v.Map==Arena.Ridge &&
            v.Layout.FreePlacement && v.Winner<0 && v.Tick==0 && v.Plan==0;

        private void BeginHomestead()
        {
            var v=view;
            if(!HomeReady(v) || watch!=null || homePending || ridge==null) return;
            if(adminOpen) SetAdmin(false);
            if(adminOpen) return;
            ResetAim();
            homeCrew=0;
            crewAim=null;
            choosingHome=true;
            homePreview=null;
            homePinned=false;
            painted=Sheet.None;
            message="";
            ridge.CameraPath.InspectHome();
        }

        private bool ExitHomestead()
        {
            if(!choosingHome) return false;
            if(homePending) return true;
            ResetAim();
            homeCrew=0;
            crewAim=null;
            choosingHome=homePinned=false;
            homePreview=null;
            painted=Sheet.None;
            if(openingHQ!=null) ridge?.CameraPath.SurveyFocus(openingHQ.X,openingHQ.Y);
            return true;
        }

        private void ObserveHomestead(DuelView v)
        {
            if(!HomeReady(v)) { ResetHomestead(); return; }
            var hq=RidgeHomestead.FoundingHQ(v,v.Seat);
            if(hq==null) return;
            bool moved=openingHQ!=null && (openingHQ.X!=hq.X || openingHQ.Y!=hq.Y || openingHQ.Heading!=hq.Heading);
            openingHQ=hq;
            if(moved)
            {
                // Start a fresh same-tick roster and sight sample. Never
                // interpolate the formation from a discarded opening.
                var scene=ridge!;
                scene.Survey.Forget();
                scene.CutView(v.EventSerial);
            }
            if (homeCrew!=0)
            {
                var crew=RidgeSelection.Find(v,homeCrew);
                if (crew==null || crew.Seat!=v.Seat || !RidgeStats.Mobile(crew.Kind))
                { homePending=false; ExitHomestead(); Notice("Opening crew changed. Check the current deployment."); return; }
                if (!homePending) return;
                if (crewAim.HasValue && (crew.X,crew.Y)==crewAim.Value)
                {
                    ridge!.Survey.Forget();
                    ridge.CutView(v.EventSerial);
                    homePending=homePinned=false;
                    fixedPoint=crewAim=null;
                    painted=Sheet.None;
                    Notice($"Crew #{homeCrew} position confirmed.");
                }
                else if (Time.unscaledTime-homeSent>=4)
                { homePending=homePinned=false; Notice($"Position unconfirmed. Review crew #{homeCrew}."); }
                return;
            }
            if(!homePending || homePreview==null) return;
            if(hq.X==homePreview.Site.X && hq.Y==homePreview.Site.Y && hq.Heading==homePreview.Site.Heading)
            {
                ResetAim();
                homePending=homePinned=choosingHome=false;
                homePreview=null;
                painted=Sheet.None;
                Notice("HQ position confirmed. Your starting alloy is unchanged.");
            }
            else if(Time.unscaledTime-homeSent>=4)
            {
                homePending=false;
                ExitHomestead();
                Notice("Site unconfirmed. Review the current HQ before deploying.");
            }
        }

        private void SampleHome(DuelView v,int x,int y)
        {
            if (homeCrew!=0) { crewAim=(x,y); return; }
            int heading=v.Layout.WorldScale ? aimHeading??0 : 0;
            if(homePreview==null || homePreview.Site.X!=x || homePreview.Site.Y!=y || homePreview.Site.Heading!=heading)
                homePreview=RidgeHomestead.Survey(v,x,y,heading);
        }

        private bool HomeAllowed(DuelView v) => homeCrew==0 ? homePreview?.Allowed==true :
            crewAim.HasValue && RidgeHomestead.CanPlaceCrew(v,homeCrew,crewAim.Value.X,crewAim.Value.Y);

        private void PinHome(DuelView v,int x,int y)
        {
            SampleHome(v,x,y);
            homePinned=v.Layout.WorldScale ? v.Layout.Contains(x,y) : HomeAllowed(v);
        }

        private void CycleHomeCrew(int direction)
        {
            var v=view;
            if (!choosingHome || homePending || !HomeReady(v) || v==null || !v.Layout.WorldScale) return;
            var ids=new System.Collections.Generic.List<int>{0};
            foreach (var c in v.Units)
                if (c.Seat==v.Seat && c.Health>0 && RidgeStats.Mobile(c.Kind) && !RidgeStats.Marine(c.Kind)) ids.Add(c.Id);
            ids.Sort();
            int i=ids.IndexOf(homeCrew);
            homeCrew=ids[(i+direction+ids.Count)%ids.Count];
            homePinned=false;
            homePreview=null;
            crewAim=null;
            ResetAim();
            painted=Sheet.None;
            var actor=homeCrew==0 ? openingHQ : RidgeSelection.Find(v,homeCrew);
            if (actor!=null) ridge!.CameraPath.SurveyFocus(actor.X,actor.Y);
        }

        // Pin exactly what was clicked. Moving the pointer to a button
        // cannot move the selected site or choose a nearby replacement.
        private void AimHomestead(DuelView v,Vector2 pixel,bool pin)
        {
            if(!choosingHome || homePending || !HomeReady(v) || ridge==null || homePinned && !pin) return;
            if(!TrySiteGround(v,pixel,out int x,out int y))
            {
                if(!homePinned) { homePreview=null; crewAim=null; }
                return;
            }
            SampleHome(v,x,y);
            homePinned=pin && (v.Layout.WorldScale ? v.Layout.Contains(x,y) : HomeAllowed(v));
        }

        private void AcceptHomestead()
        {
            var v=view;
            if(v==null || !HomeReady(v) || !choosingHome || !homePinned || homePending ||
                !HomeAllowed(v) || watch!=null) return;
            if (homeCrew!=0 && crewAim.HasValue)
            {
                var p=crewAim.Value;
                if (!Send(new Directive(Maneuver.FoundHome,homeCrew,p.X,p.Y,flags:OrderFlags.Exact))) return;
                homePending=true;
                homeSent=Time.unscaledTime;
                painted=Sheet.None;
                return;
            }
            if (homePreview==null) return;
            var site=homePreview.Site;
            if(openingHQ!=null && openingHQ.X==site.X && openingHQ.Y==site.Y && openingHQ.Heading==site.Heading)
            { ExitHomestead(); return; }
            if(!RidgeHomestead.Survey(v,site.X,site.Y,site.Heading).Allowed) { homePinned=false; return; }
            if(!Send(new Directive(Maneuver.FoundHome,0,site.X,site.Y,site.Heading)))
            { ExitHomestead(); return; }
            homePending=true;
            homeSent=Time.unscaledTime;
            painted=Sheet.None;
        }

        private bool HomesteadInput(DuelView v,Vector2 pointer)
        {
            if(!choosingHome || !HomeReady(v)) return false;
            if(homePending) return true;
            if(Input.GetMouseButtonDown(1)) return ExitHomestead();
            if (v.Layout.WorldScale)
            {
                if (keys.Down(RidgeKey.PreviousSite)) { CycleHomeCrew(-1); return true; }
                if (keys.Down(RidgeKey.NextSite)) { CycleHomeCrew(1); return true; }
                if (AdjustAim(v,FieldPixel)) return true;
            }
            if(keys.Down(RidgeKey.Confirm))
            { AcceptHomestead(); return true; }
            bool blocked=ui.Hit(pointer,false);
            ridge!.Navigate(blocked,keys,keyboardAim);
            if(!blocked) AimHomestead(v,FieldPixel,Input.GetMouseButtonDown(0) || keyboardAim && keys.Down(RidgeKey.Pick));
            return true;
        }

        private bool DrawHomestead(DuelView v)
        {
            if(!choosingHome || !HomeReady(v)) return false;
            var scene=ridge!;
            var ore=v.Layout.Site(RidgeLayout.HomeNode(v.HomePad));
            bool scaled=v.Layout.WorldScale;
            // Ready has its own HUD and bypasses RidgeMarkers. Never inherit
            // command or Watch exclusions from an earlier frame.
            float left=ui.W*.5f-540,y=ui.H-96;
            var header=new Rect(left,14,1080,57);
            var footer=new Rect(left,y,1080,80);
            var previous=new Rect(left+778,77,141,34);
            var next=new Rect(left+926,77,154,34);
            ridgePins.Begin(new Rect(0,0,ui.W,ui.H),Scale);
            ridgePins.Control(ui,header);
            ridgePins.Control(ui,footer);
            if(scaled)
            {
                ridgePins.Control(ui,previous);
                ridgePins.Control(ui,next);
            }
            if(ShowAimControls(v))
            {
                ridgePins.Control(ui,CurrentAimCard);
                if(coordinateText!=null) ridgePins.Control(ui,CoordinateCard(ui.W,ui.H));
            }
            ridgePins.EndControls();
            if (!scaled) DrawSiteReach(v,new RidgeSite(0,v.Seat,Hull.Base,ore.X,ore.Y),RidgeHomestead.Radius);
            var plan=homePreview;
            if(plan!=null && (!scaled || plan.Site.WorldScale))
            {
                DrawSiteFootprint(plan.Site,plan.Allowed ? Mint : Coral,!plan.Allowed);
                if(plan.Allowed)
                {
                    void Dot((int X,int Y) p,Color ink,int size)
                    {
                        if(!ui.Project(scene.Lens,scene.Ground(p.X,p.Y),out var s)) return;
                        ui.Fill(Center(s,size+3),Ink);
                        ui.Fill(Center(s,size),ink);
                    }
                    if (!scaled || trafficHints)
                    {
                        Dot(plan.Pickup,Amber,8);
                        Dot(plan.Receiver,Amber,8);
                    }
                    for(int i=0;i<=v.Config.StartingWorkers;i++) Dot(plan.Crew[i],Mint,5);
                    if (scaled)
                    {
                        for (int i=1;i<=v.Config.StartingGuards;i++) Dot(plan.Crew[RidgeLayout.SlotCount+i],Mint,5);
                        DrawPlacementHints(v,plan.Site);
                    }
                }
            }
            var crew=RidgeSelection.Find(v,homeCrew);
            if (crew!=null && crew.Seat==v.Seat)
            {
                if (ui.Project(scene.Lens,scene.Ground(crew.X,crew.Y),out var source)) ui.Edge(Center(source,22),White,2);
                if (crewAim.HasValue && ui.Project(scene.Lens,scene.Ground(crewAim.Value.X,crewAim.Value.Y),out var aim))
                    ui.Edge(Center(aim,18),HomeAllowed(v) ? Mint : Coral,3);
            }
            if(ui.Project(scene.Lens,scene.Ground(ore.X,ore.Y),out var at))
            {
                var tag=new Rect(at.x-71,at.y-11,142,22);
                ui.Fill(tag,Ink);
                ui.Text(tag,"Starting alloy",14,Amber,true,TextAnchor.MiddleCenter);
            }
            ui.Surface(header);
            ui.Fit(new Rect(left+16,14,302,57),crew==null ? "Place your headquarters" :
                $"Position {RidgeTitle(crew.Kind,v.Own)} #{crew.Id}",21,White,true);
            ui.Fit(new Rect(left+328,15,736,27),
                scaled ? "Choose any supported site. Moving or rotating the HQ repositions the starting crew." :
                    $"Keep the HQ centre within {RidgeHomestead.Radius*.001f:0.#} m of starting alloy. Later buildings can go anywhere they fit.",16,Mint);
            ui.Fit(new Rect(left+328,40,736,27),scaled ?
                "← / →   Select HQ or an individual crew. Confirm each change before moving another crew." :
                "Green dots mark the lead and workers. Amber marks one pickup and delivery pair.",15,Quiet);
            if (scaled)
            {
                ui.Button(previous,"←   Previous",()=>CycleHomeCrew(-1),enabled:!homePending,size:15);
                ui.Button(next,"Next crew   →",()=>CycleHomeCrew(1),enabled:!homePending,size:15);
            }
            ui.Surface(footer);
            string detail=homePending ? "Waiting for the host to confirm your position." :
                crew!=null ? crewAim.HasValue && !HomeAllowed(v) ? "Blocked. Choose space for this crew." :
                    homePinned ? "Position selected. Confirm with Enter." : "Click open ground to position this crew." :
                plan==null ? scaled ? "Aim at the ground." : "Aim inside the ring." : !plan.Allowed ? plan.Reason :
                homePinned ? fixedPoint.HasValue ? "Position pinned. Confirm with Enter." : "Site selected. Click another spot to move it." :
                scaled ? "Click to select this site." : "Ground and access clear. Click to select.";
            ui.Fit(new Rect(left+16,y+8,513,32),detail,18,(plan!=null || crewAim.HasValue) && !HomeAllowed(v) ? Coral : White,true);
            ui.Fit(new Rect(left+16,y+39,513,29),"WASD to pan   ·   Wheel to zoom   ·   Your first HQ is free.",15,Quiet);
            ui.Button(new Rect(left+543,y+16,156,48),scaled ? "Show home" : "Show ring",scene.CameraPath.InspectHome,
                enabled:!homePending,binding:new HudTarget(v.Seat,scaled ? 1 : 0));
            ui.Button(new Rect(left+707,y+16,154,48),"Back   Esc",()=>ExitHomestead(),enabled:!homePending);
            ui.Button(new Rect(left+869,y+16,195,48),"Use site   Enter",AcceptHomestead,true,homePinned && !homePending && HomeAllowed(v));
            return true;
        }
    }
}
