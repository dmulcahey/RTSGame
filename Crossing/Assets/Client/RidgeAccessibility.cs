#nullable enable
using System;
using UnityEngine;
using static Crossing.FieldHud;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        private readonly RidgeBindings keys=new RidgeBindings();
        private bool controlsOpen,keyboardAim,stickyQueue;
        private int keyPage,nextContact;
        private Vector2 aimPixel;
        private RidgeKey? captureKey;
        private Vector2 FieldPixel=>dispatchEdge?.Pixel ?? (keyboardAim ? aimPixel : (Vector2)Input.mousePosition);
        private string Shortcut(RidgeKey id)=>keys.Name(id);
        private string PanKeys=>Shortcut(RidgeKey.North)+Shortcut(RidgeKey.West)+Shortcut(RidgeKey.South)+Shortcut(RidgeKey.East);
        private string OrbitKeys=>Shortcut(RidgeKey.Left)+"/"+Shortcut(RidgeKey.Right);
        private bool TextEntry=>coordinateText!=null || matchNaming || adminOpen && adminNaming ||
            boardOpen && boardNaming && session==null && !adminOpen && watch==null;

        private RidgeFocus KeyContext()=>controlsOpen ? RidgeFocus.Controls : TextEntry ? RidgeFocus.Text :
            libraryOpen ? RidgeFocus.Library : watch!=null ? RidgeFocus.Watch : adminOpen ? RidgeFocus.Admin :
            choosingHome ? RidgeFocus.Placement : view==null || view.Tick<=0 || view.Winner>=0 || confirming ?
            RidgeFocus.Menu : SiteAiming || PlacingBridge ? RidgeFocus.Placement :
            planning ? RidgeFocus.Plan : RidgeFocus.Game;

        private bool displayOpen;
        private bool CanEnterCinematic => CanCommand && !planning && !clean && !historyOpen &&
            !choosingHome && ridge!=null && !libraryOpen && !TextEntry && issueDraft==null;

        private void ChangeDisplayPage(bool open)
        {
            // Invalidate the opening press and the measured hit map together.
            // Keep selection, valid previews and paid orders on their owners.
            displayOpen=open;
            captureKey=null;
            input.Events.Cancel();
            ui.Blur();
            painted=Sheet.None;
        }

        private void CloseDisplay() => ChangeDisplayPage(false);

        private void EnterCinematic()
        {
            if(!CanEnterCinematic) return;
            ShowControls();
            TogglePresentation();
        }

        private void ResetControls()
        {
            ForgetIssue();
            if (controlsOpen && localPanel) SetLocalPanel(false);
            displayOpen=controlsOpen=keyboardAim=stickyQueue=false;
            ClearContactAim();
            captureKey=null;
            ui.Blur();
        }

        private void ShowControls()
        {
            ClearContactAim();
            dragging=keyboardAim=sliding=seeking=false;
            if (localPanel) SetLocalPanel(false);
            displayOpen=false;
            controlsOpen=!controlsOpen;
            captureKey=null;
            painted=Sheet.None;
            ui.Blur();
        }

        private bool SheetReady => painted==CurrentSheet() && (view==null ||
            paintedRevision==view.ConfigRevision && (painted!=Sheet.Command ||
            paintedProject==view.Research && paintedSite==view.ResearchSite));

        private void ToggleMatchSound()
        {
            audioBus.mute = !audioBus.mute;
            if (audioBus.mute) ClearAttackAudio();
        }

        // This runs after network polling. Modal input cannot stall replication,
        // submit a draft, change Watch perspective or issue a second action.
        private bool KeyboardInput()
        {
            if (issueDraft != null) { IssueInput(issueDraft); return true; }
            keys.Context=KeyContext();
            if(PresentationInput()) return true;
            if(showCompany && keys.Context!=RidgeFocus.Text && keys.Down(RidgeKey.Cancel))
            {
                CloseMatch();
                return true;
            }
            if(FieldPointer ? FieldPressed(input.Events) : Input.GetMouseButtonDown(0) || Input.GetMouseButtonDown(1))
            { ClearContactAim(); keyboardAim=false; ui.Blur(); }
            if(keys.Context==RidgeFocus.Text) { ui.Blur(); return false; }
            if(captureKey.HasValue)
            {
                if(keys.Down(RidgeKey.Cancel) || Input.GetMouseButtonDown(1))
                { captureKey=null; keys.Status="Change cancelled."; }
                else foreach(var key in CandidateKeys)
                    if(Input.GetKeyDown(key))
                    {
                        if(keys.Assign(captureKey.Value,key)) { keys.Save(); captureKey=null; }
                        break;
                    }
                return true;
            }
            if(historyOpen && (keys.Down(RidgeKey.Cancel) || keys.Down(RidgeKey.History)))
            { ToggleHistory(); return true; }
            if(!historyOpen && !controlsOpen && RidgeBindings.Modifier && (keys.Context&RidgeFocus.Field)!=0)
                return false;
            if(!historyOpen && keys.Down(RidgeKey.History)) { ToggleHistory(); return true; }
            if(!historyOpen && keys.Down(RidgeKey.Controls)) { ShowControls(); return true; }
            if(controlsOpen && keys.Down(RidgeKey.Cancel))
            {
                if(displayOpen) CloseDisplay();
                else if (localPanel) BackLocal(); else ShowControls();
                return true;
            }
            if(!SheetReady) { ui.Blur(); return controlsOpen || historyOpen; }
            if(keys.Down(RidgeKey.Browse) || keys.Down(RidgeKey.MenuNext) ||
                (ui.Browsing || historyOpen) && Input.GetKeyDown(KeyCode.Tab))
            {
                ClearContactAim();
                dragging=keyboardAim=false;
                ui.Traverse(RidgeBindings.Shift ? -1 : 1);
                return true;
            }
            if(ui.Browsing)
            {
                if(keys.Down(RidgeKey.Cancel)) ui.Blur();
                else if(keys.Down(RidgeKey.Confirm) || Input.GetKeyDown(KeyCode.Space))
                { ui.Activate(); painted=Sheet.None; }
                else if(Input.GetKeyDown(KeyCode.LeftArrow) || Input.GetKeyDown(KeyCode.UpArrow)) ui.Traverse(-1);
                else if(Input.GetKeyDown(KeyCode.RightArrow) || Input.GetKeyDown(KeyCode.DownArrow)) ui.Traverse(1);
                return true;
            }
            if (controlsOpen && localPanel && LocalInput()) return true;
            if(controlsOpen || historyOpen)
            {
                if(Input.GetMouseButtonDown(0)) ui.Hit(Pointer,true);
                return true;
            }
            if(keys.Down(RidgeKey.Window)) { toggle(); return true; }
            if(keys.Down(RidgeKey.Sound)) { ToggleMatchSound(); return true; }
            if((keys.Context&RidgeFocus.Field)==0) { ClearContactAim(); keyboardAim=false; return false; }
            if(RidgeBindings.Modifier || dragging) return false;
            if(IncidentInput()) return true;
            if(keys.Down(RidgeKey.Aim) || keyboardAim && keys.Down(RidgeKey.Cancel))
            {
                ClearContactAim();
                keyboardAim=!keyboardAim;
                if(keyboardAim) aimPixel=ridge!.Lens.pixelRect.center;
                return true;
            }
            if(keys.Down(RidgeKey.NextContact) && view!=null && !SiteAiming && !PlacingBridge)
            { AimNext(view); return true; }
            if(keyboardAim)
            {
                var move=new Vector2(keys.Axis(RidgeKey.East,RidgeKey.West),keys.Axis(RidgeKey.North,RidgeKey.South));
                if(move.sqrMagnitude>0) ClearContactAim();
                float speed=RidgeBindings.Shift ? 60 : 490;
                var area=ridge!.Lens.pixelRect;
                aimPixel+=move.normalized*Mathf.Max(1,speed*Scale*Mathf.Min(.1f,Time.unscaledDeltaTime));
                aimPixel.x=Mathf.Clamp(aimPixel.x,area.xMin,area.xMax-1);
                aimPixel.y=Mathf.Clamp(aimPixel.y,area.yMin,area.yMax-1);
                if(!ValidateContactAim()) return true;
            }
            return false;
        }

        // Keep a sighting, never a report or a painted actor slot. A keyboard
        // marker can expose an overlapping controllable mobile, never a hidden
        // contact. Other targets require an ordinary hit or their painted tag.
        internal readonly struct ContactAim
        {
            private readonly RidgeSelection.Body identity;
            private readonly ulong session;
            internal readonly bool Selectable;
            internal int Id=>identity.Id;
            internal bool Mobile=>Selectable && RidgeStats.Mobile(identity.Kind);

            internal ContactAim(DuelView v,Contact shown,ulong session)
            {
                this.session=session;
                identity=new RidgeSelection.Body { Id=shown.Id, Seat=shown.Seat, Kind=shown.Kind,
                    Sighting=shown.Sighting, SeenFrom=shown.SeenFrom, SeenAfter=shown.SeenAfter };
                Selectable=RidgeSelection.CanSelect(v,RidgeSelection.Find(v,shown.Id));
            }

            internal bool Matches(DuelView v,Contact? shown,ulong currentSession)
            {
                var live=RidgeSelection.Find(v,Id);
                return session==currentSession && identity.Matches(shown) && identity.Matches(live) &&
                    Selectable==RidgeSelection.CanSelect(v,live);
            }

            internal bool Marker(RidgeSelection.Target? tag,bool covered,out RidgeSelection.Target? marker)
            {
                marker=tag;
                if(tag is RidgeSelection.Target hit)
                    return hit.What==RidgeSelection.Subject.Unit && hit.Id==Id;
                if(covered) return false;
                if(Mobile) marker=new RidgeSelection.Target(RidgeSelection.Subject.Unit,Id);
                return true;
            }

            // Local search and the painted outer edge occupy the same square.
            internal const float Radius=11;
            internal static Rect Ring(FieldHud hud,Vector2 pixel) =>
                hud.Actual(Center(hud.HudPixel(pixel)/hud.PixelScale,2*Radius));
        }

        private ContactAim contactAim;
        private bool nearbyAim,contactPainted;
        private Vector2 aimOrigin;

        private void ClearContactAim()
        {
            nextContact=0;
            contactAim=default;
            nearbyAim=contactPainted=false;
        }

        // A body must still be in the submitted primary colour pass. Obscured
        // actors require their actual label. Never pick through another tag.
        private bool ContactPoint(DuelView v,DuelView sampled,ContactAim focus,Rect? nearby,
            out Vector2 pixel,out RidgeSelection.Target target)
        {
            pixel=default;
            target=new RidgeSelection.Target(RidgeSelection.Subject.Lost,-1);
            var field=ridge!;
            var shown=RidgeSelection.Find(sampled,focus.Id);
            if(field.Borrowed!=null || shown==null || !focus.Matches(v,shown,field.InputSession) ||
                !field.TryPose(sampled,shown,out var ground)) return false;
            var lens=field.Lens;
            var p=lens.WorldToScreenPoint(ground+Vector3.up*RidgeField.Height(sampled,shown));
            if(p.z<lens.nearClipPlane || p.z>lens.farClipPlane || !lens.pixelRect.Contains(p) ||
                nearby.HasValue && !nearby.Value.Contains(ui.HudPixel(p))) return false;
            pixel=p;
            bool covered=field.CameraPath.Covered(sampled,focus.Id);
            if(!focus.Marker(RidgeMarker(v,pixel),covered,out var marker) || ui.Hit(ui.HudPixel(pixel),false))
            {
                if(clean || labelSubmission!=field.SubmittedSequence) return false;
                bool tagged=false;
                foreach(var (box,id) in ridgeContacts)
                    if(id==focus.Id)
                    {
                        pixel=ui.HudPixel(box.center*Scale);
                        if(lens.pixelRect.Contains(pixel) && !ui.Hit(ui.HudPixel(pixel),false) &&
                            focus.Marker(RidgeMarker(v,pixel),true,out marker)) { tagged=true; break; }
                    }
                if(!tagged) return false;
            }
            target=RidgeSelection.TargetAt(field,v,pixel,marker);
            return target.What==RidgeSelection.Subject.Unit && target.Id==focus.Id;
        }

        // Advance through the contacts under the reticle once, then resume
        // normal report order. Moving the pointer starts a new local search.
        private void AimNext(DuelView v)
        {
            var field=ridge!;
            var sampled=field.InputReport(v);
            if(sampled==null || clean || !FieldPointer || TargetingField || placement.HasValue) return;
            if(!keyboardAim || nextContact==0)
            {
                aimOrigin=keyboardAim ? aimPixel : field.Lens.pixelRect.center;
                ClearContactAim();
                nearbyAim=true;
            }
            bool Try(Contact actor,Rect? nearby)
            {
                if(actor.Health<=0) return false;
                var focus=new ContactAim(v,actor,field.InputSession);
                if(nearby.HasValue && !focus.Mobile ||
                    !ContactPoint(v,sampled,focus,nearby,out var point,out _)) return false;
                contactAim=focus;
                nextContact=actor.Id;
                contactPainted=false;
                keyboardAim=true;
                aimPixel=point;
                return true;
            }
            if(nearbyAim)
            {
                var ring=ContactAim.Ring(ui,aimOrigin);
                var rows=field.PickRows(sampled);
                var candidates=rows?.Candidates(sampled,ui.HudPixel(ring.min),ui.HudPixel(ring.max));
                int count=candidates?.Count ?? sampled.Units.Length;
                bool skip=nextContact!=0;
                for(int i=0;i<count;i++)
                {
                    var actor=candidates==null ? sampled.Units[i] :
                        RidgeSelection.Find(sampled,rows!.Bodies[candidates[i]].Id);
                    if(actor==null) continue;
                    if(skip) { skip=actor.Id!=nextContact; continue; }
                    // Only explicit mobile markers are tested here. A raw
                    // hit test would overwrite the borrowed candidate list.
                    if(Try(actor,ring)) return;
                }
                nearbyAim=false;
            }
            int first=sampled.Units.FindIndex(u=>u.Id==nextContact);
            for(int n=1;n<=sampled.Units.Length;n++)
                if(Try(sampled.Units[(first+n)%sampled.Units.Length],null)) return;
            ClearContactAim();
            keyboardAim=false;
            Notice("No visible contact in reach. Pan or change the camera.");
        }

        private bool ValidateContactAim()
        {
            if(nextContact==0) return true;
            if(FieldPointer && !TargetingField && !placement.HasValue && view is { } v && ridge?.InputReport(v) is { } sampled &&
                ContactPoint(v,sampled,contactAim,null,out var point,out _))
            {
                aimPixel=point;
                if(contactPainted || !ConfirmPoint && !keys.Down(RidgeKey.Pick)) return true;
            }
            // Consume the failing press. Neither another unit nor the ground
            // inherits a vanished target, even at the same screen position.
            keyboardAim=false;
            ClearContactAim();
            Notice($"Target unavailable. Use {Shortcut(RidgeKey.NextContact)} to aim again.");
            return false;
        }

        private void DrawKeyboardAim()
        {
            if(!keyboardAim || controlsOpen || ridge==null || TextEntry) return;
            contactPainted=false;
            bool locked=nextContact!=0;
            if(locked)
            {
                if(view is not { } v || ridge.InputReport(v) is not { } sampled ||
                    !ContactPoint(v,sampled,contactAim,null,out var point,out _)) return;
                aimPixel=point;
            }
            Vector2 p=Pointer/Scale;
            bool blocked=ui.Hit(Pointer,false);
            var ring=ContactAim.Ring(ui,FieldPixel);
            ui.EdgePixels(ring,Ink,4);
            float inset=Mathf.Ceil(Scale);
            var inner=Rect.MinMaxRect(ring.x+inset,ring.y+inset,ring.xMax-inset,ring.yMax-inset);
            ui.EdgePixels(inner,blocked ? Amber : White,2);
            if(blocked) ui.Fill(new Rect(p.x-4,p.y-1,8,2),White);
            else ui.Fill(new Rect(p.x-1,p.y-1,2,2),White);
            if(!locked || blocked || RidgeSelection.Find(view!,nextContact) is not { } actor) return;

            string identity=$"{RidgeTitle(actor.Kind,view!.FactionOf(actor.Seat))} {actor.Id}   ·   P{actor.Seat+1}";
            if(contactAim.Selectable) identity+=$"   ·   {Shortcut(RidgeKey.Pick)} select";
            var (face,scaled,height)=MarkerType(ui,false);
            float width=Mathf.Ceil(ui.LabelWidth(identity,scaled,true))+18;
            float gap=ContactAim.Radius+4;
            if(labelSubmission!=ridge.SubmittedSequence) return;
            var label=ridgePins.Place(p,gap,width,height) ?? ridgePins.Place(p,gap+height,width,height);
            if(label is not Rect box) return;
            ui.Fill(box,Ink);
            ui.Edge(box,Mint);
            ui.Text(box,identity,face,White,true,TextAnchor.MiddleCenter);
            contactPainted=true;
        }

        private static readonly KeyCode[] CandidateKeys=Array.FindAll((KeyCode[])Enum.GetValues(typeof(KeyCode)),
            k=>RidgeBindings.Bindable(k) || k is KeyCode.Return or KeyCode.KeypadEnter or KeyCode.Backspace);

        internal static Rect ControlsDeviceButton(float x,float y)=>new Rect(x+642,y+663,222,48);

        private enum ControlOption { Text, Motion, Attack, Hints, Defaults, Warnings }
        private void DrawControls()
        {
            if (localPanel) { DrawLocal(new Rect(0,0,ui.W,ui.H)); return; }
            if (displayOpen) { DrawDisplay(); return; }
            float x=(ui.W-1100)*.5f,y=(ui.H-736)*.5f;
            ui.Card(new Rect(x,y,1100,736));
            void Line(int dy,string text,int size,Color color)=>ui.Fit(new Rect(x+24,y+dy,1052,34),text,size,color,true);
            Line(12,"Controls     /     Keyboard and display",24,White);
            ui.Fit(new Rect(x+540,y+12,532,34),$"{Shortcut(RidgeKey.Clean)}   Clean view     ·     Esc or click to return",18,Snow,align:TextAnchor.MiddleRight);
            ui.Fit(new Rect(x+24,y+52,836,34),
                "F4 browses visible buttons. Use Tab or arrows to move, Enter to press and Esc to leave.",17,Mint,true);
            ui.Button(new Rect(x+876,y+48,200,40),keys.QuietAttacks ? "Attack tones   Off" : "Attack tones   On",
                ()=>
                {
                    keys.QuietAttacks=!keys.QuietAttacks;
                    if (keys.QuietAttacks) ClearAttackAudio();
                    keys.Save();
                },active:!keys.QuietAttacks,binding:new HudTarget((int)ControlOption.Warnings));
            void Option(ControlOption option,string label,Action change,bool active=false)=>
                ui.Button(new Rect(x+24+212*(int)option,y+99,204,47),label,()=>{ change(); keys.Save(); },active:active,
                    binding:new HudTarget((int)option));
            ui.Button(new Rect(x+24,y+99,204,47),$"HUD & type   {keys.TextSize}%   ›",()=>ChangeDisplayPage(true),
                enabled:!captureKey.HasValue,binding:new HudTarget((int)ControlOption.Text));
            Option(ControlOption.Motion,$"Camera    {keys.Motion}%   ›",()=>keys.Motion=keys.Motion>=150 ? 25 : keys.Motion+25);
            Option(ControlOption.Attack,keys.TapAttack ? "Attack-move   /   Tap" : "Attack-move   /   Hold",()=>keys.TapAttack=!keys.TapAttack,keys.TapAttack);
            Option(ControlOption.Hints,keys.KeyHints ? "Key hints   On" : "Key hints   Off",()=>keys.KeyHints=!keys.KeyHints,keys.KeyHints);
            Option(ControlOption.Defaults,"Restore defaults",()=>{ keys.Reset(); stickyQueue=false; keys.Status="Default controls restored."; });
            const int rows=8,perPage=3*rows;
            int pages=(RidgeBindings.Editable+perPage-1)/perPage;
            for(int n=0;n<perPage && n+perPage*keyPage<RidgeBindings.Editable;n++)
            {
                var b=RidgeBindings.Map[n+perPage*keyPage];
                float bx=x+24+n/rows*355,by=y+164+n%rows*45;
                ui.Fit(new Rect(bx,by,225,40),b.Label,16,White);
                ui.Button(new Rect(bx+234,by,108,39),captureKey==b.Id ? "Press key" : Shortcut(b.Id),
                    ()=>{ captureKey=b.Id; keys.Status=""; ui.Blur(); },active:captureKey==b.Id,
                    binding:new HudTarget((int)b.Id));
            }
            Line(527,captureKey.HasValue ? $"Press a key for {RidgeBindings.Map[(int)captureKey.Value].Label}. Esc cancels.   {keys.Status}" :
                keys.Status.Length>0 ? keys.Status : "Choose a binding to change it. Watch can reuse game keys. F1, F4, Esc and Enter stay available.",16,Amber);
            Line(568,$"{Shortcut(RidgeKey.Aim)}  keyboard pointer    {PanKeys}  move    Shift  fine    {Shortcut(RidgeKey.Pick)}  select    Enter  issue    {Shortcut(RidgeKey.NextContact)}  next contact",16,White);
            Line(606,$"{Shortcut(RidgeKey.Exact)}  exact move    {Shortcut(RidgeKey.Append)}  toggle queue    Ctrl/Cmd + 1–9  store group    1–9  recall    Alt + 1–9  carriers",16,Quiet);
            ui.Button(new Rect(x+24,y+663,234,48),"‹  Previous",()=>keyPage=(keyPage+pages-1)%pages,
                binding:new HudTarget(keyPage,target:(keyPage+pages-1)%pages));
            ui.Text(new Rect(x+268,y+663,118,48),$"{keyPage+1} / {pages}",18,White,true,TextAnchor.MiddleCenter);
            ui.Button(new Rect(x+396,y+663,234,48),"Next  ›",()=>keyPage=(keyPage+1)%pages,
                binding:new HudTarget(keyPage,target:(keyPage+1)%pages));
            ui.Button(ControlsDeviceButton(x,y),"Device settings",()=>SetLocalPanel(true),enabled:!captureKey.HasValue);
            ui.Button(new Rect(x+876,y+663,200,48),"Done   /   Esc",ShowControls,true);
        }
    }
}
