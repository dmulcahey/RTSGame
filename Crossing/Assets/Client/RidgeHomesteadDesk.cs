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

        private void ResetHomestead()
        {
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
            bool moved=openingHQ!=null && (openingHQ.X!=hq.X || openingHQ.Y!=hq.Y);
            openingHQ=hq;
            if(moved)
            {
                // Start a fresh same-tick roster and sight sample. Never
                // interpolate the formation from a discarded opening.
                var scene=ridge!;
                scene.Survey.Forget();
                scene.CutView(v.EventSerial);
            }
            if(!homePending || homePreview==null) return;
            if(hq.X==homePreview.Site.X && hq.Y==homePreview.Site.Y)
            {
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
            if(homePreview==null || homePreview.Site.X!=x || homePreview.Site.Y!=y)
                homePreview=RidgeHomestead.Survey(v,x,y);
        }

        // Pin exactly what was clicked. Moving the pointer to a button
        // cannot move the selected site or choose a nearby replacement.
        private void AimHomestead(DuelView v,Vector2 pixel,bool pin)
        {
            if(!choosingHome || homePending || !HomeReady(v) || ridge==null || homePinned && !pin) return;
            if(!ridge.TryGround(pixel,out int x,out int y))
            {
                if(!homePinned) homePreview=null;
                return;
            }
            SampleHome(v,x,y);
            homePinned=pin && homePreview!.Allowed;
        }

        private void AcceptHomestead()
        {
            var v=view;
            if(v==null || !HomeReady(v) || !choosingHome || !homePinned || homePending ||
                homePreview==null || !homePreview.Allowed || watch!=null) return;
            var site=homePreview.Site;
            if(openingHQ!=null && openingHQ.X==site.X && openingHQ.Y==site.Y)
            { ExitHomestead(); return; }
            if(!RidgeHomestead.Survey(v,site.X,site.Y).Allowed) { homePinned=false; return; }
            if(!Send(new Directive(Maneuver.FoundHome,0,site.X,site.Y)))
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
            if(Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter))
            { AcceptHomestead(); return true; }
            bool blocked=ui.Hit(pointer,false);
            ridge!.Navigate(blocked);
            if(!blocked) AimHomestead(v,Input.mousePosition,Input.GetMouseButtonDown(0));
            return true;
        }

        private bool DrawHomestead(DuelView v)
        {
            if(!choosingHome || !HomeReady(v)) return false;
            var scene=ridge!;
            var ore=v.Layout.Site(RidgeLayout.HomeNode(v.HomePad));
            DrawSiteReach(v,new RidgeSite(0,v.Seat,Hull.Base,ore.X,ore.Y),RidgeHomestead.Radius);
            var plan=homePreview;
            if(plan!=null)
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
                    Dot(plan.Pickup,Amber,8);
                    Dot(plan.Receiver,Amber,8);
                    for(int i=0;i<=v.Config.StartingWorkers;i++) Dot(plan.Crew[i],Mint,5);
                }
            }
            if(ui.Project(scene.Lens,scene.Ground(ore.X,ore.Y),out var at))
            {
                var tag=new Rect(at.x-71,at.y-11,142,22);
                ui.Fill(tag,Ink);
                ui.Text(tag,"Starting alloy",14,Amber,true,TextAnchor.MiddleCenter);
            }
            float left=ui.W*.5f-540;
            ui.Surface(new Rect(left,14,1080,57));
            ui.Text(new Rect(left+16,14,302,57),"Place your headquarters",21,White,true);
            ui.Fit(new Rect(left+328,15,736,27),
                $"Keep the HQ centre within {RidgeHomestead.Radius*.001f:0.#} m of your starting alloy. Later buildings can go anywhere they fit.",16,Mint);
            ui.Fit(new Rect(left+328,40,736,27),"Green dots mark the lead and workers. Amber marks one pickup and delivery pair.",15,Quiet);
            float y=ui.H-96;
            ui.Surface(new Rect(left,y,1080,80));
            string detail=homePending ? "Waiting for the host to confirm this HQ." :
                plan==null ? "Aim inside the ring." : !plan.Allowed ? plan.Reason :
                homePinned ? "Site selected. Click another spot to move it." : "Ground and access clear. Click to select.";
            ui.Fit(new Rect(left+16,y+8,513,32),detail,18,plan!=null && !plan.Allowed ? Coral : White,true);
            ui.Fit(new Rect(left+16,y+39,513,29),"WASD to pan   ·   Wheel to zoom   ·   Your first HQ is free.",15,Quiet);
            ui.Button(new Rect(left+543,y+16,156,48),"Show ring",scene.CameraPath.InspectHome,enabled:!homePending);
            ui.Button(new Rect(left+707,y+16,154,48),"Back   Esc",()=>ExitHomestead(),enabled:!homePending);
            ui.Button(new Rect(left+869,y+16,195,48),"Use site   Enter",AcceptHomestead,true,homePinned && !homePending);
            return true;
        }
    }
}
