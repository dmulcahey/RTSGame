#nullable enable
using System;
using System.Collections.Generic;
using System.Net.NetworkInformation;
using System.Threading.Tasks;
using UnityEngine;
using static Crossing.FieldHud;

namespace Crossing
{
    internal sealed partial class DuelDesk : MonoBehaviour
    {
        private readonly FieldHud ui = new FieldHud();
        private readonly List<string> addresses = new List<string> { "127.0.0.1" };
        private readonly HashSet<int> selected = new HashSet<int>();
        private CommandPost field = null!;
        private Action toggle = null!;
        private string executable = "", message = "";
        private DuelSession? session;
        // A retired host can outlive its desk when switching to the rescue
        // exercise. Only the Unity thread touches this shutdown handle.
        private static Task? retiring;
        private DuelView? view;
        private DuelStage stage = null!;
        private Hull featured = Hull.Patrol;
        private float resultTime;
        private Side side;
        private Arena map;
        private int address;
        private bool solo, confirming, dragging;
        private Vector2 start;
        private float until, nextShot;
        private AudioSource audioBus = null!;
        private AudioClip orderSound = null!, shotSound = null!;
        private static string NameOf(Side value) => value == Side.Custodians ? "Custodians" : "Far Shore";
        private Vector2 Pointer => new Vector2(FieldPixel.x, Screen.height - FieldPixel.y);
        private float Scale => FieldHud.LayoutScale(Screen.width, Screen.height);
        private static string ElapsedPlay(int ticks)
        {
            int seconds=ticks/Duel.Rate;
            return seconds<3600 ? $"{seconds/60:00}:{seconds%60:00}" :
                $"{seconds/3600}:{seconds/60%60:00}:{seconds%60:00}";
        }
        private Rect Board => new Rect((ui.W - 1350) * .5f, (ui.H - 600) * .5f, 1000, 600);

        internal void Open(CommandPost owner, string path, Action window)
        {
            Application.runInBackground = true;
            field = owner;
            toggle = window;
            if (ConfigureMatch(path, Environment.GetCommandLineArgs()))
                ridge = new RidgeField(transform,localSettings);
            else OpenLab();
            StartSound();
        }

        private void OpenLab()
        {
            var camera = gameObject.AddComponent<Camera>();
            camera.cullingMask = 0;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
            stage = new DuelStage(transform);
        }

        private void StartSound()
        {
            gameObject.AddComponent<AudioListener>();
            audioBus = gameObject.AddComponent<AudioSource>();
            orderSound = FieldSounds.Signal("Command", .15f, .05f, .04f, 430, 645);
            shotSound = FieldSounds.Signal("Pulse", .18f, .012f, .06f, 106, 72);
            try
            {
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                    if (nic.OperationalStatus == OperationalStatus.Up)
                        foreach (var endpoint in nic.GetIPProperties().UnicastAddresses)
                        {
                            string ip = endpoint.Address.ToString();
                            if (DuelSession.Allowed(ip) && !addresses.Contains(ip)) addresses.Add(ip);
                        }
            }
            catch (Exception e) { Debug.LogWarning(e.Message); }
        }

        private void Notice(string text)
        {
            message = text;
            until = Time.unscaledTime + 4;
        }

        internal DuelSession CreateSession(bool ai, string? invite = null)
        {
            var reports = localSettings.Reports;
            if (invite != null) return DuelSession.Join(side, invite, reports);
            return new DuelSession(executable, side, map, ai, addresses[address],
                ridge == null ? null : HostOptions(), ridge == null ? null : BoardOptions(), library, reports:reports);
        }

        private void Begin(bool ai, bool join = false)
        {
            solo = ai;
            message = "";
            try
            {
                session = CreateSession(ai, join ? GUIUtility.systemCopyBuffer ?? "" : null);
            }
            catch (Exception e) { Notice(e.Message); }
        }

        private void Leave()
        {
            flight.Reset();
            EndWatch();
            CloseLibrary();
            ClearMonitor();
            var previous = session;
            session = null;
            view = null;
            confirming = dragging = false;
            selected.Clear();
            if (ridge != null) ResetRidge();
            message = "";
            if (previous == null) return;

            // The worker owns this exact old session, never its replacement.
            Retire(Task.Run(previous.Dispose));
        }

        private static void Retire(Task stop)
        {
            if (retiring == null)
            {
                retiring = stop;
                Application.quitting += FinishRetiring;
            }
            else retiring = Task.WhenAll(retiring, stop);
        }

        private static void FinishRetiring()
        {
            if (retiring == null) return;
            Application.quitting -= FinishRetiring;
            var stop = retiring;
            retiring = null;
            try { stop.GetAwaiter().GetResult(); }
            catch (Exception e) { Debug.LogException(e); }
        }

        private void PruneLabSelection(DuelView snapshot) =>
            selected.RemoveWhere(id => Array.Find(snapshot.Units, u => u.Id == id) == null);

        private void OnDestroy()
        {
            Leave();
            if(monitor!=null) Destroy(monitor.gameObject);
            ridge?.Dispose();
            stage?.Dispose();
            if (terrain) Destroy(terrain);
            if (orderSound) Destroy(orderSound);
            if (shotSound) Destroy(shotSound);
        }

        private void OnApplicationQuit()
        {
            Leave();
            FinishRetiring();
        }

        private void LateUpdate()
        {
            if (ridge != null)
            {
                ridge.Present(view,side,watch!=null && watchPov==RidgeWatch.All,watch?.SpeedTenths??RidgeWatch.Minimum,
                    watch?.PlaybackPaused == true);
                ridge.CameraPath.Cutaway(view,CanCommand && !clean ? selected : null);
                RefreshMonitor();
                ObserveIssue();
                return;
            }
            if (!terrain || drawn != map) MakeChart();
            float width=1000*Scale, height=600*Scale;
            stage.SetViewport(new Rect((Screen.width-1350*Scale)/2,(Screen.height-height)/2,width,height));
            stage.Sync(view,side,featured,terrain!);
        }

        private void Update()
        {
            if (retiring?.IsCompleted == true) FinishRetiring();
            if (ridge==null && Input.GetKeyDown(KeyCode.F11)) toggle();
            PollLibrary();
            if (ridge==null && Input.GetKeyDown(KeyCode.M)) audioBus.mute = !audioBus.mute;
            if (watch!=null) { WatchUpdate(); return; }
            if (session != null)
            {
                try { session.Poll(); }
                catch (Exception e) { Leave(); Notice(e.Message); return; }
                var link = session.Link;
                // The reader publishes its terminal view before it closes.
                // Reading in reverse order cannot mistake a win for a drop.
                bool closed = link?.Closed == true;
                // Single drain for this desk. Present and HUD share this authorized snapshot.
                var latest = link?.Consume();
                if (latest != null && latest != view)
                {
                    if ((ridge != null) != (latest.Map == Arena.Ridge))
                    {
                        Leave(); Notice("Use the same mode on both Macs."); return;
                    }
                    if (view == null) { map = latest.Map; side = latest.Own; }
                    if (latest.Winner >= 0 && (view == null || view.Winner < 0))
                    {
                        matchNaming=false;
                        resultTime = Time.unscaledTime;
                        dragging = confirming = false;
                        selected.Clear();
                    }
                    bool first = view == null;
                    view = latest;
                    if (ridge == null) PruneLabSelection(latest);
                    else
                    {
                        RidgeSnapshot(latest, first);
                        if (first && continuedFrom!=null) AnnouncePosition(latest);
                    }
                    // Ridge plays the authorized impact stream separately.
                    if (ridge == null && Time.unscaledTime >= nextShot && Array.Exists(latest.Units, u => u.FiringAt >= 0))
                    {
                        audioBus.PlayOneShot(shotSound);
                        nextShot = Time.unscaledTime + .28f;
                    }
                }
                ReadOrders(link);
                if (closed && (view == null || view.Winner < 0))
                {
                    string reason = link!.Status;
                    Leave(); Notice(reason); return;
                }
            }
            if (ui.W == 0 || Scale <= 0 || (view != null && view.Winner >= 0 && Time.unscaledTime-resultTime < 1)) return;
            var pointer = Pointer;
            if (ridge != null) { RidgeInput(pointer); return; }
            if (Input.GetMouseButtonDown(0) && ui.Hit(pointer, true)) return;
            var v = view;
            if (v == null || v.Winner >= 0) return;
            if (Input.GetKeyDown(KeyCode.Escape)) { confirming = !confirming; dragging = false; }
            if (confirming) return;
            var p = pointer / Scale - Board.position;
            if (Input.GetKeyDown(KeyCode.A)) SelectAll(v);
            if (Board.Contains(pointer / Scale))
            {
                if (Input.GetMouseButtonDown(0)) { start = p; dragging = true; }
                if (v.Tick > 0 && Input.GetMouseButtonDown(1)) Move(v, p);
            }
            if (dragging && Input.GetMouseButtonUp(0))
            {
                dragging = false;
                if (!Input.GetKey(KeyCode.LeftShift) && !Input.GetKey(KeyCode.RightShift)) selected.Clear();
                bool single = Vector2.Distance(p, start) < 6;
                float best = 23;
                int nearest = -1;
                foreach (var u in v.Units)
                {
                    if (u.Seat != v.Seat) continue;
                    var pos = new Vector2(u.X, u.Y);
                    if (!single && Box(start, p).Contains(pos)) selected.Add(u.Id);
                    float distance = Vector2.Distance(pos, p);
                    if (distance < best) { nearest = u.Id; best = distance; }
                }
                if (single && nearest >= 0) selected.Add(nearest);
            }
        }

        private static Rect Box(Vector2 a, Vector2 b) => Rect.MinMaxRect(
            Mathf.Min(a.x,b.x), Mathf.Min(a.y,b.y), Mathf.Max(a.x,b.x), Mathf.Max(a.y,b.y));

        private void SelectAll(DuelView v)
        {
            if (ridge != null) { SelectMobile(false, false); return; }
            selected.Clear();
            foreach (var u in v.Units) if (u.Seat == v.Seat && u.Kind != Hull.Base) selected.Add(u.Id);
        }

        private bool Send(Directive order) =>
            !planning || order.Action==Maneuver.Concede ? Transmit(order) :
            order.Action==Maneuver.Pause ? order.Unit==0 && SubmitPendingPlan() : PlanOrder(order);

        private bool SendPlan(Directive[] orders,int tick)
        {
            var link=session?.Link;
            long now=System.Diagnostics.Stopwatch.GetTimestamp();
            if(link==null || !link.SubmitPlan(orders,tick,out long first)) return false;
            for(int i=0;i<orders.Length;i++) Submitted(link,first+i,orders[i],now);
            Submitted(link,first+orders.Length,new Directive(Maneuver.Pause,0),now);
            return true;
        }

        private bool Transmit(Directive order)
        {
            var link=session?.Link;
            long now=System.Diagnostics.Stopwatch.GetTimestamp();
            if (link!=null && link.Send(order,out long sequence))
            {
                if(ridge!=null) Submitted(link,sequence,order,now);
                return true;
            }
            Notice("Order could not be sent.");
            return false;
        }

        private void Move(DuelView v, Vector2 p)
        {
            int x = Mathf.RoundToInt(p.x), y = Mathf.RoundToInt(p.y);
            if (Battlefield.Blocked(map, x, y)) { Notice("Blocked terrain. Choose open ground."); return; }
            int count = 0;
            foreach (var u in v.Units)
            {
                if (!selected.Contains(u.Id) || u.Seat != v.Seat) continue;
                if (u.Kind == Hull.Base && !(v.Own == Side.FarShore && v.Plan == 2)) continue;
                if (!Send(new Directive(Maneuver.March, u.Id, x, y))) return;
                count++;
            }
            if (count > 0) audioBus.PlayOneShot(orderSound);
            else Notice("Select a mobile unit first. A selects all combat units.");
        }

        private void OnGUI()
        {
            if (Event.current.type != EventType.Repaint || Scale <= 0) return;
            ui.TextSize=ridge!=null ? keys.TextSize : 100;
            ui.Begin(Pointer);
            if (ridge != null) { DrawRidge(); DrawKeyboardAim(); ui.DrawFocus(); return; }
            var board = Board;
            ui.Fill(new Rect(0,0,ui.W,board.y),Ink);
            ui.Fill(new Rect(0,board.yMax,ui.W,ui.H-board.yMax),Ink);
            ui.Fill(new Rect(0,board.y,board.x,board.height),Ink);
            ui.Fill(new Rect(board.xMax,board.y,ui.W-board.xMax,board.height),Ink);
            DrawMap(board, view);
            float x = board.xMax + 36, y = board.y;
            ui.Label(board.x, y - 72, "THE CROSSING    /    TACTICAL COMMAND", Mint, 500);
            ui.Text(new Rect(board.x, y - 51, 900, 44), map == Arena.Narrows ? "The Narrows" : "The Divide", 32, White, true);
            ui.Button(new Rect(x, y - 65, 144, 36), audioBus.mute ? "Sound off" : "Sound on", () => audioBus.mute = !audioBus.mute);
            ui.Button(new Rect(x + 154, y - 65, 160, 36), "Window   F11", toggle);
            if (view == null) Lobby(x, y);
            else Orders(x, y, view);
            ui.Text(new Rect(board.x, board.yMax + 16, 1280, 36),
                Time.unscaledTime < until && message.Length > 0 ? message :
                view == null ? "Hold the five relay sites to fund your army. Destroy the rival base to win." :
                "Click or drag to select    /    Shift adds    /    A selects your army    /    Right-click to move    /    Units fire automatically",
                18, Time.unscaledTime < until ? Amber : Quiet);
        }

        private void Lobby(float x, float y)
        {
            var board=Board;
            ui.Label(board.x+20,board.y+20,"FIELD MODELS    /    "+NameOf(side).ToUpperInvariant(),Mint,400);
            string[] names = side == Side.Custodians ?
                new[] {"Service depot", "Bailiff", "Curfew"} : new[] {"Foundry", "Surveyor", "Eccentric"};
            for (int n=0;n<3;n++)
            {
                Hull kind=(Hull)n;
                ui.Button(new Rect(board.x+20+196*n,board.yMax-66,185,44),names[n]+"   /   "+kind,
                    () => featured=kind,active:featured==kind,size:15);
            }
            ui.Label(x, y, "01    CHOOSE A FACTION", Mint);
            ui.Button(new Rect(x, y + 37, 151, 48), "Custodians", () => side = Side.Custodians, side == Side.Custodians, session == null);
            ui.Button(new Rect(x+161, y + 37, 153, 48), "Far Shore", () => side = Side.FarShore, side == Side.FarShore, session == null);
            ui.Text(new Rect(x,y+94,320,64), side == Side.Custodians ?
                "Restore a district for relay income\nor build independent works." : "Anchor your kiln for income or\nkeep your foundry mobile.", 18, Quiet);
            if (session != null)
            {
                ui.Text(new Rect(x,y+202,315,48), session.Link?.Status ?? "Starting server…", 20, White, true);
                if (!solo && session.Invite.Length > 0 && session.Link?.Status == "Waiting for opponent")
                {
                    ui.Label(x,y+266, address == 0 ? "THIS MAC ONLY" : "LAN   " + addresses[address], address == 0 ? Amber : Mint, 314);
                    ui.Text(new Rect(x,y+365,315,52), address == 0 ?
                        "For another Mac, cancel and switch\nto a LAN address before hosting." :
                        "Share only on a trusted network.\nThe first guest takes the seat.", 16, Quiet);
                    ui.Button(new Rect(x,y+305,314,50), "Copy private link", () =>
                    { GUIUtility.systemCopyBuffer = session.Invite; Notice("Link copied. Your friend can join from the clipboard."); }, true);
                }
                ui.Button(new Rect(x,y+426,314,46), "Cancel", Leave);
                return;
            }
            ui.Label(x, y+180, "02    HOST MAP", Mint);
            ui.Button(new Rect(x,y+215,151,44), "Narrows", () => map = Arena.Narrows, active: map == Arena.Narrows);
            ui.Button(new Rect(x+161,y+215,153,44), "Divide", () => map = Arena.Divide, active: map == Arena.Divide);
            ui.Button(new Rect(x,y+295,314,54), "Skirmish vs AI", () => Begin(true), true);
            ui.Button(new Rect(x,y+373,314,38), address == 0 ? (addresses.Count == 1 ? "This Mac only   /   No LAN found" : "This Mac only   ›   Switch to LAN") : "Trusted LAN   " + addresses[address] + "   ›",
                () => address = (address + 1) % addresses.Count, enabled: addresses.Count > 1);
            ui.Button(new Rect(x,y+421,314,47), "Host human match", () => Begin(false));
            ui.Button(new Rect(x,y+478,314,47), "Join from clipboard", () => Begin(false, true));
            ui.Button(new Rect(x,y+556,314,44), "Rescue exercise", () =>
            { gameObject.SetActive(false); field.enabled = true; Destroy(gameObject); });
        }

        private void Orders(float x, float y, DuelView v)
        {
            bool district = v.Own == Side.Custodians;
            ui.Label(x,y,$"SEAT  {v.Seat + 1}    /    {ElapsedPlay(v.Tick)}", Mint);
            ui.Text(new Rect(x,y+32,315,48), NameOf(v.Own), 32, White, true);
            ui.Label(x,y+86,"AGAINST   " + NameOf(v.Rival).ToUpperInvariant(), Amber);
            if (v.Winner >= 0 || confirming)
            {
                string heading = v.Winner < 0 ? "Concede match?" : v.Winner == 2 ? "Draw" : v.Winner == v.Seat ? "Victory" : "Defeat";
                ui.Text(new Rect(x,y+169,314,60), heading, 32, White, true);
                if (v.Winner < 0)
                {
                    ui.Button(new Rect(x,y+256,314,50), "Keep playing", () => confirming = false, true);
                    ui.Button(new Rect(x,y+321,314,50), "Concede", () => Send(new Directive(Maneuver.Concede)));
                }
                else
                {
                    ui.Text(new Rect(x,y+240,314,60), $"Match ended at {ElapsedPlay(v.Tick)}", 18, Quiet);
                    ui.Button(new Rect(x,y+476,314,50), "Return to lobby", Leave, true, Time.unscaledTime-resultTime >= 1);
                }
                return;
            }
            int held = 0;
            foreach (int owner in v.Owners) if (owner == v.Seat) held++;
            ui.Text(new Rect(x,y+127,315,54), $"{v.Stock} alloy    /    {held} " + (held == 1 ? "relay" : "relays"), 23, Mint, true);
            int count = 0;
            foreach (var unit in v.Units) if (unit.Seat == v.Seat && unit.Kind != Hull.Base) count++;
            string plan = district ? (v.Plan == 1 ? "District" : "Isolated works") : (v.Plan == 1 ? "Anchored" : "Mobile");
            ui.Label(x,y+201, v.Plan == 0 ? "PERMANENT OPENING CHOICE" : $"{plan}    {count}/{Duel.Cap} deployed", Quiet, 315);
            if (v.Plan == 0)
            {
                ui.Button(new Rect(x,y+240,314,48), district ? "District   +2 / relay / sec" : "Anchor   +3 / sec", () => Send(new Directive(Maneuver.Commit,1)));
                ui.Button(new Rect(x,y+298,314,48), district ? "Isolated works   +2 / sec" : "Mobile foundry", () => Send(new Directive(Maneuver.Commit,2)));
            }
            else if (v.Tick == 0)
            {
                ui.Text(new Rect(x,y+240,314,100), "Opening locked.\nWaiting for opponent…", 20, Mint, true);
            }
            else
            {
                ui.Button(new Rect(x,y+240,314,48), "Patrol    /    40", () => Send(new Directive(Maneuver.Train,1)), enabled:count < Duel.Cap && v.Stock >= Duel.PatrolCost);
                ui.Button(new Rect(x,y+298,314,48), "Heavy    /    80", () => Send(new Directive(Maneuver.Train,2)), enabled:count < Duel.Cap && v.Stock >= Duel.HeavyCost);
            }
            ui.Button(new Rect(x,y+383,314,48), $"Select army   •   {selected.Count} selected", () => SelectAll(v));
            ui.Text(new Rect(x,y+451,314,76), v.Tick == 0 ? "Choose your opening.\nBoth choices start the clock." : "Claim relays within 45 m.\nDestroy the opposing base.\nRight-click its position to besiege.", 17, Quiet);
            ui.Button(new Rect(x,y+556,314,44), "Concede…", () => confirming = true);
        }
    }
}
