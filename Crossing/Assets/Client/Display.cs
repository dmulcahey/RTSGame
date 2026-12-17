#nullable enable
using System;
using UnityEngine;
using static Crossing.FieldHud;

namespace Crossing
{
    public sealed partial class CommandPost
    {
        private static readonly string[] Names =
            { "Iona Vale", "Calder", "Sol", "Marin", "Bex", "Jun", "Tala", "Miro", "Cass", "Oren", "Kite", "Anja" };
        private static readonly int[] Sizes = { 12, 48, 144, 1000, 4000, 10000, 25000, 50000 };
        private static readonly string[] Passages = { "Uncharted", "Safe", "Closed" };
        private static readonly string[] Stances = { "Safe detour", "Hold & warn" };
        private const TextAnchor Mid = TextAnchor.MiddleCenter;
        private bool hideInterface;
        private bool CleanView => hideInterface && !admin && !help && !roster && server?.Error == null;
        private static string Name(int id) => id < Names.Length ? Names[id] : $"{GroupName(id / 12)}  ·  {id % 12 + 1:00}";

        private void OnGUI()
        {
            if (checkPointer && Event.current.isMouse)
            {
                var e = Event.current;
                if (e.rawType == EventType.MouseDown || e.rawType == EventType.MouseUp || e.rawType == EventType.MouseDrag)
                    Debug.Log($"GUI EVENT {e.rawType} button={e.button} frame={Time.frameCount} top={e.mousePosition} poll={Input.mousePosition} surface={Screen.width}x{Screen.height}");
            }
            if (Event.current.type != EventType.Repaint || drill == null) return;
            hud.Diagnose = checkPointer;
            hud.Begin(Mouse);
            if (CleanView) return;
            if (!rig.Swapped && !rig.Channel) MapLabels();
            if (dragging) hud.Drag(Area);
            Header();
            Mission();
            if (rig.Follow && !admin) Feed();
            CommandBar();
            if (roster && selection.Length > 0) Roster();
            if (admin) ConsolePanel();
            if (help) HelpPanel();
            if (server?.Error != null)
            {
                var error = new Rect(hud.W / 2 - 260, hud.H / 2 - 50, 520, 100);
                hud.Card(error);
                hud.Text(new Rect(error.x + 12, error.y, 496, 48), server.Error, 16, Amber, true, Mid);
                hud.Button(new Rect(error.x + 150, error.y + 50, 220, 36), "Return to offline", () => Session(false), true);
            }
            EndFrame();
        }

        private void Header()
        {
            float w = hud.W;
            hud.Fill(new Rect(0, 0, w, 66), Panel);
            hud.Fill(new Rect(0, 65, w, 1), Hair);
            hud.Block(new Rect(0, 0, w, 66));
            for (int i = 0; i < 3; i++)
            {
                hud.Fill(new Rect(24 + i * 9, 25 - i * 5, 6, 24), i == 2 ? Amber : Mint);
                hud.Fill(new Rect(52 + i * 9, 15 + i * 5, 6, 24), Mint);
            }
            hud.Text(new Rect(94, 0, 260, 65), "THE CROSSING", 24, White, true);
            hud.Label(334, 22, drill.Paused ? "II   PAUSED" : $"T+  {drill.Tick / 1800:00}:{drill.Tick / 30 % 60:00}",
                drill.Paused ? Amber : Quiet, 127);
            hud.Text(new Rect(464, 0, 374, 65), $"BEACON   {drill.BeaconInside}/12    RESERVES   {drill.Rescued}/{drill.Units.Length - 12}",
                14, White, false, TextAnchor.MiddleLeft, true);
            hud.Label(w - 603, 22, server == null ? "•  OFFLINE" : server.Ready ? "•  DEDICATED" : "•  SYNCING", Mint, 122);
            hud.Button(new Rect(w - 474, 14, 103, 38), drill.Paused ? "Resume" : "Pause", TogglePause, active: drill.Paused);
            hud.Button(new Rect(w - 361, 14, 100, 38), muted ? "Unmute" : "Sound", () => muted = !muted, active: !muted);
            hud.Button(new Rect(w - 251, 14, 92, 38), "Help", () => help = !help, active: help);
            hud.Button(new Rect(w - 149, 14, 127, 38), "Admin   F2", ToggleAdmin, active: admin);
        }

        private void Mission()
        {
            float centre = hud.W * .5f;
            string title, body;
            Color stripe = Mint;
            if (drill.Lost > 0)
            {
                title = $"{drill.Lost} lost at the crossing";
                body = "Bring the survivors home or restart.";
                stripe = Amber;
            }
            else if (success)
            {
                title = drill.SafeNow ? "Everyone made it" : "Rescue complete";
                body = drill.SafeNow ? $"All {drill.Units.Length:N0} safe   /   {drill.Caught} tether recoveries" :
                    $"First secured at {drill.SecuredAt / 30f:0.0}s    /    Free command";
            }
            else if (drill.Holding > 0)
            {
                title = $"{drill.Holding:N0} waiting for a route";
                body = drill.North == Passage.Unknown ? "Scout the north bank to verify a detour." :
                    drill.North == Passage.Closed ? "Open the north route in Admin." : "Set standing orders to Safe detour.";
                stripe = Amber;
            }
            else if (drill.BeaconInside < Drill.SquadSize && drill.Squads[0].Intent != Intent.Garrison)
            {
                title = "Secure East Relay";
                body = "Select Beacon, then click the relay or press G.";
            }
            else if (!drill.Dispatched && drill.Units.Length > Drill.SquadSize)
            {
                title = "Bring the reserves across";
                body = "Send the convoy. Watch the main span.";
            }
            else if (drill.KnownDown)
            {
                title = $"Span lost   /   {drill.Caught:N0} recovered";
                body = $"North route assigned to {drill.Rerouted:N0}.";
                stripe = Amber;
            }
            else
            {
                title = "Watch the crossing";
                body = rig.Follow ? "Press Tab to swap the two views." : "Press F to follow veteran Iona Vale.";
            }
            var card = new Rect(22, 88, 378, 87);
            hud.Card(card);
            hud.Fill(new Rect(22, 88, 4, 87), stripe);
            hud.Text(new Rect(43, 97, 345, 35), title, 21, White, true);
            hud.Text(new Rect(43, 130, 345, 30), body, 16, Quiet);
            if (!drill.Dispatched && drill.Units.Length > Drill.SquadSize && drill.Lost == 0)
                hud.Button(new Rect(22, 182, 222, 42), "Send reserves    R", Dispatch, drill.Squads[0].Intent == Intent.Garrison);
            if (success || drill.Lost > 0)
                hud.Button(new Rect(22, 182, 222, 42), "Run again", () => Restart(0, false), true);
            if (drill.Paused && !admin)
                hud.Button(new Rect(centre - 125, 86, 250, 37), "II   Paused   /   Space", TogglePause, active: true);
            if (messageEnd > Time.unscaledTime)
            {
                var strip = new Rect(centre - 263, hud.H - 215, 526, 34);
                hud.Fill(strip, Panel);
                hud.Text(strip, message, 16, signal, true, Mid);
            }
        }

        private void MapLabels()
        {
            if (rig.Distance < 26) return;
            hud.Reserve(new Rect(20, 86, 382, drill.Dispatched ? 92 : 140));
            if (rig.Follow && !admin) hud.Reserve(new Rect(hud.W - 412, 86, 394, 266));
            if (admin) hud.Reserve(new Rect(hud.W - 457, 70, 442, 728));
            void Pin(Vector3 at, string name, Color tint, Action act, float width)
            {
                if (!hud.Project(rig.Tactical, at, out Vector2 p)) return;
                var tag = new Rect(p.x - width * .5f, p.y - 43, width, 26);
                if (!hud.Place(ref tag)) return;
                hud.Fill(tag, Panel);
                hud.Fill(new Rect(tag.x, tag.yMax - 2, width, 2), tint);
                if (tag.yMax >= p.y - 18) hud.Fill(new Rect(p.x - 1, tag.yMax, 2, 14), tint);
                hud.Text(tag, name, 13, tint, true, Mid);
                hud.Block(tag, act);
            }
            Pin(Relay + Vector3.up * 6.2f, drill.Inside == 0 ? "EAST RELAY   G" : $"EAST RELAY   /   {drill.Inside:N0}",
                Amber, Shelter, drill.Inside > 99 ? 174 : 142);
            Pin(Vector3.forward * 26, drill.North == Passage.Unknown ? "UNSCOUTED" :
                drill.North == Passage.Safe ? "NORTH SPAN" : "CLOSED", drill.North == Passage.Safe ? Mint : Amber,
                () => rig.Focus(new Vector3(0, 0, 26), 55), 114);
            if (drill.KnownDown) Pin(Vector3.zero, "SPAN LOST", Amber, () => rig.Focus(Vector3.zero, 45), 103);
            int labels = drill.Squads.Length <= 9 ? drill.Squads.Length : 1;
            for (int i = 0; i < labels; i++)
            {
                int id = i;
                int count = 0;
                Vector3 location = Vector3.zero;
                for (int j = id * Drill.SquadSize; j < Mathf.Min(drill.Units.Length, (id + 1) * Drill.SquadSize); j++)
                {
                    ref Walker item = ref drill.Units[j];
                    if (!item.Alive || item.State == Phase.Garrisoned) continue;
                    location += formation.Position(item, fraction, age);
                    count++;
                }
                if (count == 0) continue;
                Pin(location / count + Vector3.forward * 3.6f, $"{id + 1}   {GroupName(id).ToUpperInvariant()}",
                    Array.IndexOf(selection, id) >= 0 ? Mint : White, () => Pick(id, Shift), 109);
            }
        }

        private void Feed()
        {
            float x = hud.W - 410, y = 88;
            hud.Card(new Rect(x, y, 388, 261));
            hud.Fill(new Rect(x, y, 3, 261), Amber);
            hud.Label(x + 16, y + 8, rig.Swapped ? "COMMAND VIEW   /   CLICK TO SWAP" :
                $"{Name(followed).ToUpperInvariant()}    /    {drill.Units[followed].Health} HP", Amber, 284);
            hud.Button(new Rect(x + 274, y + 4, 69, 28), "Swap", () => rig.Track(true, !rig.Swapped), size: 14);
            hud.Button(new Rect(x + 350, y + 4, 31, 28), "×", () => rig.Track(false), size: 18);
            var frame = new Rect(x + 10, y + 39, 370, 208);
            Graphics.DrawTexture(hud.Actual(frame), rig.Inset, rig.Feed);
            hud.Block(frame, () => rig.Track(true, !rig.Swapped));
        }

        private void CommandBar()
        {
            float w = hud.W, y = hud.H - 144;
            hud.Fill(new Rect(0, y, w, 144), Panel);
            hud.Fill(new Rect(0, y, w, 1), Hair);
            hud.Block(new Rect(0, y, w, 144));
            if (selection.Length == 0)
            {
                hud.Text(new Rect(26, y + 6, 600, 55), "Click a squad or drag a selection", 23, White, true);
                hud.Button(new Rect(26, y + 68, 230, 46), "Select Beacon    1", () => Pick(0, false), true);
                hud.Button(new Rect(274, y + 68, 210, 46), "Follow Iona    F", () => Follow(0));
                return;
            }
            int squad = selection[0];
            ref Walker member = ref drill.Units[inspecting];
            string state = member.ExitAt > 0 ? "Exiting" : member.State.ToString();
            int n = Mathf.Min(12, drill.Units.Length - squad * 12);
            string summary = selection.Length > 1 ? $"{selection.Length:N0} squads" : $"{GroupName(squad)}    /    {n}";
            hud.Text(new Rect(25, y + 10, 311, 44), summary, 25, White, true);
            hud.Label(26, y + 58, $"{Name(inspecting)}   ·   {state}", member.State == Phase.Holding ? Amber : Mint, 310);
            hud.Text(new Rect(26, y + 83, 302, 31), $"{member.Health}/{drill.Rules.integrity} HP       {member.Experience} XP", 17, White);
            hud.Fill(new Rect(26, y + 120, 253, 4), Hair);
            hud.Fill(new Rect(26, y + 120, 253 * member.Health / (float)drill.Rules.integrity, 4), Mint);

            hud.Label(333, y + 14, "MEMBERS   /   INSPECT", Quiet);
            for (int j = 0; j < n; j++)
            {
                int id = squad * 12 + j;
                Rect area = new Rect(333 + (j % 6) * 52, y + 44 + j / 6 * 43, 46, 37);
                hud.Button(area, $"{j + 1:00}", () => { inspecting = id; roster = true; }, active: id == inspecting);
                if (drill.Units[id].Health < drill.Rules.integrity)
                    hud.Fill(new Rect(area.x, area.yMax - 3, area.width, 3), Amber);
            }
            float x = w - 760;
            hud.Label(x, y + 14, "SQUAD ORDERS", Quiet);
            hud.Button(new Rect(x, y + 44, 173, 44), "Garrison    G", Shelter, true);
            hud.Button(new Rect(x + 184, y + 44, 120, 44), "Stop    H",
                () => Send(new Order(Command.Stop, 0, 0, selection)));
            hud.Button(new Rect(x + 315, y + 44, 195, 44), "Follow Iona    F", () => Follow(0), active: rig.Follow && followed == 0);
            hud.Button(new Rect(x + 521, y + 44, 214, 44), Stances[(int)drill.Squads[squad].Policy] + "    T", PolicyChange);
            string hint = rig.Swapped ? "Field camera    ·    Tab to return to command view    ·    F8 hides the interface" :
                rig.Channel ? "River camera   ·   X return   ·   Q/E orbit   ·   Scroll zoom   ·   F8 hide HUD" :
                "Right-click to move    ·    Scroll to zoom    ·    WASD to pan    ·    X for river";
            hud.Text(new Rect(x, y + 94, 740, 35), hint, 16, Quiet);
        }

        private ulong cachedTimeline;
        private string fieldLog = "";
        private string Events(ulong timeline)
        {
            if (timeline == cachedTimeline) return fieldLog;
            cachedTimeline = timeline;
            fieldLog = "";
            while (timeline > 0)
            {
                Record entry = (Record)(1 << ((int)(timeline & 15) - 1));
                string result = fieldLog.Length == 0 ? entry.ToString() : entry + ", " + fieldLog;
                if (result.Length > 82) { fieldLog = "… " + fieldLog; break; }
                fieldLog = result;
                timeline >>= 4;
            }
            return fieldLog;
        }

        private void Roster()
        {
            ref Walker member = ref drill.Units[inspecting];
            float x = 24, y = hud.H - 411;
            hud.Card(new Rect(x, y, 408, 254));
            int serial = inspecting + 1;
            string identity = drill.Units.Length >= 1000 ?
                $"ID {serial:0000}   /   PLATE SUFFIX {serial % 1000:000}" : $"FIELD LOG   /   {serial:0000}";
            hud.Label(x + 18, y + 12, identity, Mint, 335);
            hud.Button(new Rect(x + 359, y + 9, 34, 31), "×", () => roster = false);
            hud.Text(new Rect(x + 18, y + 37, 360, 38), Name(inspecting), 24, White, true);
            hud.Text(new Rect(x + 18, y + 76, 377, 28),
                $"{member.Health} HP    /    {member.Experience} XP    /    {member.State}", 16, White);
            hud.Text(new Rect(x + 18, y + 106, 374, 36), $"Last event   ·   {member.LastEvent}   at   {member.LastEventTick / 30f:0.0}s", 16, Quiet);
            string log = Events(member.Timeline);
            int split = log.Length > 48 ? log.LastIndexOf(',', 48) : -1;
            hud.Text(new Rect(x + 18, y + 139, 374, 23), split < 0 ? log : log.Substring(0, split), 14, Mint);
            if (split >= 0) hud.Text(new Rect(x + 18, y + 160, 374, 23), log.Substring(split + 2), 14, Mint);
            hud.Button(new Rect(x + 18, y + 190, 165, 46), rig.Follow && followed == inspecting ? "End feed" : "Follow",
                () => Follow(inspecting), enabled: member.Alive);
            hud.Button(new Rect(x + 195, y + 190, 191, 46), "Locate", () =>
            {
                Walker person = drill.Units[inspecting];
                rig.Focus(person.State == Phase.Garrisoned ? Relay : formation.Position(person, fraction, age), 32);
                roster = false;
            });
        }

        private void HelpPanel()
        {
            float x = (hud.W - 626) * .5f, y = (hud.H - 516) * .5f;
            hud.Card(new Rect(x, y, 626, 516));
            hud.Text(new Rect(x + 30, y + 18, 544, 52), "Bring everyone home", 28, White, true);
            string[] rows =
            {
                "1    Select Beacon. Press G to garrison all twelve at East Relay.",
                "2    Send reserves with R. The main span will give way under load.",
                "3    Follow Iona with F. Tab swaps the inset and command view.",
                "4    Select a reserve squad with 2–4 and right-click to redirect it.",
                "5    Secure Beacon and bring all reserves to the east bank.",
                "The closest bank retrieves anyone on the span. Health may fall.",
                "T toggles standing orders. A safe detour requires a known route.",
                "Shift-click to add squads. H stops them. I opens a member log.",
                "WASD pans. Q/E rotate. C centers. X river camera. F8 hides HUD.",
                "Space pauses. F2 opens the admin panel for replays and settings."
            };
            for (int i = 0; i < rows.Length; i++)
                hud.Text(new Rect(x + 30, y + 77 + i * 35, 572, 32), rows[i], 17, i < 5 ? White : Quiet);
            hud.Button(new Rect(x + 30, y + 447, 210, 44), "Back to field", () => help = false, true);
            hud.Button(new Rect(x + 354, y + 447, 240, 44),
                Screen.fullScreenMode == FullScreenMode.Windowed ? "Full screen   F11" : "Windowed   F11", ToggleWindow);
        }

        partial void EndFrame();
    }
}
