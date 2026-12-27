#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using static Crossing.FieldHud;
using Local = Crossing.RidgeLocalSettings;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        // Only an immutable config goes to the host. Local names, defaults,
        // draft values and presentation preferences never come from a guest.
        private RidgePresets personalRules = null!;
        private Local localSettings=null!;
        private bool localPanel,confirmLocalReset;
        private Local.Field localField=Local.Hdr;
        private string? localEntry;
        private RidgeConfig adminNext = RidgeConfig.Standard;
        private bool WorldLimits => view == null || view.Layout.WorldScale;
        private RidgeSetting AdminField(int index) =>
            WorldLimits ? RidgeConfig.WorldSetting(index) : RidgeConfig.Setting(index);
        private RidgeConfig? adminSaved, adminPreview;
        private readonly List<string> adminGroups = new List<string>();
        private readonly List<List<int>> adminPages = new List<List<int>>();
        private string adminTitle = "", adminNote = "", adminError = "";
        // Bounds come from the two actual content wells. Metadata supplies field ordering.
        private const int FieldTop=70, FieldPitch=46, FieldHelp=349;
        private const int AdminRows=(FieldHelp-FieldTop)/FieldPitch;
        private const int IndexHeight=336, IndexPitch=42;
        private const int IndexSize=2*(IndexHeight/IndexPitch);
        private int adminIndex;
        private int adminGroup, adminSlot, adminLast, adminEpoch, adminId = -1;
        private bool adminMenu, adminClosing, soloPilotPage;
        private DuelSession.GuardPilot? soloPilot;
        private int? SoloGuardSpeed => soloPilot?.Speed;
        private string PilotLabel => $"Solo • {soloPilot?.Rules}";
        private int adminEdit = -1, adminRevision;
        private enum EditScope { Type, Actor, Future }
        private EditScope adminScope, entryScope;
        private int entryActor;
        private bool adminNaming => localEntry!=null || adminSaved != null && adminSlot == 0;
        private Directive? adminPending;
        private int adminStepTick;
        private float adminDeadline;

        private static string MatchProfile =>
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                Application.isBatchMode && Environment.GetEnvironmentVariable("CROSSING_WATCH_OUTPUT") is string output
                    ? Path.Combine(output, "home") :
#endif
                Application.persistentDataPath;

        internal void ConfigureMatch(string path, string[] args, string profile)
        {
            executable = path;
            localSettings = new Local(args, Application.isBatchMode ? null : profile);
            side = Side.FarShore;
            InitAdmin(profile);
        }

        private void InitAdmin(string profile)
        {
            adminPages.Clear();
            adminGroups.Clear();
            if (!Application.isBatchMode || Local.OrdinaryDefaults)
            {
                keys.Load(profile);
                hudSettings.Load(profile);
            }
            personalRules = new RidgePresets(Path.Combine(profile, "RidgeRules"), worldScale: true);
            library = new MatchLibrary(Path.Combine(profile, "RidgeMatches"));
            if (!personalRules.TryBoot(out adminNext, out adminError)) adminNext = RidgeConfig.Standard;
            for (int i = 0; i < RidgeConfig.Count; i++)
            {
                var field = RidgeConfig.Setting(i);
                string group = field.Group;
                int part = 1, index = adminGroups.IndexOf(group);
                while (index>=0 && adminPages[index].Count>=AdminRows)
                {
                    group = field.Group + " " + (++part);
                    index = adminGroups.IndexOf(group);
                }
                if (index < 0)
                {
                    index = adminGroups.Count;
                    adminGroups.Add(group);
                    adminPages.Add(new List<int>());
                }
                adminPages[index].Add(i);
            }
        }

        private string AdminSummary() => adminError.Length != 0 ? "Check default" :
            SoloGuardSpeed is int speed ? $"{PilotLabel} {Duel.GuardProjectileSpeed.Format(speed)}" :
            $"{adminNext.Name}   {adminNext.Digest}";

        private RidgeConfig HostOptions()
        {
            if (adminError.Length != 0)
                throw new InvalidOperationException("Check your default in Admin before hosting.");
            return adminNext;
        }

        private void UseDraft(RidgeConfig rules, string note)
        {
            adminNext = rules;
            adminError = "";
            adminNote = note;
            EndPersonalPreview();
        }

        private void LoadPersonalRules(bool file)
        {
            RidgeConfig chosen;
            string error;
            bool loaded = file ? personalRules.TryReadEditable(out chosen, out error) :
                personalRules.TryBoot(out chosen, out error);
            if (loaded) UseDraft(chosen, file ? "Loaded rules.txt for the next game." : "Loaded your personal default.");
            else adminNote = error;
        }

        private void SetPersonalRules(RidgeConfig rules, bool reset)
        {
            string error;
            bool saved = reset ? personalRules.TryResetDefault(out error) :
                personalRules.TrySetDefault(rules, out error);
            if (!saved) { adminNote = error; return; }
            UseDraft(reset ? RidgeConfig.Standard : rules, reset ?
                "Standard restored for future solo and hosted games." :
                $"Default {rules.Digest} saved for future solo and hosted games.");
        }

        private void ReadPersonalCopy(int slot)
        {
            if (!personalRules.TryRead(slot, out int last, out string title, out var copy, out string error))
            {
                adminNote = error;
                // A broken or missing revision must not strand earlier copies.
                // Keep showing the current draft and never make it loadable
                // as the bad revision.
                if (last > 0)
                {
                    adminLast = last;
                    adminSlot = slot == 0 ? last : Mathf.Clamp(slot, 1, last);
                    adminSaved = null;
                    adminTitle = $"Revision {adminSlot} unavailable";
                    ++adminEpoch;
                }
                return;
            }
            adminLast = last;
            adminSlot = slot == 0 ? last : slot;
            adminTitle = title;
            adminSaved = copy;
            adminNote = $"Previewing local revision {adminSlot} of {last}. Choose Load to use it.";
            ++adminEpoch;
        }

        private void EndPersonalPreview()
        {
            adminPreview = null;
            adminSaved = null;
            adminSlot = 0;
            adminEdit = -1;
            adminTitle = "";
            ++adminEpoch;
        }

        private void StartEntry(RidgeConfig cfg, int revision, int index,
            EditScope scope = EditScope.Type, int actor = 0)
        {
            adminPreview = null;
            adminSaved = cfg;
            adminRevision = revision;
            entryScope = scope;
            entryActor = actor;
            adminTitle = "";
            adminEdit = index;
            adminNote = index < 0 ? "This name is private. Each save creates a new revision." : "";
            ++adminEpoch;
        }

        private void FinishEntry()
        {
            var cfg = adminSaved;
            string text = adminTitle.Trim();
            if (cfg == null || !adminNaming || text.Length == 0) return;
            if (adminEdit < 0)
            {
                if (!personalRules.TrySave(text, cfg, out int saved, out string error))
                {
                    adminNote = error;
                    return;
                }
                adminNote = $"Saved {text}    /    Local revision {saved}";
            }
            else
            {
                if (!int.TryParse(text, out int value) || !cfg.TrySet(adminEdit, value, WorldLimits, out _))
                {
                    adminNote = "Choose a value within the range and use the indicated step.";
                    return;
                }
                ChangeRule(cfg, adminRevision, adminEdit, value, entryScope, entryActor);
            }
            EndPersonalPreview();
        }

        // Like the rest of FieldHud, draw on repaint and consume input in Update.
        // The desk suppresses game commands while entering a name or number.
        private bool AdminTyping()
        {
            if (view != null) ObserveAdmin(view);
            if (!adminOpen || adminClosing) return true;
            if (localPanel) return LocalInput();
            if (!adminNaming) return false;
            string input = Input.inputString;
            foreach (char c in input)
            {
                if (c == '\r' || c == '\n') { FinishEntry(); break; }
                if (c == '\b')
                {
                    if (adminTitle.Length > 0) adminTitle = adminTitle.Substring(0, adminTitle.Length - 1);
                }
                else if (adminEdit >= 0)
                {
                    if (c >= '0' && c <= '9' && adminTitle.Length < 10) adminTitle += c;
                }
                else if (RidgePresets.ValidCharacter(c) && adminTitle.Length < RidgePresets.NameLength) adminTitle += c;
            }
            // Quote a typed value using the same immutable rules as Apply.
            // Never mutate the draft or send an order from a preview.
            if (input.Length != 0 && adminNaming && adminEdit >= 0)
            {
                adminNote = "";
                adminPreview = int.TryParse(adminTitle, out int value) &&
                    adminSaved!.TrySet(adminEdit, value, WorldLimits, out var proposal) ? proposal : null;
            }
            return input.Length != 0;
        }

        private bool SoloAdmin(DuelView? v) => solo && v != null && v.Map == Arena.Ridge &&
            v.Solo && v.Seat == 0 && v.Tick > 0 && v.Winner < 0;

        private void SetAdmin(bool open)
        {
            if (open && (ridge == null || (session != null && view == null) || view?.Winner >= 0)) return;
            if (adminOpen == open) return;
            var v = view;
            // A second order in the same tick as Step is rejected. Wait for
            // its authoritative result before resuming or closing the panel.
            if (!open && v != null && SoloAdmin(v))
            {
                if (adminPending != null) { adminClosing = true; return; }
                if (v.Paused)
                {
                    RequestAdmin(new Directive(Maneuver.Pause, 0));
                    adminClosing = adminPending != null;
                    return;
                }
            }
            adminOpen = open;
            localPanel=confirmLocalReset=false;
            localEntry=null;
            EndPersonalPreview();
            adminClosing = adminMenu = soloPilotPage = false;
            adminIndex = adminGroup = 0;
            adminNote = "";
            adminPending = null;
            adminId = -1;
            adminScope = EditScope.Type;
            if (!open || v == null || !SoloAdmin(v)) return;
            foreach (var c in v.Units)
                if (c.Seat == v.Seat && selected.Contains(c.Id)) { adminId = c.Id; break; }
            if (!v.Paused) RequestAdmin(new Directive(Maneuver.Pause, 1));
        }

        private static bool IsLiveEdit(Maneuver action) =>
            action is Maneuver.Tune or Maneuver.TuneActor or Maneuver.TuneFuture;

        private Contact? AdminActor(DuelView v, int id)
        {
            // The battlefield inspector is its own selection. Never redirect
            // an old button or text input to a replacement in the army group.
            if (id <= 0 || id != adminId) return null;
            var unit = RidgeSelection.Find(v, id);
            return unit != null && unit.Seat == v.Seat && unit.BuildTicks == 0 && unit.Health > 0
                ? unit : null;
        }

        private EditScope FieldScope(int index) =>
            RidgeScope.Supported(index) ? adminScope : EditScope.Type;

        private RidgeConfig? LiveSource(DuelView v, int index, EditScope scope, int id)
        {
            if (scope != FieldScope(index)) return null;
            if (scope == EditScope.Future) return RidgeScope.Renewable(index) ? v.FutureStats : null;
            if (scope == EditScope.Type) return v.Config;
            var unit = AdminActor(v, id);
            if (unit == null || !RidgeScope.Matches(index, unit.Kind, v.Own)) return null;
            return unit.ActorStats ?? v.Config;
        }

        private void RequestAdmin(Directive order)
        {
            var v = view;
            if (v == null || !SoloAdmin(v) || adminPending != null) return;
            if (order.Action == Maneuver.Step && !v.Paused) return;
            if (IsLiveEdit(order.Action) && order.Y != v.ConfigRevision) return;
            if (!Send(order)) { adminNote = "Command was not sent. Try again."; return; }
            adminPending = order;
            adminStepTick = v.Tick;
            adminDeadline = Time.unscaledTime + 5;
            adminNote = "";
        }

        private void ObserveAdmin(DuelView v)
        {
            if (!(adminPending is Directive sent)) return;
            bool applied = sent.Action switch
            {
                Maneuver.Tune or Maneuver.TuneActor or Maneuver.TuneFuture => v.ConfigRevision > sent.Y,
                Maneuver.Pause => v.Paused == (sent.Unit == 1),
                Maneuver.Step => v.Tick > adminStepTick,
                _ => false
            };
            if (applied)
            {
                adminPending = null;
                if (IsLiveEdit(sent.Action))
                {
                    bool one = sent.Action == Maneuver.TuneActor, future = sent.Action == Maneuver.TuneFuture;
                    int index = one ? RidgeScope.Index(sent.X) : sent.Unit;
                    int value = one ? RidgeScope.Value(sent.X) : sent.X;
                    var field = RidgeConfig.Setting(index);
                    var unit = one ? RidgeSelection.Find(v, sent.Unit) : null;
                    var confirmed = future ? v.FutureStats : unit?.ActorStats ?? v.Config;
                    string source = one ? $"#{sent.Unit}" : future ? "Future" :
                        RidgeScope.Supported(index) ? "Type" : "Global";
                    adminNote = one && (unit == null || unit.Seat != v.Seat) ?
                        $"Revision {v.ConfigRevision} received. #{sent.Unit} left the field." :
                        confirmed[index] != value ? "A newer revision replaced this value." :
                        $"{source}   ·   {field.Label}   {field.Format(value)}   ·   " +
                        (future ? "New orders only." : AdminTiming(field));
                }
                else if (sent.Action == Maneuver.Step)
                    adminNote = $"Advanced to tick {v.Tick:N0}. The match is still paused.";
                if (adminClosing) SetAdmin(false);
            }
            else if (Time.unscaledTime > adminDeadline)
            {
                adminPending = null;
                adminClosing = false;
                adminNote = IsLiveEdit(sent.Action) ?
                    "No change confirmed · review the latest value and selection." :
                    "No confirmation received. Check the displayed values.";
            }
        }

        private void ChangeRule(RidgeConfig shown, int revision, int index, int value, EditScope scope, int actor)
        {
            if (!shown.TrySet(index, value, WorldLimits, out var next)) return;
            var current = view;
            if (session == null && current == null && scope == EditScope.Type && actor == 0 &&
                shown.Equals(adminNext) && adminError.Length == 0)
            {
                adminNext = next;
                adminNote = "";
                return;
            }
            if (current == null || !SoloAdmin(current) || !RidgeConfig.Setting(index).Live ||
                current.ConfigRevision != revision || !shown.Equals(LiveSource(current,index,scope,actor)))
            {
                adminNote = "Selection or rules changed. Check the current value and try again.";
                return;
            }
            // Retyping a type value deliberately clears this field on active
            // actors, future orders, housed occupants and held job tickets.
            if (value == shown[index] && (scope != EditScope.Type || !RidgeScope.Supported(index)))
            {
                adminNote = "This value is already in effect.";
                return;
            }
            RequestAdmin(scope switch
            {
                EditScope.Actor => new Directive(Maneuver.TuneActor, actor, RidgeScope.Pack(index, value), revision),
                EditScope.Future => new Directive(Maneuver.TuneFuture, index, value, revision),
                _ => new Directive(Maneuver.Tune, index, value, revision)
            });
        }

        private void AdjustAdmin(RidgeConfig shown, int revision, int index, int direction, EditScope scope, int actor)
        {
            var field = AdminField(index);
            int stride = RidgeBindings.Shift ? 5 : 1;
            int value = Mathf.Clamp(shown[index] + direction * stride * field.Step, field.Min, field.Max);
            ChangeRule(shown, revision, index, value, scope, actor);
        }

        // The outer guard has one method for every button. Bind the inner
        // operation and its displayed argument as well as the edit context.
        private HudTarget EditTarget(Action action,int control,int value) =>
            new(adminId,control,value,adminEpoch,view?.ConfigRevision??0,(int)adminScope,guarded:action);

        private void AdminButton(Rect box, string text, Action action, bool primary = false,
            bool enabled = true, int size = 16, bool active = false, int control=0, int value=0)
        {
            int epoch = adminEpoch;
            var owner = session;
            ui.Button(box, text, () =>
            {
                if (adminOpen && !adminClosing && epoch == adminEpoch && owner == session && !(view?.Winner >= 0))
                    action();
            }, primary, enabled && !adminClosing, active:active, size: size,binding:EditTarget(action,control,value));
        }

        private void AdminPage(int page, bool live)
        {
            adminGroup = (page + adminGroups.Count) % adminGroups.Count;
            adminIndex = adminGroup/IndexSize;
            if (live) { adminMenu = false; adminNote = ""; }
            ++adminEpoch;
        }

        private string SoloPhase(DuelView v)
        {
            if (adminClosing) return "RETURNING";
            if (adminPending is Directive pending)
                return pending.Action switch
                {
                    Maneuver.Pause => pending.Unit == 1 ? "PAUSING" : "RESUMING",
                    Maneuver.Step => "STEPPING ONE TICK",
                    _ => "APPLYING EDIT"
                };
            return v.Paused ? "PAUSED" : "RUNNING";
        }

        private void ShowActorFields(DuelView v, Contact unit)
        {
            bool Match(int k) => RidgeScope.Matches(k, unit.Kind, v.Own);
            if (adminPages[adminGroup].Exists(Match)) return;
            int page = adminPages.FindIndex(p => p.Exists(Match));
            if (page >= 0) AdminPage(page, false);
        }

        private void DrawEditScope(DuelView v, float x, float y)
        {
            bool free = !adminNaming && adminPending == null;
            int id = adminId;
            var actor = AdminActor(v, id);
            void Choose(EditScope scope)
            {
                var now = view;
                if (now == null || !SoloAdmin(now) || adminPending != null || adminNaming) return;
                if (scope == EditScope.Actor)
                {
                    var current = AdminActor(now, id);
                    if (current == null) return;
                    ShowActorFields(now, current);
                }
                adminScope = scope;
                adminNote = "";
                ++adminEpoch;
            }
            AdminButton(new Rect(x,y,188,37), "All of type", () => Choose(EditScope.Type),
                adminScope == EditScope.Type, free);
            AdminButton(new Rect(x+196,y,200,37), actor != null ? $"Only {RidgeTitle(actor.Kind,v.Own)} #{id}" : "Select your unit",
                () => Choose(EditScope.Actor), adminScope == EditScope.Actor, free && actor != null);
            AdminButton(new Rect(x+404,y,206,37), "Future orders", () => Choose(EditScope.Future),
                adminScope == EditScope.Future, free);
        }

        private void DrawAdmin(DuelView? v)
        {
            bool editing = v == null && session == null;
            var full = new Rect(0, 0, ui.W, ui.H);
            if (v == null && !editing) { ui.Block(full); return; }
            if (localPanel) { DrawLocal(full); return; }
            bool live = SoloAdmin(v);
            var cfg = (editing ? adminSaved : null) ?? v?.Config ?? adminNext;
            int revision = v?.ConfigRevision ?? 0;
            float x = ui.W - 656, y = (ui.H - 766) * .5f;
            bool canEdit = adminSlot == 0 && adminSaved == null && (editing && adminError.Length == 0 ||
                live && adminPending == null);
            if (live && !adminMenu) DrawAdminInspector(v!, full);
            else
            {
                ui.Fill(full, new Color(.02f, .06f, .08f, .34f));
                ui.Block(full);
                DrawAdminIndex(cfg, v, live, y);
            }
            ui.Card(new Rect(x - 22, y, 654, 766));
            string status = editing ? adminSlot > 0 ? adminSaved == null ? "CURRENT DRAFT" : "SAVED COPY" : "NEXT HOST OR SOLO GAME" :
                live ? "SOLO   /   " + SoloPhase(v!) :
                v!.Tick == 0 ? "BEFORE PLAY" : "1V1   /   LOCKED";
            ui.Label(x, y + 15, "RIDGE  /  " + status, live && v!.Paused ? Amber : Mint, live ? 370 : 440);
            ui.Text(new Rect(x, y + 36, live ? 250 : 425, 41), editing ? "Match setup" :
                live ? "Match inspector" : "Match rules", 28, White, true);
            if (live)
            {
                AdminButton(new Rect(x+258,y+32,163,38),session?.Saving==true ? "Saving…" : "Name save…",
                    NameMatch,enabled:CanSaveMatch);
                ui.Text(new Rect(x + 425, y + 16, 185, 34), $"Tick {v!.Tick:N0}", 21, White, true, TextAnchor.MiddleRight);
                ui.Text(new Rect(x + 425, y + 49, 185, 24), $"{Duel.Rate} ticks per second", 15, Quiet, false, TextAnchor.MiddleRight);
            }
            else AdminButton(new Rect(x + 446, y + 20, 164, 42), "Close    "+Shortcut(RidgeKey.Admin), () => SetAdmin(false));
            if (live)
            {
                ui.Label(x, y + 75, $"TYPE {cfg.Digest}   /   V{cfg.PresetVersion}   /   REV {revision}", Mint, 338);
                ui.Text(new Rect(x+340,y+75,270,22), $"{v!.Stock:N0} alloy   ·   {v.Rare:N0} rare",
                    15,White,false,TextAnchor.MiddleRight);
                DrawEditScope(v!,x,y+102);
            }
            else
            {
                ui.Label(x, y + 80, $"{cfg.Name.ToUpperInvariant()}    /    V{cfg.PresetVersion}    /    REV {revision}    /    {cfg.Digest}", Mint, 600);
                ui.Text(new Rect(x,y+101,610,20),
                    "Untimed   •   Keep at least one completed HQ, depot or tower to survive.",16,White);
                string disabled = v == null || v.Tick == 0 ? RidgeAdvance.SetupExclusions(cfg) : "";
                if (disabled.Length != 0)
                    ui.Text(new Rect(x,y+121,610,20), "Disabled by these rules    ·    " + disabled, 15, Amber);
            }
            ui.Fill(new Rect(x, y + 143, 610, 1), Hair);
            DrawAdminRows(x, y + 156, cfg, revision, live ? v : null, canEdit);
            DrawAdminActions(x, y + 551, cfg, v, live);

            // A presentation preference, never part of a rules hash or sent
            // to the authority. Keep the full-card blocker below its button.
            float left = 24;
            ui.Card(new Rect(left, y + 700, 517, 66));
            var detail=Local.EffectsDetail;
            int current=localSettings[detail];
            AdminButton(new Rect(left+224,y+712,275,43),detail.Label+"    /    "+detail.Format(current),
                ()=>localSettings.TrySet(detail.Key,current==detail.Max ? detail.Min : current+1),
                enabled:!adminNaming && !localSettings.IsLocked(detail.Key),control:detail.Index,value:current);
            AdminButton(new Rect(left+18,y+712,198,43),"Device settings",()=>SetLocalPanel(true),enabled:!adminNaming);
            if (live && issueDraft != null) DrawIssue(issueDraft);
        }

        private void SetLocalPanel(bool open)
        {
            if (open && ((!controlsOpen && (!adminOpen || adminClosing)) ||
                adminNaming || issueDraft!=null || captureKey.HasValue)) return;
            localPanel=open;
            localField=Local.Hdr;
            localEntry=null;
            confirmLocalReset=false;
            ui.Blur();
            ++adminEpoch;
        }

        private void BackLocal()
        {
            if (localEntry==null && !confirmLocalReset) { SetLocalPanel(false); return; }
            localEntry=null;
            confirmLocalReset=false;
            ++adminEpoch;
        }

        private void SelectLocal(Local.Field field)
        {
            localField=field;
            localEntry=null;
            confirmLocalReset=false;
            ++adminEpoch;
        }

        private void AdjustLocal(string key,int direction)
        {
            if (!localPanel || !Local.TryField(key,out var field) || localSettings.IsLocked(key)) return;
            int stride=RidgeBindings.Shift ? 5 : 1;
            int value=field.Adjust(localSettings[field],direction*stride);
            localSettings.TrySet(key,value);
            SelectLocal(field);
        }

        private void BeginLocalEntry()
        {
            if (localSettings.IsLocked(localField.Key)) return;
            localEntry="";
            ++adminEpoch;
        }

        private void CommitLocal()
        {
            if (int.TryParse(localEntry,out int n) && localSettings.TrySet(localField.Key,n)) SelectLocal(localField);
        }

        // F4 traverses the painted buttons as usual. Outside that mode,
        // direct controls stay inside this sheet and never move the camera.
        private bool LocalInput()
        {
            if (Input.GetMouseButtonDown(0)) return false;
            if (confirmLocalReset) return true;
            if (localEntry==null)
            {
                bool back=Input.GetKeyDown(KeyCode.UpArrow) || Input.GetKeyDown(KeyCode.Tab) && RidgeBindings.Shift;
                if (back || Input.GetKeyDown(KeyCode.DownArrow) || Input.GetKeyDown(KeyCode.Tab))
                {
                    int count=Local.Fields.Count;
                    SelectLocal(Local.Fields[(localField.Index+(back ? -1 : 1)+count)%count]);
                }
                else if (Input.GetKeyDown(KeyCode.LeftArrow)) AdjustLocal(localField.Key,-1);
                else if (Input.GetKeyDown(KeyCode.RightArrow)) AdjustLocal(localField.Key,1);
                else if (keys.Down(RidgeKey.Confirm)) BeginLocalEntry();
                return true;
            }
            foreach (char c in Input.inputString)
            {
                if (c=='\b' && localEntry.Length>0) localEntry=localEntry.Substring(0,localEntry.Length-1);
                else if (c>='0' && c<='9' && localEntry.Length<8) localEntry+=c;
            }
            if (keys.Down(RidgeKey.Confirm)) CommitLocal();
            return true;
        }

        internal static Rect LocalRow(float x,float y,Local.Field f)
        {
            int split=Local.ThermalSteps.Index;
            bool right=f.Index>=split;
            int index=(right ? f.Index-split : f.Index)+(f.Order || f.Link ? 1 : 0);
            int rows=Math.Max(split,Local.Fields.Count-split)+1;
            int step=(633-119)/rows;
            return new Rect(right ? x+684 : x,y+119+index*step,660,step-3);
        }

        internal static Rect OutputLine(float x,float y,bool detail)=>
            new Rect(x+290,y+(detail ? 29 : 3),804,25);

        internal static Rect OutputOption(Rect row,Local.Field field,int value)
        {
            const float start=440,gap=4;
            float step=(row.width-start+gap)/(field.Max-field.Min+1);
            return new Rect(row.x+start+(value-field.Min)*step,row.y,step-gap,row.height);
        }

        internal static Rect ScreenButton(float x,float y)=>new Rect(x+1144,y+527,200,39);

        internal static string RefreshCaption(double nominal,double low,double high)
        {
            string rate=double.IsFinite(nominal) && nominal>0 ?
                FormattableString.Invariant($"Refresh {nominal:0.##} Hz") : "Refresh unknown";
            if (double.IsFinite(low) && low>0 && double.IsFinite(high) && high>low)
                rate+=FormattableString.Invariant($"    /    Display range {low:0.##}–{high:0.##} Hz");
            return rate;
        }

        private void DrawOutput(float x,float y,bool editable)
        {
            uint generation=RidgeDisplay.Generation;
            ui.Fit(new Rect(x+684,y+527,448,39),RidgeDisplay.ScreenName,18,White,true);
            LocalButton(ScreenButton(x,y),"Next display",()=>
            {
                if (generation==RidgeDisplay.Generation && RidgeDisplay.CanMove) RidgeDisplay.MoveNext();
            },enabled:editable && RidgeDisplay.CanMove,value:unchecked((int)generation));
            ui.Fit(new Rect(x+684,y+571,660,25),RefreshCaption(RidgeDisplay.RefreshHz,
                RidgeDisplay.MinRefreshHz,RidgeDisplay.MaxRefreshHz),16,Mint);
            float scale=RidgeOutput.Scale;
            int cap=Application.targetFrameRate;
            string render=scale>0 && float.IsFinite(scale) ? $"Render scale {scale*100:0.#}%" : "Render scale unknown";
            string limit=cap>0 ? $"App target {cap} fps" : "App target automatic";
            ui.Fit(new Rect(x+684,y+598,660,25),
                render+"    /    "+limit+"    /    "+RidgeOutput.Filter,16,Quiet);
        }

        // The Controls route is available in multiplayer, Watch and replays.
        // Never enter Admin, pause a match or authorize a host edit from here.
        private void LocalButton(Rect box,string text,Action action,bool primary=false,
            bool enabled=true,int size=16,bool active=false,int control=0,int value=0)
        {
            if (!controlsOpen)
            {
                AdminButton(box,text,action,primary,enabled,size,active,control,value);
                return;
            }
            int epoch=adminEpoch;
            var owner=session;
            var spectator=watch;
            ui.Button(box,text,()=>
            {
                if (localPanel && controlsOpen && epoch==adminEpoch && owner==session &&
                    spectator==watch && issueDraft==null) action();
            },primary,enabled,active,size,binding:EditTarget(action,control,value));
        }

        private void DrawLocal(Rect full)
        {
            ui.Fill(full,new Color(.02f,.06f,.08f,.7f));
            ui.Block(full);
            float x=(ui.W-1344)*.5f,y=(ui.H-766)*.5f;
            ui.Card(new Rect(x-22,y,1388,766));
            ui.Text(new Rect(x,y+11,282,43),"Device settings",28,White,true);
            ui.Fit(OutputLine(x,y,false),RidgeDisplay.Output,18,Mint,true);
            ui.Fit(OutputLine(x,y,true),RidgeDisplay.Detail,16,White);
            ui.Text(new Rect(x,y+54,1320,26),
                "Auto uses HDR when available. Order preferences apply to the next request. Link settings apply to the next connection.",17,Quiet);
            bool editable=localEntry==null && !confirmLocalReset;
            LocalButton(new Rect(x+1112,y+12,232,39),controlsOpen ? "Back to controls" : "Back to Admin",
                ()=>SetLocalPanel(false),enabled:editable);
            ui.Label(x,y+91,"PRESENTATION",Mint);
            ui.Label(x+684,y+91,"THERMAL, MEMORY AND DIAGNOSTICS",Mint,640);
            foreach (var f in Local.Fields)
            {
                var row=LocalRow(x,y,f);
                float left=row.x, top=row.y;
                if (f==Local.Pitch) ui.Label(left,top-28,"ORDER PREFERENCES",Mint);
                if (f==Local.ReferenceDepth) ui.Label(left,top-28,"LINK    /    NEXT CONNECTION",Mint,520);
                bool locked=localSettings.IsLocked(f.Key);
                int value=localSettings[f];
                LocalButton(new Rect(left,top,296,row.height),f.Label,()=>SelectLocal(f),enabled:editable,
                    active:f==localField,control:f.Index);
                ui.Fit(new Rect(left+310,top,123,row.height),f.Format(value),17,
                    value==localSettings.Initial(f) ? White : Amber,true);
                if ((f==Local.Hdr || f==Local.Quality || f==Local.DynamicResolution) && !locked)
                {
                    for (int i=f.Min;i<=f.Max;i++)
                    {
                        int choice=i;
                        LocalButton(OutputOption(row,f,choice),f.Format(choice),()=>
                        {
                            if (localSettings.TrySet(f.Key,choice)) SelectLocal(f);
                        },enabled:editable,active:value==choice,size:14,control:f.Index,value:choice);
                    }
                }
                else if (f==Local.Pacing)
                {
                    string cap="Target "+localSettings.TargetFps(RidgeDisplay.RefreshHz)+" fps";
                    ui.Fit(new Rect(left+440,top,220,row.height),locked ? "Locked   /   "+cap : cap,15,
                        locked ? Amber : Mint);
                }
                else ui.Label(left+440,row.center.y-11,locked ? "Launch override" : f.Min+" – "+f.Max,
                    locked ? Amber : Quiet,196);
            }
            DrawOutput(x,y,editable);
            ui.Fill(new Rect(x,y+633,1344,1),Hair);
            var field=localField;
            int current=localSettings[field],initial=localSettings.Initial(field);
            bool change=editable && !localSettings.IsLocked(field.Key);
            ui.Fit(new Rect(x,y+646,294,41),field.Label,19,White,true);
            if (confirmLocalReset)
            {
                ui.Text(new Rect(x+305,y+646,579,41),"Reset all unlocked device settings?",18,Amber);
                LocalButton(new Rect(x+884,y+646,175,41),"Cancel",BackLocal);
                LocalButton(new Rect(x+1072,y+646,272,41),"Restore defaults",()=>{localSettings.Reset(); BackLocal();},true);
            }
            else if (localEntry!=null)
            {
                bool valid=int.TryParse(localEntry,out int n) && field.Accepts(n);
                float width=field==Local.Pacing ? 70 : 178;
                ui.Fit(new Rect(x+305,y+646,width,41),localEntry+"│",20,valid ? White : Amber);
                ui.Fit(new Rect(x+308+width,y+646,559-width,41),field.Hint(),16,Quiet);
                LocalButton(new Rect(x+884,y+646,175,41),"Cancel",BackLocal);
                LocalButton(new Rect(x+1072,y+646,272,41),"Apply value",CommitLocal,true,valid,control:field.Index,value:n);
            }
            else
            {
                LocalButton(new Rect(x+305,y+646,58,41),"−",()=>AdjustLocal(field.Key,-1),
                    enabled:change && current>field.Min,size:22,control:field.Index,value:current);
                LocalButton(new Rect(x+371,y+646,180,41),field.Format(current),BeginLocalEntry,true,change,
                    control:field.Index,value:current);
                LocalButton(new Rect(x+559,y+646,58,41),"+",()=>AdjustLocal(field.Key,1),
                    enabled:change && current<field.Max,size:22,control:field.Index,value:current);
                LocalButton(new Rect(x+634,y+646,270,41),"Default   ·   "+field.Format(initial),
                    ()=>localSettings.TrySet(field.Key,initial),enabled:change && current!=initial,control:field.Index,value:initial);
                LocalButton(new Rect(x+1072,y+646,272,41),"Restore defaults…",()=>{confirmLocalReset=true; ++adminEpoch;});
            }
            ui.Label(x,y+697,field.Key+"   /   "+localSettings.Status,Mint,1300);
            ui.Fit(new Rect(x,y+722,1310,28),localEntry!=null ? "Enter applies a valid value. Esc cancels." :
                $"↑ ↓   Select       ← →   Adjust       Shift   Larger step       Enter   Type value       {Shortcut(RidgeKey.Browse)}   Browse buttons       Esc   Back",16,Quiet);
        }

        // The physical Guard pilot belongs to the next fresh Solo match,
        // never to a personal preset, spectator session or invited opponent.
        private void SetSoloPilot(bool open)
        {
            soloPilotPage=open;
            ++adminEpoch;
        }

        private void PilotMap()
        {
            // Opt in explicitly. The previous survey and saved files stay intact.
            var fresh=board;
            if (fresh==null && !TryFreshBoard(false,out fresh))
            {
                adminNote=boardNote;
                return;
            }
            var chosen=fresh!;
            if (!chosen.FeederWoods) { adminNote="Roll a current map before preparing relief."; return; }
            var candidate=chosen.Coastal ? chosen.WithEstuary() : chosen.WithRelief();
            if (!candidate.Playable()) { adminNote="The new relief blocks a route. Roll a different map."; return; }
            UseBoard(candidate,"Relief draft ready. Save a copy to keep this map.");
            adminNote=boardNote;
            ++adminEpoch;
        }

        private void PilotSpeed(int? speed,RidgeCombatRules? mode=null)
        {
            if (speed is int value && (!DuelSession.ValidTransit(true,board,value) || adminError.Length!=0)) return;
            soloPilot=speed.HasValue ? new DuelSession.GuardPilot(
                mode ?? soloPilot?.Rules ?? RidgeCombatRules.Transit,speed.Value) : null;
            ++adminEpoch;
        }

        private void DrawSoloPilot(float x, float y)
        {
            var rule=Duel.GuardProjectileSpeed;
            bool active=SoloGuardSpeed.HasValue;
            int speed=SoloGuardSpeed ?? rule.Initial;
            bool free=adminSlot==0 && adminSaved==null && !adminNaming;
            bool ready=free && board?.Relief==true && adminError.Length==0;
            ui.Label(x,y+17,"SOLO    /    COMBAT PILOT",Mint,415);
            AdminButton(new Rect(x+431,y+8,170,38),"Back to rules",()=>SetSoloPilot(false),enabled:!adminNaming);
            ui.Text(new Rect(x,y+64,600,46),"Guard projectile travel",26,White,true);
            ui.Text(new Rect(x,y+117,600,72),
                "Transit adds travel. Braced adds support damage.\n" +
                "Grounded fits Guard hulls and Far Shore braces to slopes.\n" +
                "Your choice applies only to the next Solo match.",18,Quiet);
            string map=board==null ? "No map selected" : $"Map {board.Code}   ·   v{board.BoardVersion}";
            ui.Text(new Rect(x,y+205,600,34),map+(board?.Relief==true ? "    /    Relief ready" : "    /    Relief required"),19,White,true);
            AdminButton(new Rect(x,y+251,296,43),"Prepare relief map",PilotMap,enabled:free && board?.Relief!=true);
            ui.Text(new Rect(x+310,y+243,290,60),"Changes the map draft.\nSaved maps stay intact.",16,Quiet);
            void Flight(float offset, RidgeCombatRules mode)
            {
                bool selected=soloPilot?.Rules==mode;
                AdminButton(new Rect(x+offset,y+327,143,45),mode.ToString(),
                    ()=>PilotSpeed(speed,mode),selected,ready && !selected);
            }
            AdminButton(new Rect(x,y+327,143,45),"Original",()=>PilotSpeed(null),!active,free);
            Flight(153,RidgeCombatRules.Transit);
            Flight(306,RidgeCombatRules.Braced);
            Flight(459,RidgeCombatRules.Grounded);
            ui.Text(new Rect(x,y+400,600,30),rule.Label,19,White,true);
            AdminButton(new Rect(x,y+445,90,45),"−",()=>PilotSpeed(speed-rule.Step),
                enabled:ready && active && speed>rule.Min,size:22,value:speed);
            ui.Text(new Rect(x+100,y+445,400,45),active ? rule.Format(speed) : "Instant",23,Mint,true,TextAnchor.MiddleCenter);
            AdminButton(new Rect(x+511,y+445,90,45),"+",()=>PilotSpeed(speed+rule.Step),
                enabled:ready && active && speed<rule.Max,size:22,value:speed);
            ui.Text(new Rect(x,y+505,600,38),$"{rule.Format(rule.Min)} to {rule.Format(rule.Max)}    ·    Step {rule.Format(rule.Step)}",17,Quiet);
            ui.Text(new Rect(x,y+559,600,86),active && !ready ? "Choose a relief map and valid rules, or switch to Original." :
                "Invites, saved rules and Watch keep their own settings.\nResuming a match restores its recorded speed.",
                17,active && !ready ? Amber : Quiet);
        }

#if UNITY_EDITOR
        // Exercise the same submitted pointer targets under the Admin guard.
        internal void CheckSoloPilot(string home, Action<bool,string> check, bool launch=false)
        {
            InitAdmin(home);
            var display=ui.Display;
            bool layout=ui.LayoutOnly;
            try
            {
                ui.LayoutOnly=true;
                ui.Display=hudSettings;
                ExercisePilot(check,launch);
            }
            finally
            {
                ui.LayoutOnly=layout;
                ui.Display=display;
                SetAdmin(false);
            }
        }

        private void ExercisePilot(Action<bool,string> check, bool launch)
        {
            adminOpen=true;
            var unchanged=adminNext.Encode();
            var rule=Duel.GuardProjectileSpeed;
            // An explicitly loaded older coast must still reject travel
            // until its owner chooses a new draft. Fresh rolls have relief.
            var starting=RidgeMap.Generate(68231,false,adminNext.CoverCount)
                .WithCapacity(RidgeMap.MaxStarts).WithFrontier(true,true).WithCoast().WithBights();
            check(starting.Playable(),"historical Solo pilot map");
            UseBoard(starting,"");
            check(BoardOptions().Code==starting.Code,"changed explicit Solo map");
            void Click(float x,float y)
            {
                ui.BeginLayout(1440,900,-Vector2.one);
                DrawAdminIndex(adminNext,null,false,0);
                check(ui.Hit(ui.Actual(new Rect(x,y,1,1)).center,true),"Solo pilot target");
            }
            Click(540,62);
            check(soloPilotPage && !SoloGuardSpeed.HasValue && !starting.Relief,"open Solo pilot");
            PilotSpeed(rule.Initial);
            check(!SoloGuardSpeed.HasValue,"historical board admitted");
            Click(170,267);
            check(board?.Estuary==true && !starting.Relief,"relief draft or old survey changed");
            Click(268,350);
            check(SoloGuardSpeed==rule.Initial && soloPilot?.Rules==RidgeCombatRules.Transit,"Guard speed default");
            Click(421,350);
            check(soloPilot?.Rules==RidgeCombatRules.Braced && SoloGuardSpeed==rule.Initial,"Braced Solo pilot");
            Click(574,350);
            check(soloPilot?.Rules==RidgeCombatRules.Grounded && SoloGuardSpeed==rule.Initial,"Grounded Solo pilot");
            Click(592,464);
            check(soloPilot?.Rules==RidgeCombatRules.Grounded && SoloGuardSpeed==rule.Initial+rule.Step,
                "Changing speed lost the terrain fit");
            Click(92,465);
            Click(268,350);
            check(soloPilot?.Rules==RidgeCombatRules.Transit && SoloGuardSpeed==rule.Initial,"return to Transit");
            Click(592,464);
            check(SoloGuardSpeed==rule.Initial+rule.Step,"Guard speed step");
            PilotSpeed(rule.Max);
            PilotSpeed(rule.Max+rule.Step);
            check(SoloGuardSpeed==rule.Max,"Guard speed upper bound");
            PilotSpeed(rule.Min);
            PilotSpeed(rule.Min+1);
            check(SoloGuardSpeed==rule.Min,"Guard speed lower bound or off-step value");
            Click(115,350);
            Click(540,27);
            check(!soloPilotPage && !soloPilot.HasValue && adminNext.Encode()==unchanged,
                "Original control or preset drift");
            if (launch)
            {
                Click(540,62);
                Click(268,350);
                Click(92,465);
                check(SoloGuardSpeed==rule.Initial-rule.Step,"Solo launch adjustment");
            }
        }
#endif

        private void DrawAdminIndex(RidgeConfig cfg, DuelView? v, bool live, float y)
        {
            float x = 44;
            ui.Card(new Rect(x - 20, y, 642, 682));
            if (v==null && soloPilotPage) { DrawSoloPilot(x,y); return; }
            int sheets = (adminGroups.Count + IndexSize - 1)/IndexSize;
            ui.Label(x, y + 17, $"RULES BY CATEGORY     {adminIndex+1} / {sheets}", Mint, 425);
            int first = adminIndex*IndexSize;
            AdminButton(new Rect(x+435,y+6,77,37), "‹", () => { --adminIndex; ++adminEpoch; },
                enabled: !adminNaming && adminIndex>0, size:24);
            AdminButton(new Rect(x+524,y+6,77,37), "›", () => { ++adminIndex; ++adminEpoch; },
                enabled: !adminNaming && adminIndex+1<sheets, size:24);
            int changed = 0;
            for (int g = 0; g < adminGroups.Count; g++)
            {
                int page = g, differences = 0;
                foreach (int k in adminPages[g])
                    if (cfg[k] != AdminField(k).Initial) ++differences;
                changed += differences;
                int slot = g-first;
                if ((uint)slot>=IndexSize) continue;
                string caption = adminGroups[g] + (differences == 0 ? "" : $"   • {differences} changed");
                AdminButton(new Rect(x + slot % 2 * 305, y + 90 + slot / 2 * IndexPitch, 297, IndexPitch - 5), caption,
                    () => AdminPage(page, live), g == adminGroup, !adminNaming,control:page);
            }
            bool transit=v!=null && v.CombatRules.Travels();
            ui.Fit(new Rect(x,y+43,v==null || transit ? 388 : 600,38),
                $"{RidgeConfig.Count} preset settings   /   {changed} changed",20,White);
            if (v==null)
                AdminButton(new Rect(x+398,y+47,203,36),SoloGuardSpeed.HasValue ? PilotLabel : "Solo pilot",
                    ()=>SetSoloPilot(true),enabled:!adminNaming && adminSaved==null && adminSlot==0);
            else if (transit)
                ui.Fit(new Rect(x+396,y+47,205,36),v.CombatRules+" "+Duel.GuardProjectileSpeed.Format(v.GuardSpeedMmPerSecond),17,Mint);
            if (v == null)
            {
                bool free = adminSaved == null && adminSlot == 0;
                ui.Label(x, y + 432, "PERSONAL RULES   /   SOLO AND HOSTED GAMES", Mint, 605);
                AdminButton(new Rect(x, y + 465, 297, 40), "Load rules.txt", () => LoadPersonalRules(true), enabled: free);
                AdminButton(new Rect(x + 305, y + 465, 297, 40), "Load my default", () => LoadPersonalRules(false), enabled: free);
                AdminButton(new Rect(x, y + 513, 297, 40), "Set as my default",
                    () => SetPersonalRules(cfg, false), enabled: free && adminError.Length == 0);
                AdminButton(new Rect(x + 305, y + 513, 297, 40), "Reset my default",
                    () => SetPersonalRules(RidgeConfig.Standard, true), enabled: free);
                ui.Text(new Rect(x, y + 565, 600, 30), "Edit this file, then load to review. Your own defaults stay separate.", 16, Quiet);
                string path = personalRules.EditablePath;
                const int chars = 62;
                for (int i = 0; i < 4 && i * chars < path.Length; i++)
                    ui.Label(x, y + 593 + i * 20, path.Substring(i * chars, Math.Min(chars, path.Length - i * chars)), White, 604);
            }
            else
            {
                ui.Label(x, y + 432, "SIDES   /   SHARED RULES", Mint, 605);
                Side west = v.FactionOf(0);
                Side east = v.FactionOf(1);
                ui.Text(new Rect(x, y + 467, 600, 34), $"West    {NameOf(west)}{(v.Seat == 0 ? "   • You" : "")}", 19, White, true);
                ui.Text(new Rect(x, y + 502, 600, 34), $"East     {NameOf(east)}{(v.Seat == 1 ? "   • You" : "")}", 19, White, true);
                ui.Text(new Rect(x, y + 542, 600, 62),
                    $"Fog of war    {(cfg.Fog ? "On" : "Off")}     /     Unit limit    {cfg.Capacity} per side\n" +
                    $"Starting resources    {cfg.StartAlloy} alloy    {cfg.StartRare} rare per side", 17, Quiet);
                if (live) AdminButton(new Rect(x, y + 614, 602, 45), "Back to unit inspection", () => adminMenu = false);
                else ui.Label(x, y + 624, $"RULES   {cfg.Digest}     /     MAP   {v.Layout.Code}   ·   {v.Layout.Width} m", Mint, 592);
            }
        }

        // Show the resulting numbers, including combined base and percentage
        // edits, using the same rounded queries as the authoritative simulation.
        private string AdminExample(RidgeConfig cfg, RidgeSetting field)
        {
            if (field.Role is Hull hull)
            {
                return field.Stat switch
                {
                    RidgeStat.BuildingLimit when cfg.BuildingLimit(hull) == RidgeCapacity.Sites => "Shared site pool",
                    RidgeStat.BuildingLimit when hull == Hull.Base => "Includes starting HQ",
                    RidgeStat.BuildingLimit when hull == Hull.Depot && cfg.Progression && cfg.BuildingLimit(hull) == 1 => "Links need 2 depots",
                    RidgeStat.BuildingLimit when hull == Hull.Substation && cfg.BuildingLimit(hull) == 1 => "Procession needs 2",
                    RidgeStat.BuildingLimit when hull == Hull.Crane && cfg.BuildingLimit(hull) == 1 => "House mover needs 2",
                    RidgeStat.BuildingLimit => "Paid orders count",
                    RidgeStat.Health => cfg.Hits(hull).ToString() + " HP",
                    RidgeStat.Damage => cfg.Damage(hull).ToString() + " per hit",
                    RidgeStat.Range => (cfg.Reach(hull) * .001f).ToString("0.##") + " m reach",
                    RidgeStat.Period => (cfg.Period(hull) / (float)Duel.Rate).ToString("0.##") + " s per shot",
                    RidgeStat.Speed => (cfg.Speed(hull, field.Faction ?? Side.Custodians) * .001f).ToString("0.##") + " m/s",
                    RidgeStat.Alloy => cfg.Price(hull).ToString() + " alloy",
                    RidgeStat.Rare => cfg.RareCost(hull).ToString() + " rare",
                    RidgeStat.Duration => (cfg.Duration(hull) / (float)Duel.Rate).ToString("0.##") + " s",
                    RidgeStat.Sight => (cfg.Sight(hull) * .001f).ToString("0.##") + " m sight",
                    _ => ""
                };
            }
            string key = field.Key;
            return key switch
            {
                "doctrine.ticks" or "siege.ticks" => $"{cfg.ProjectTicks(key[0]=='d'?1:3)/(float)Duel.Rate:0.##} s",
                "doctrine.requiredAlloy" or "siege.requiredAlloy" => "Alloy credited",
                "doctrine.requiredRare" or "siege.requiredRare" => "Rare credited",
                "startAlloy" or "startRare" => "Each side at launch",
                "gatherPercent" or "gatherTicks" => $"{cfg.GatherTicks / (float)Duel.Rate:0.##} s per pickup",
                "fellTicks" => $"{cfg.FellTicks / (float)Duel.Rate:0.##} s per grove",
                "skimmerTicks" => $"{cfg.SkimmerTicks / (float)Duel.Rate:0.##} s base pickup",
                "skimmerLoad" => $"{cfg.SkimmerLoad} raw → {cfg.SkimmerLoad * cfg.RecoveryRate(false) / 100f:0.##} alloy",
                "coastSeams" => cfg.CoastSeams == 1 ? "Alloy per bank" : "Alloy + rare per bank",
                "shoalPairs" => cfg.ShoalPairs switch
                    { 1 => "Inner shoals", 2 => "Inner + outer shoals", _ => "Both + north shoals" },
                "coastAlloy" or "coastRare" => "Per shore deposit",
                "shoalAlloy" => "Per shoal · finite",
                "ferryCapacity" => "Places per ferry",
                "alloyFronts" => $"Home + {cfg.Fronts(false)} per bank",
                "rareFronts" => $"{cfg.Fronts(true)} per bank",
                "alloyRegion" or "rareRegion" => cfg.Region(key=="rareRegion") switch
                    { 1 => "Inland if one site", 2 => "Crossing if one site", _ => "Map chooses if one site" },
                "coverCount" => $"{cfg.CoverCount} rock cuts per bank",
                "alloyRecovery" => $"{cfg.Load(false)} raw → {cfg.Load(false)*cfg.RecoveryRate(false)/100f:0.##} alloy",
                "rareRecovery" => $"{cfg.Load(true)} raw → {cfg.Load(true)*cfg.RecoveryRate(true)/100f:0.##} rare",
                "yieldPercent" => $"{cfg.Load(false)} alloy or {cfg.Load(true)} rare",
                "alloyLoad" => $"{cfg.Load(false)} alloy per load",
                "rareLoad" => $"{cfg.Load(true)} rare per load",
                "trainPercent" => $"Guard   {cfg.Duration(Hull.Patrol) / (float)Duel.Rate:0.##} s",
                "buildPercent" => $"Depot   {cfg.Duration(Hull.Depot) / (float)Duel.Rate:0.##} s",
                "costPercent" => $"Worker   {cfg.Price(Hull.Worker)} alloy",
                "damagePercent" => $"Guard   {cfg.Damage(Hull.Patrol)} per hit",
                "healthPercent" => $"Guard   {cfg.Hits(Hull.Patrol)} HP",
                "speedPercent" => $"Worker   {cfg.Speed(Hull.Worker, Side.FarShore) * .001f:0.##} m/s",
                "fog" => cfg.Fog ? "Limited visibility" : "All contacts visible",
                "sightPercent" => cfg.Fog ? $"Guard   {cfg.Sight(Hull.Patrol) * .001f:0.##} m" : "Fog disabled",
                "fireRatePercent" => $"Guard   {cfg.Period(Hull.Patrol) / (float)Duel.Rate:0.##} s per shot",
                "rangePercent" => $"Guard   {cfg.Reach(Hull.Patrol) * .001f:0.##} m",
                "capacity" => cfg.Capacity == field.Max ? "Technical limit" : "Mobile slots per side",
                "queueLimit" => cfg.QueueLimit >= cfg.Capacity ? "Uses mobile slots" : "Per production site",
                "clinicPower" => $"{cfg.ClinicPower} MW idle · {2*cfg.ClinicPower} staffed",
                "kilnDuty" => $"{cfg.KilnDuty/(float)Duel.Rate:0.##} s base hot batch",
                "canopyRadius" => $"{cfg.CanopyRadius*.001f:0.##} m radius",
                "repairTicks" => $"{cfg.RepairTicks / (float)Duel.Rate:0.##} s per repair",
                "repairCost" or "repairAmount" => "Per repair cycle",
                "recovery" => "Emergency worker",
                "heavyYard" => cfg.HeavyYard ? "Depot only" : "HQ and depot",
                "spanHP" => $"{cfg.SpanHP} HP",
                "outerLimit" => cfg.OuterLimit == RidgeCapacity.Outer ? "Technical limit" : "Shared across map",
                "collapseTicks" => $"{cfg.CollapseTicks/(float)Duel.Rate:0.#} s to clear",
                "deployTicks" => $"{cfg.DeployTicks/(float)Duel.Rate:0.0} s before exit",
                "salvagePercent" => cfg.SalvagePercent==0 ? "Off" : $"{cfg.SalvagePercent}% of paid alloy",
                "renewTicks" => cfg.RenewTicks==0 ? "Finite ore" : $"Land +1 per {cfg.RenewTicks/(float)Duel.Rate:0.#} s",
                "bunks" => $"{cfg.Bunks} per site",
                "evacPercent" => $"Below {cfg.EvacPercent}% HP",
                "coverPerGuard" => $"{RidgeShelter.Reduction(1,cfg)}% per gunner",
                "salvageTicks" => $"{cfg.SalvageTicks/(float)Duel.Rate:0.#} s per load",
                "guardVsBuilding" => $"{cfg.Shot(Hull.Patrol,Hull.Base,cfg.Damage(Hull.Patrol),view?.CombatRules ?? RidgeCombatRules.Original)} per hit",
                "guardVsHeavy" => $"{cfg.Shot(Hull.Patrol,Hull.Heavy,cfg.Damage(Hull.Patrol),view?.CombatRules ?? RidgeCombatRules.Original)} per hit",
                "heavyVsGuard" => $"{cfg.Shot(Hull.Heavy,Hull.Patrol,cfg.Damage(Hull.Heavy),view?.CombatRules ?? RidgeCombatRules.Original)} per hit",
                "siege" => $"{cfg.Shot(Hull.Heavy,Hull.Base,cfg.Damage(Hull.Heavy),view?.CombatRules ?? RidgeCombatRules.Original)} per hit",
                "west.yardAlloy" or "east.yardAlloy" => "Initial alloy ore",
                "west.rare" or "east.rare" or "west.yardRare" or "east.yardRare" => "Initial rare ore",
                "west.home" or "east.home" or "west.reserve" or "east.reserve" => "Initial alloy",
                "startingWorkers" or "startingGuards" => "Each side at launch",
                "thinkTicks" => $"AI plans every {cfg.ThinkTicks / (float)Duel.Rate:0.##} s",
                "reactionTicks" => cfg.ReactionTicks == 0
                    ? $"With plans · {cfg.PatrolInterval / (float)Duel.Rate:0.##} s"
                    : $"Check every {cfg.PatrolInterval / (float)Duel.Rate:0.##} s",
                "attackStrength" => "Solo AI force",
                _ => field.Live ? "Live" : "At launch"
            };
        }

        // The authority keeps terms for active work, paid orders and weapon
        // cooldowns. Show this boundary both before Apply and after the ack.
        private static string AdminTiming(RidgeSetting field)
        {
            if (!field.Live) return "Only at match start.";
            if (field.Stat == RidgeStat.BuildingLimit) return "New builds only. Paid work stays.";
            string key = field.Key;
            if (key == "reactionTicks") return "Home patrols only. Zero follows planning. Automatic fire stays unchanged.";
            if (key == "thinkTicks") return "Sets planning in game ticks. Watch speed stays separate.";
            if (key == "outerLimit") return "Paid jobs, footings and repairs stay.";
            if (field.Group=="Crossings") return "New work or new warning only.";
            if (field.Group == "Power" || field.Group == "Compute") return "Now. Paused work keeps its progress.";
            if (field.Group == "Shelter") return "Next defence or evacuation check.";
            if (key=="salvagePercent") return "Future enemy guard and heavy wrecks.";
            if (key=="salvageTicks") return "Next recovery cycle.";
            if (key=="renewTicks") return "Land only. Shoals never renew.";
            if (key=="fellTicks") return "Next grove. Active cuts keep time.";
            if (key is "coastSeams" or "shoalPairs") return "Now. Cargo stays on board.";
            if (field.Group=="Coastal ore") return "Per site, less ore already taken.";
            if (field.Group == "Density") return "Now. Loaded workers finish delivery.";
            if (field.Group == "Deposits" || field.Group == "Inland") return "Total budget minus ore already mined.";
            if (field.Group == "Doctrine" || field.Group == "Siege") return "New research only. Paid terms stay.";
            if (key=="deployTicks" || key=="capacity" || key=="queueLimit") return "New orders only. Paid work stays.";
            if (field.Group == "Service") return "From the next repair cycle.";
            if (field.Group == "Processing") return "Next delivery. Fractions carry over.";
            if (field.Group == "Harvest" || key == "yieldPercent" || key == "gatherPercent")
                return "From the next pickup cycle.";
            if (key == "healthPercent" || field.Stat == RidgeStat.Health)
                return "Keeps current health percentage.";
            if (key == "fireRatePercent" || field.Stat == RidgeStat.Period)
                return "Current cooldowns finish first.";
            if (field.Role.HasValue)
                return field.Stat is RidgeStat.Alloy or RidgeStat.Rare or RidgeStat.Duration
                    ? "New orders only." : "Takes effect immediately.";
            if (key == "costPercent" || key == "trainPercent" || key == "buildPercent" ||
                key.EndsWith(".alloy", StringComparison.Ordinal) || key.EndsWith(".rare", StringComparison.Ordinal) ||
                key.EndsWith(".ticks", StringComparison.Ordinal)) return "New orders only.";
            return "Takes effect immediately.";
        }

        private static string ActorExample(Contact c, RidgeSetting field)
        {
            return field.Stat switch
            {
                RidgeStat.Health => c.Maximum.ToString() + " HP",
                RidgeStat.Damage => c.Damage.ToString() + " per hit",
                RidgeStat.Range => (c.Reach * .001f).ToString("0.###") + " m reach",
                RidgeStat.Period => (c.Period / (float)Duel.Rate).ToString("0.##") + " s per shot",
                RidgeStat.Speed => (c.Speed * .001f).ToString("0.###") + " m/s",
                _ => ""
            };
        }

        private void DrawAdminRows(float x, float y, RidgeConfig cfg, int revision, DuelView? soloView, bool canEdit)
        {
            bool live = soloView != null;
            bool browse = !adminNaming;
            AdminButton(new Rect(x, y, 64, 39), "‹", () => AdminPage(adminGroup - 1, live), enabled: browse, size: 24);
            AdminButton(new Rect(x + 546, y, 64, 39), "›", () => AdminPage(adminGroup + 1, live), enabled: browse, size: 24);
            string tab = $"{adminGroups[adminGroup]}     /     {adminGroup + 1} of {adminGroups.Count}";
            if (live)
                AdminButton(new Rect(x + 72, y, 466, 39), tab + (adminMenu ? "     ·     Inspect" : "     ·     Categories"),
                    () => { adminMenu = !adminMenu; ++adminEpoch; }, enabled: browse);
            else ui.Text(new Rect(x + 72, y, 466, 39), tab, 19, White, true, TextAnchor.MiddleCenter);
            ui.Label(x + 9, y + 43, "SETTING", Quiet, 175);
            ui.Label(x + 237, y + 43, "RULE VALUE", Quiet, 136);
            ui.Label(x + 425, y + 43, live && adminScope==EditScope.Future ? "EFFECTIVE BASE" : "IN PLAY", Quiet, 170);

            var page = adminPages[adminGroup];
            bool hasLive = false, outerPage = false, buildingPage = false;
            for (int row = 0; row < page.Count; row++)
            {
                int k = page[row];
                var field = AdminField(k);
                hasLive |= field.Live;
                outerPage |= field.Key == "outerLimit";
                buildingPage |= field.Stat == RidgeStat.BuildingLimit;
                float top = y + FieldTop + FieldPitch * row;
                var scope = live ? FieldScope(k) : EditScope.Type;
                int id = scope == EditScope.Actor ? adminId : 0;
                var source = soloView == null ? cfg : LiveSource(soloView,k,scope,id);
                var shown = source ?? cfg;
                bool editable = canEdit && source != null && (!live || field.Live);
                bool toggle = field.Min == 0 && field.Max == 1;
                if (row % 2 == 0) ui.Fill(new Rect(x, top, 610, 43), Blue);
                ui.Text(new Rect(x + 9, top, 179, live ? 23 : 43), field.Label, live ? 16 : 17, White);
                if (live)
                {
                    string range = !field.Live ? "Setup" : !RidgeScope.Supported(k) ? "Global" :
                        scope == EditScope.Future ? (source==null ? "Unique" : "Future") : scope == EditScope.Type ? "Type" :
                        source != null ? $"#{id}" : "Locked";
                    ui.Text(new Rect(x+9,top+22,181,19), $"{range}  ·  {field.Key}", 12,
                        field.Live && scope == EditScope.Type && !RidgeScope.Supported(k) ? Amber : Quiet);
                }
                if (editable && !toggle)
                {
                    AdminButton(new Rect(x + 191, top + 2, 44, 39), "−", () => AdjustAdmin(shown,revision,k,-1,scope,id),
                        enabled: shown[k] > field.Min, size: 20,control:k,value:shown[k]);
                    AdminButton(new Rect(x + 365, top + 2, 44, 39), "+", () => AdjustAdmin(shown,revision,k,1,scope,id),
                        enabled: shown[k] < field.Max, size: 20,control:k,value:shown[k]);
                }
                var middle = new Rect(x + 240, top + 2, 120, 39);
                if (editable)
                {
                    ui.Fill(middle, Ink);
                    ui.Edge(middle, Hair);
                    int epoch = adminEpoch;
                    ui.Block(middle, () =>
                    {
                        if (!adminOpen || adminClosing || epoch != adminEpoch || adminPending != null ||
                            (view == null ? session != null || !cfg.Equals(adminNext) :
                            !SoloAdmin(view) || revision != view.ConfigRevision)) return;
                        if (view != null && !shown.Equals(LiveSource(view,k,scope,id))) return;
                        if (toggle) ChangeRule(shown,revision,k,1-shown[k],scope,id);
                        else StartEntry(shown,revision,k,scope,id);
                    },binding:new HudTarget(id,k,shown[k],epoch,revision,(int)scope));
                }
                bool locked = live && !field.Live;
                if (locked) ui.Text(new Rect(x + 342, top, 81, 43), "Setup only", 14, Quiet);
                ui.Text(middle, source == null ? "—" : field.Format(shown[k]), 17,
                    source == null || locked ? Quiet : shown[k] != field.Initial ? Amber : Mint, true, TextAnchor.MiddleCenter);
                string result = source == null && scope==EditScope.Future ? "No new leads" : source == null ? "Choose a matching unit" :
                    scope == EditScope.Actor ? ActorExample(AdminActor(soloView!,id)!, field) : AdminExample(shown, field);
                ui.Text(new Rect(x + 425, top, 184, 43), result, 15, Quiet);
            }
            string help = adminNaming ? "Press Enter to confirm or click Cancel to keep the current value." :
                live && !hasLive ? "Set these values in match setup before hosting or playing solo." :
                live && adminPending != null ? "Values shown here come from the last confirmed match state." :
                live && !canEdit ? "Setup values stay locked for this match." :
                outerPage && view != null && !view.Layout.Wilds ? "This map has no outer bridge sites. Middle remains independent." :
                outerPage ? "Shared outer limit. Middle is separate. Paid jobs, footings and repairs stay." :
                buildingPage && WorldLimits ? $"{RidgeCapacity.Sites} total sites per side. Lower limits keep paid work and existing sites." :
                buildingPage ? "Lower limits keep paid orders, foundations and completed buildings." :
                adminGroups[adminGroup] == "Forces" && WorldLimits ?
                    $"{cfg.Capacity} mobile slots per side ({RidgeConfig.WorldSetting(RidgeConfig.IndexOf("capacity")).Max} max) include riders and paid jobs." :
                adminGroups[adminGroup] == "Solo opponent" ? "Home patrols check for raiders. Zero follows planning under Opening." :
                adminGroups[adminGroup] == "Coastal ore" ? "Shore crews work on land. Skimmers collect finite shoals and unload at docks." :
                live && adminScope == EditScope.Actor && AdminActor(soloView!,adminId) == null ?
                    "Pick a completed unit or site you own. Global rows affect both sides." :
                live ? "Global rows affect both sides. Click a value to type. Shift takes larger steps." :
                canEdit ? "Click a value to type. Hold Shift for larger steps." :
                $"The right column includes all modifiers. {Duel.Rate} ticks = 1 s.";
            ui.Text(new Rect(x, y + FieldHelp, 610, 32), help, 16, Quiet);
            ui.Fill(new Rect(x, y + 387, 610, 1), Hair);
        }

        private void DrawAdminActions(float x, float y, RidgeConfig cfg, DuelView? v, bool live)
        {
            bool free = adminPending == null;
            string? entryHelp = null;
            if (adminNaming)
            {
                string prompt = "PERSONAL COPY   /   ENTER A NAME";
                string preview = "";
                bool allowed = true;
                string confirm = "Apply value";
                if (adminEdit >= 0)
                {
                    var field = AdminField(adminEdit);
                    var quoted = adminSaved!;
                    string target = !live ? "Draft" : !RidgeScope.Supported(adminEdit) ? "Global" :
                        entryScope == EditScope.Actor ? $"#{entryActor}" : entryScope == EditScope.Future ? "Future" : "Type";
                    prompt = $"{target}   /   {field.Key}   /   {field.Min} to {field.Max}{field.Suffix}   /   Step {field.Step}";
                    if (live)
                    {
                        allowed = v!.ConfigRevision == adminRevision &&
                            quoted.Equals(LiveSource(v,adminEdit,entryScope,entryActor));
                        entryHelp = !allowed ? "Selection or revision changed. Cancel to review the current source." :
                            entryScope == EditScope.Future ? "Only newly accepted orders use this value. Existing jobs keep their quote." :
                            AdminTiming(field);
                        if (allowed && entryScope == EditScope.Type && RidgeScope.Supported(adminEdit))
                        {
                            entryHelp = "Clears this field’s overrides, including paid jobs. " + entryHelp;
                            if (adminPreview != null && adminPreview[adminEdit] == quoted[adminEdit])
                                confirm = "Reset overrides to type value";
                        }
                    }
                    preview = adminPreview != null ? (live && RidgeScope.Supported(adminEdit) ?
                        "Rule base    " : "Preview    ") + AdminExample(adminPreview, field) :
                        adminTitle.Length == 0 ? "Current    " + field.Format(quoted[adminEdit]) :
                        $"Use steps of {field.Step} from {field.Min} to {field.Max}.";
                }
                else if (live) entryHelp = "This copy saves shared rules. Actor and future edits stay in this session.";
                ui.Label(x, y + 6, prompt, Mint, 604);
                ui.Fill(new Rect(x, y + 37, 610, 43), Blue);
                ui.Text(new Rect(x + 12, y + 37, adminEdit < 0 ? 590 : 170, 43), adminTitle + "│", 20, White);
                if (adminEdit >= 0)
                    ui.Text(new Rect(x + 185, y + 37, 412, 43), preview, 17,
                        adminPreview != null ? Mint : adminTitle.Length == 0 ? Quiet : Amber, false, TextAnchor.MiddleRight);
                AdminButton(new Rect(x, y + 93, 186, 43), "Cancel", () => { EndPersonalPreview(); adminNote = ""; });
                AdminButton(new Rect(x + 196, y + 93, 414, 43), adminEdit < 0 ? "Save new revision" : confirm,
                    FinishEntry, true, adminEdit < 0 ? !string.IsNullOrWhiteSpace(adminTitle) : allowed && adminPreview != null,
                    control:adminEdit);
            }
            else if (v == null && adminSlot > 0)
            {
                ui.Text(new Rect(x, y + 12, 610, 41), adminTitle, 22, White, true);
                AdminButton(new Rect(x, y + 67, 120, 45), "Older", () => ReadPersonalCopy(adminSlot - 1), enabled: adminSlot > 1);
                AdminButton(new Rect(x + 128, y + 67, 120, 45), "Newer", () => ReadPersonalCopy(adminSlot + 1), enabled: adminSlot < adminLast);
                AdminButton(new Rect(x + 256, y + 67, 120, 45), "Back", () => { EndPersonalPreview(); adminNote = ""; });
                AdminButton(new Rect(x + 384, y + 67, 226, 45), "Load for next game", () =>
                    UseDraft(cfg, $"Loaded {adminTitle}    /    Local revision {adminSlot}"), true, adminSaved != null,
                    control:adminSlot);
            }
            else if (v == null || live)
            {
                if (v == null)
                {
                    AdminButton(new Rect(x, y + 8, 290, 43), "Use Standard",
                        () => UseDraft(RidgeConfig.Standard, "Standard selected for this session."));
                    AdminButton(new Rect(x + 300, y + 8, 310, 43), "Browse saved copies", () => ReadPersonalCopy(0));
                }
                else
                {
                    AdminButton(new Rect(x, y + 8, 156, 43), v.Paused ? "Run & inspect" : "Pause",
                        () => RequestAdmin(new Directive(Maneuver.Pause, v.Paused ? 0 : 1)), enabled: free,
                        value:v.Paused ? 0 : 1);
                    AdminButton(new Rect(x + 164, y + 8, 163, 43), "Step 1 tick",
                        () => RequestAdmin(new Directive(Maneuver.Step)), enabled: free && v.Paused);
                    if (v.Paused) IssueButtons(x + 335, y + 8, v);
                    else ui.Text(new Rect(x + 341, y + 8, 269, 43), "Pause to step one tick.", 16, Quiet);
                }
                bool valid = v != null || adminError.Length == 0;
                AdminButton(new Rect(x, y + 62, 160, 43), live ? "Save rules as…" : "Save as…",
                    () => StartEntry(cfg, v?.ConfigRevision ?? 0, -1), enabled: free && valid);
                if (v != null) AdminButton(new Rect(x + 170, y + 62, 173, 43), "Use rules as default",
                    () => SetPersonalRules(cfg, false), enabled: free);
                AdminButton(new Rect(x + (live ? 353 : 170), y + 62, live ? 257 : 440, 43),
                    live ? v!.Paused ? "Close & resume    "+Shortcut(RidgeKey.Admin) : "Close panel    "+Shortcut(RidgeKey.Admin) :
                        "Use for host or solo", () => SetAdmin(false), true, valid);
                string help = !valid ? "Load valid rules or use Standard before hosting." :
                    live ? "Saved rules exclude single-unit and future overrides." :
                    "Joining another host uses their rules. Your own choices stay here.";
                ui.Text(new Rect(x, y + 113, 610, 29), help, 16, Quiet);
            }
            else
            {
                string locked = v.Solo ? "Start the match to tune live values." :
                    v.Tick == 0 && v.Plan == 0 ? "Both players use these locked rules.\nReview any changes before you accept." :
                    "Both players use these locked rules.";
                ui.Text(new Rect(x, y + 5, 610, 58), locked, 17, Quiet);
                if (v.Tick == 0 && v.Plan == 0)
                {
                    AdminButton(new Rect(x, y + 79, 142, 48), "Leave lobby", Leave);
                    AdminButton(new Rect(x + 150, y + 79, 162, 48), v.Layout.WorldScale ? "HQ and crew" : "Place HQ", BeginHomestead,
                        enabled:v.Layout.FreePlacement && !homePending);
                    AdminButton(new Rect(x + 320, y + 79, 290, 48), "Accept rules & ready", () =>
                    {
                        var current = view;
                        if (homePending || current == null || current.Plan != 0 || current.Tick != 0 ||
                            current.ConfigRevision != v.ConfigRevision || !cfg.Equals(current.Config)) return;
                        if (Send(new Directive(Maneuver.Commit, 1))) SetAdmin(false);
                        else adminNote = "Ready was not sent. Try again.";
                    }, true, enabled:!homePending);
                }
                else AdminButton(new Rect(x, y + 79, 610, 48), "Back", () => SetAdmin(false), true);
            }
            bool saving=live && lastSave.Length!=0 && Time.unscaledTime<until && message==lastSave;
            string note = adminClosing ? "Waiting for play to resume before closing…" :
                !free ? "Waiting for server confirmation…" :
                saving ? lastSave : adminNote.Length > 0 ? adminNote : v == null && adminError.Length > 0 ? adminError :
                entryHelp != null ? entryHelp :
                live && adminScope == EditScope.Actor ? "Only matching stats on the inspected ID change. HP stays proportional." :
                live && adminScope == EditScope.Future ? "Role stats apply to newly accepted orders. Existing jobs keep their quote." :
                live ? "Type edits replace overrides for that field, including paid jobs." :
                "Amber values differ from Standard.";
            ui.Text(new Rect(x, y + 151, 610, 45), note, 16,
                free && !saving && adminNote.Length == 0 && (v != null || adminError.Length == 0) ? Quiet : Amber);
        }

        private Rect InspectorBox => new Rect(24, (ui.H - 766) * .5f + 388, 517, 294);

        private bool AdminBlocksCamera(Vector2 pointer)
        {
            if (localPanel) return true;
            Vector2 p = pointer / Scale;
            float y = (ui.H - 766) * .5f;
            return new Rect(ui.W - 678, y, 654, 766).Contains(p) ||
                new Rect(24, y + 700, 517, 66).Contains(p) ||
                (adminMenu ? new Rect(24, y, 642, 682) : InspectorBox).Contains(p);
        }

        private static string InspectedTask(DuelView v, Contact c)
        {
            if (c.BuildTicks > 0) return $"Construction   ·   {c.BuildTicks} ticks left";
            if (c.Queued > 0)
            {
                string next = c.Jobs.Length > 0 && c.Jobs[0].Returning ? "Return" : RidgeTitle(c.Next,v.Own);
                string stage = c.State == Work.Blocked ? "Exit blocked" : c.DeployTicks > 0 ?
                    $"Deploying   {c.DeployTicks} ticks" : $"{c.QueueTicks}/{c.QueueTotal} ticks left";
                return $"{c.Queued} queued   ·   {next}   ·   {stage}";
            }
            if (c.BoardingId > 0) return $"Boarding #{c.BoardingId}";
            if (c.EscortId > 0) return $"Escort #{c.EscortId}   ·   {c.State}";
            if (c.AttackId > 0) return $"Attack #{c.AttackId}";
            if (c.RepairId > 0) return $"Repair #{c.RepairId}   ·   {c.WorkTicks} ticks left";
            if (c.WreckId > 0) return $"Salvage #{c.WreckId}   ·   {c.WorkTicks} ticks left";
            if (c.Span >= 0 && c.Span < v.Passages.Length)
            {
                var p = v.Passages[c.Span];
                return c.State == Work.Breach ? $"Breach crossing #{c.Span}" :
                    p.Left == p.Total ? $"Approaching crossing #{c.Span}" :
                    $"Build crossing #{c.Span}   ·   {p.Left}/{p.Total} ticks left";
            }
            if (c.NodeId >= 0) return $"{c.State}   ·   Deposit #{c.NodeId}   ·   {c.WorkTicks} work ticks";
            if (c.State == Work.Move)
            {
                var point = RidgeField.World(c.TargetX, c.TargetY, v.Layout.Station);
                return $"March   ·   {point.x:0.0}, {point.z:0.0} m";
            }
            var study = RidgeAdvance.StudyAt(v, c);
            if (study.Id != 0) return $"{RidgeAdvance.Name(v.Own,study.Id)}   ·   {study.Left} ticks left";
            return c.State.ToString();
        }

        private static string InspectorPower(Contact c) => c.GridMode == RidgeGrid.Suspended ?
            "Power suspended   ·   Resume in Services" : c.GridHeld != 0 ? "Needs " + UtilityHold(c.GridHeld) : "";

        private void DrawAdminInspector(DuelView v, Rect full)
        {
            int epoch = adminEpoch;
            ui.Block(full, () =>
            {
                var current = view;
                if (epoch != adminEpoch || !adminOpen || adminClosing || adminNaming || adminPending != null ||
                    current == null || !SoloAdmin(current)) return;
                adminId = RidgeSelection.Pick(ridge!, current, FieldPixel);
                var inspected = AdminActor(current,adminId);
                if (adminScope == EditScope.Actor && inspected != null) ShowActorFields(current,inspected);
                adminNote = "";
                ++adminEpoch;
            },binding:new HudTarget(v.Seat,adminId,state:epoch,revision:v.ConfigRevision));
            var c = RidgeSelection.Find(v, adminId);
            var box = InspectorBox;
            DisplayChoice(v,box.y-45);
            float y = box.y;
            ui.Card(box);
            ui.Label(43, y + 12, "INSPECT   /   CLICK A VISIBLE UNIT OR STRUCTURE", Mint, 475);
            void Line(int dy, string content, Color color, int size = 16) =>
                ui.Text(new Rect(43,y+dy,478,25),content,size,color);
            if (c == null)
            {
                Line(52,adminId > 0 ? $"Contact #{adminId} is no longer visible." : "Select a unit on the battlefield.",White,19);
                Line(100,"Choose a completed unit or site you own to edit its stats.",Quiet);
                Line(127,"Select its ID in the right panel to limit edits to that unit.",Quiet);
                Line(169,"Global settings still affect both sides.",Amber);
                Line(251,"Pause to pan or orbit. Close the panel to issue orders.",Quiet);
                return;
            }
            bool mine = c.Seat == v.Seat;
            string role = RidgeTitle(c.Kind,v.FactionOf(c.Seat));
            ui.Text(new Rect(43, y + 36, 478, 34), $"{Relation(v,c.Seat)} {role}  #{c.Id}      {c.Health} / {c.Maximum} HP", 21, White, true);
            if (!mine)
            {
                Line(85,"Orders, crew, local stats and cargo are private.",Quiet);
                Line(115,"Choose a unit you own for a single-unit edit.",Quiet);
                return;
            }
            var profile = c.ActorStats ?? v.Config;
            string source = profile.Equals(v.Config) ? "Type" : "Individual";
            ui.Label(43,y+70,$"{source}  {profile.Digest}    /    Future  {v.FutureStats.Digest}",Mint,478);
            string weapon = c.Damage > 0 ? $"{c.Damage} damage   ·   {c.Reach*.001f:0.###} m   ·   {c.Period} ticks" : "Unarmed";
            string movement = c.Speed > 0 ? $"{c.Speed*.001f:0.###} m/s" : "Fixed";
            Line(93,$"Base   {movement}   ·   {weapon}",Quiet);
            ui.Fill(new Rect(43,y+124,478,1),Hair);
            Line(130,InspectedTask(v,c),White,17);
            var study = RidgeAdvance.StudyAt(v, c);
            Line(157,study.Id != 0 ? $"Paid   {study.Paid} alloy   ·   {study.PaidRare} rare" :
                c.Queued > 0 || c.BuildTicks > 0 ? $"Paid   {c.PaidAlloy} alloy   ·   {c.PaidRare} rare" :
                c.Kind == Hull.Worker ? $"Cargo   {c.Cargo} {(c.Scrap > 0 ? "scrap" : c.CargoKind == 1 ? "rare" : "alloy")}   ·   Duty   {c.Duty}" :
                c.Damage > 0 ? $"Fire   {c.Fire}" + (c.FiringAt > 0 ? $"   ·   Firing at #{c.FiringAt}" : "") :
                c.Duty != Duty.Off ? $"Duty   {c.Duty}" : "No active weapon", Quiet);
            string power = InspectorPower(c);
            bool issue = power.Length != 0 || c.RouteHeld || c.Standby != Standby.Ready;
            string decision = power.Length != 0 ? power :
                c.RouteHeld ? "Route held   ·   No safe route in sight" :
                c.Standby != Standby.Ready ? RidgeStanding.Reason(c.Standby) :
                c.Maintain > 0 ? $"Maintaining {c.Maintain}   ·   {RidgeTitle(c.Product,v.Own)}" :
                c.BuildTicks > 0 ? "Single-site edits unlock at completion." :
                c.State == Work.Blocked ? "Paid job held until a legal exit opens." :
                c.GridMode == RidgeGrid.First ? "Priority power" : "Orders available";
            Line(184,decision,issue || c.State == Work.Blocked ? Amber : Quiet);
            if (RidgeStanding.Producer(c.Kind) && c.BuildTicks == 0)
            {
                string ids = "";
                foreach (var r in v.Residents)
                    if (r.Host == c.Id)
                        ids += (ids.Length == 0 ? "" : "   ") + "#" + r.Id + (r.Leaving ? "↑" : "");
                bool risk = RidgeShelter.BelowTrigger(v.Config,c.Health,c.Maximum);
                string reason = c.BlockedExit ? "Exit blocked   ·   retrying" : c.Evacuating ?
                    "Evacuation ordered" : c.HoldPost ? "Holding post" : "Auto-evacuate";
                Line(212,$"{reason}   ·   {(risk ? "Below" : "Trigger below")} {v.Config.EvacPercent}% HP",
                    c.BlockedExit || c.Evacuating || risk ? Amber : Mint);
                Line(243,"Residents   " + (ids.Length == 0 ? "None" : ids),White,15);
            }
            else
            {
                if (c.Crew.Lineage > 0)
                    Line(212,$"{c.Crew.Name(v.Own)}   ·   Crew {c.Crew.Members}   ·   Rank {c.Veteran}   ·   Service {c.Crew.Credits}",Mint);
                Line(247,v.Paused && !adminNaming ? "Pan or orbit to inspect. Close the panel to give orders." :
                    "Pause and finish editing to pan or orbit.",Quiet);
            }
        }
    }
}
