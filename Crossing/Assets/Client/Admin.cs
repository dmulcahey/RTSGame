#nullable enable
using System;
using UnityEngine;
using static Crossing.FieldHud;

namespace Crossing
{
    public sealed partial class CommandPost
    {
        private void ConsolePanel()
        {
            float x = hud.W - 455, y = 74;
            const int inset = 18;
            hud.Card(new Rect(x, y, 438, 719));
            hud.Text(new Rect(x + inset, y + 8, 300, 44), "Exercise controls", 23, White, true);
            hud.Button(new Rect(x + 382, y + 12, 39, 33), "×", ToggleAdmin, size: 20);
            x += inset;
            hud.Button(new Rect(x, y + 60, 129, 40), drill.Paused ? "Resume" : "Pause", TogglePause, active: drill.Paused);
            hud.Button(new Rect(x + 138, y + 60, 116, 40), "Step   .", () => Send(new Order(Command.Advance)), enabled: drill.Paused);
            hud.Button(new Rect(x + 263, y + 60, 139, 40), "Break span", () => Send(new Order(Command.Collapse)), enabled: !drill.KnownDown);
            hud.Label(x, y + 107, $"ARMY   /   {drill.Units.Length:N0}      CHANGING SIZE RESTARTS", Quiet, 410);
            for (int i = 0; i < Sizes.Length; i++)
            {
                int count = Sizes[i];
                hud.Button(new Rect(x + i % 4 * 102, y + 135 + i / 4 * 38, 96, 34), $"{count:N0}",
                    () => Restart(count, false), active: count == drill.Units.Length);
            }
            hud.Label(x, y + 215, "NORTH DETOUR", Quiet);
            for (int i = 0; i < Passages.Length; i++)
            {
                int option = i;
                hud.Button(new Rect(x + i * 137, y + 241, 129, 36), Passages[i],
                    () => Send(new Order(Command.North, option)), active: i == (int)drill.North);
            }
            void Adjust(int offset, string title, string value, Command type, int current, int step, int min, int max)
            {
                hud.Text(new Rect(x, y + offset, 160, 34), title, 17, White);
                hud.Button(new Rect(x + 178, y + offset, 46, 34), "−",
                    () => Send(new Order(type, Math.Max(min, current - step))), enabled: current > min);
                hud.Text(new Rect(x + 224, y + offset, 132, 34), value, 16, Mint, true, Mid);
                hud.Button(new Rect(x + 356, y + offset, 46, 34), "+",
                    () => Send(new Order(type, Math.Min(max, current + step))), enabled: current < max);
            }
            Rules rules = drill.Rules;
            Adjust(292, "Formation spacing", $"{rules.spacing * .001f:0.0} m", Command.Spacing, rules.spacing, 100, 1600, 2600);
            Adjust(333, "March speed", $"{rules.speed * .001f:0.0} m/s", Command.Speed, rules.speed, 500, 1000, 12000);
            Adjust(374, "Max health", $"{rules.integrity} HP", Command.Integrity, rules.integrity, 10, 20, 1000);
            Adjust(415, "Peak impact", $"{rules.impact}%", Command.Impact, rules.impact, 10, 0, 100);
            hud.Label(x, y + 463, "SESSION   /   SWITCHING HOST RESTARTS", Quiet, 410);
            hud.Button(new Rect(x, y + 490, 195, 38), "Offline", () => Session(false), active: server == null);
            hud.Button(new Rect(x + 206, y + 490, 196, 38), "Local dedicated", () => Session(true), active: server != null);
            var quality = RidgeLocalSettings.Quality;
            bool editable = !preferences.IsLocked(quality.Key);
            void Quality(bool high)
            {
                if (preferences.TrySet(quality.Key, high ? quality.Max : quality.Min)) rig.SetQuality(high);
            }
            hud.Button(new Rect(x, y + 537, 195, 38), "High quality", () => Quality(true), enabled: editable, active: rig.Quality);
            hud.Button(new Rect(x + 206, y + 537, 196, 38), "Performance", () => Quality(false), enabled: editable, active: !rig.Quality);
            hud.Label(x, y + 584, $"TICK {drill.Tick:N0}   MOVING {drill.Moving:N0}   HELD {drill.Holding:N0}", Mint, 408);
            hud.Label(x, y + 608, server == null ? $"SQUADS {drill.Squads.Length:N0}   QUEUED {drill.Waiting:N0}" :
                $"SERVER {server.ServerPid}    VERIFIED {server.Verified:N0}    REJECTS {server.Rejected}", Quiet, 408);
            hud.Button(new Rect(x, y + 649, 160, 49), "Restart", () => Restart(0, false));
            hud.Button(new Rect(x + 172, y + 649, 230, 49), "Replay collapse", () => Restart(0, true), true);
        }
    }
}
