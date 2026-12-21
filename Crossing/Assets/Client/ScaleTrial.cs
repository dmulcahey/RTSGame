#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

namespace Crossing
{
    // Explicit, local-only instrumentation. Normal play does not start a trial.
    public sealed partial class CommandPost
    {
        private ScaleTrial? trial;
        private static double Clock => Time.realtimeSinceStartupAsDouble;
        private static double Monotonic => (double)System.Diagnostics.Stopwatch.GetTimestamp() /
                                           System.Diagnostics.Stopwatch.Frequency;
        private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

        // Scale and River retain the entire timing record until serialization.
        // Round-trip the raw duration so the parser can check clock boundaries.
        internal const string TimingColumns = "stamp,cpuMs,mainMs,renderMs,gpuMs,presentWaitMs," +
            "presentCalledStamp,completeStamp,firstSubmitStamp,gpuEvidence";

        internal static void WriteTiming(StreamWriter output, in FrameTiming sample, ulong frequency)
        {
            output.Write(Invariant($"{sample.frameStartTimestamp},{sample.cpuFrameTime:R},{sample.cpuMainThreadFrameTime:R},"));
            output.Write(Invariant($"{sample.cpuRenderThreadFrameTime:R},{sample.gpuFrameTime:R},{sample.cpuMainThreadPresentWaitTime:R},"));
            output.WriteLine(Invariant($"{sample.cpuTimePresentCalled},{sample.cpuTimeFrameComplete},{sample.firstSubmitTimestamp},{RidgeWorkload.InspectGpu(sample,frequency)}"));
        }

        private struct Interval
        {
            internal int Frame, Tick, Moving, Waiting, Displaced, Rendered, Inset;
            internal double Start, Sim, Draw, AckReady, Uptime;
            internal FrameTiming Native;
        }

        private struct Probe
        {
            internal int Frame, HudFrame, MotionFrame, StartTick, ActionTick, Members, Sequence, PingSequence, ActionSequence;
            internal double Click, ClickUptime, Dispatch, Hud, Ready, NextUpdate, Action, Motion;
            internal bool Complete => NextUpdate > 0 && Motion > 0;
        }

        // The trial redirects one complete squad on its own bank. Each member
        // must get closer to its assigned formation slot under the new order.
        private readonly struct ProbeMember
        {
            private readonly int x, z, goalX, goalZ;

            internal ProbeMember(in Walker w)
            {
                x = w.X;
                z = w.Z;
                goalX = w.GoalX;
                goalZ = w.GoalZ;
            }

            private static double Squared(double dx, double dz) => dx * dx + dz * dz;

            internal bool Advanced(in Walker w) =>
                w.Alive && w.GoalX == goalX && w.GoalZ == goalZ &&
                Squared(w.X - goalX, w.Z - goalZ) < Squared(x - goalX, z - goalZ);

            internal bool AdvancedInView(in Walker w, float blend, float incidentAge, Camera camera, FormationView formation)
            {
                Vector3 point = formation.Position(w, blend, incidentAge);
                float gx = goalX * ToMetres, gz = goalZ * ToMetres;
                if (Squared(point.x - gx, point.z - gz) >= Squared(x * ToMetres - gx, z * ToMetres - gz))
                    return false;
                Vector3 view = camera.WorldToViewportPoint(point);
                return view.z >= camera.nearClipPlane && view.z <= camera.farClipPlane &&
                    view.x >= 0 && view.x <= 1 && view.y >= 0 && view.y <= 1;
            }
        }

        private sealed class ScaleTrial
        {
            internal readonly int Cohorts, ProbeSquad;
            internal readonly HashSet<int> Sequences;
            internal readonly ProbeMember[] Members = new ProbeMember[Drill.SquadSize];
            internal int StartTick, IncidentTick, InsetAtStart, Width, Height, CameraFrame, CameraPing;
            internal bool Distinct, Done, Pending, VisualOnly;
            internal Vector2 Target;
            internal double DisplayDeadline;
            internal double Start, Now, Uptime, SimBegin, DrawBegin, DrawEnd, Ordered, OrderDone, Closed, Planned, Rescheduled, Diverted;
            internal int InitialMoving, MovingAtFailure, WaitingAtFailure, DisplacedAtFailure;
            internal int InitialOrders, IncidentOrders, LocalSquads, Eligible;
            internal readonly List<Interval> Intervals = new List<Interval>(3200);
            internal readonly FrameTiming[] Timings = new FrameTiming[1];
            internal readonly Probe[] Probes = new Probe[12];
            internal int ProbeId;
            internal static readonly int[] Slots = { 15, 43, 78, 107, 136, 166, 184, 199, 202, 220, 252, 292 };

            internal ScaleTrial(int cohorts, int army)
            {
                Cohorts = cohorts;
                Sequences = new HashSet<int>(cohorts + 1);
                ProbeSquad = army / Drill.SquadSize - 1;
            }
        }

        partial void StartMeasurements(string[] args)
        {
            int index = Array.IndexOf(args, "-crossing-scale");
            if (index < 0) return;
            int army = int.Parse(args[index + 1], CultureInfo.InvariantCulture);
            int cohorts = int.Parse(args[index + 2], CultureInfo.InvariantCulture);
            if (army < 144 || army > Drill.MaxExercise || cohorts < 1 ||
                cohorts > (army + Drill.SquadSize - 1) / Drill.SquadSize)
                throw new ArgumentException("Invalid scale fixture");
            trial = new ScaleTrial(cohorts, army)
            {
                Distinct = args[index + 3] == "distinct",
                VisualOnly = Array.IndexOf(args, "-order-proof") >= 0
            };
            WindowPointer.Start();
            rig.SetQuality(args[index + 4] == "quality");
            drill.Accept(new Order(Command.Restart, army));
            ResetView();
            rig.Survey(drill);
            rig.Track(true);
            StartCoroutine(CompleteFrames(trial));
        }

        private int CountTrialOrders(ScaleTrial t, out int localSquads)
        {
            t.Sequences.Clear();
            localSquads = 0;
            foreach (Squad squad in drill.Squads)
            {
                if (squad.Intent != Intent.Move || squad.Sequence <= 0) continue;
                t.Sequences.Add(squad.Sequence);
                if (squad.X <= -Drill.Bank) localSquads++;
            }
            return t.Sequences.Count;
        }

        private void RetireTrial(ScaleTrial t, string reason)
        {
            t.Done = true;
            Debug.LogError($"Scale trial stopped at tick {drill.Tick}, probe {t.ProbeId}. {reason}");
            if (t.Start > 0) SaveTrial(t);
            Application.Quit(3);
        }

        private bool DispatchProbe(ScaleTrial t, Vector2 point)
        {
            ref Probe sample = ref t.Probes[t.ProbeId];
            sample.Dispatch = Clock;
            sample.StartTick = drill.Tick;
            sample.Frame = Time.frameCount;
            cursor = point;
            if (selection.Length != 1 || selection[0] != t.ProbeSquad ||
                (cursor - t.Target).sqrMagnitude > 9 || !RightClick(cursor)) return false;
            Squad order = drill.Squads[t.ProbeSquad];
            Vector3 target = rig.Ground(point);
            if (order.Intent != Intent.Move || order.Sequence != drill.Sequence ||
                order.X != Mathf.RoundToInt(target.x * 1000) || order.Z != Mathf.RoundToInt(target.z * 1000))
                return false;
            sample.Sequence = order.Sequence;
            for (int i = 0; i < t.Members.Length; i++)
            {
                ref Walker w = ref drill.Units[t.ProbeSquad * Drill.SquadSize + i];
                if (w.State != Phase.Arrive || w.TargetX != w.GoalX || w.TargetZ != w.GoalZ) return false;
                t.Members[i] = new ProbeMember(w);
                sample.Members++;
            }
            t.Pending = false;
            t.ProbeId++;
            return true;
        }

        partial void BeforeInput()
        {
            ScaleTrial? t = trial;
            if (t == null || t.Done) return;
            t.Now = Clock;
            t.Uptime = Monotonic;
            FrameTimingManager.CaptureFrameTimings();
            if (Time.unscaledTime < 2f || Time.frameCount < 65) return;
            if (t.Start == 0)
            {
                if (t.DisplayDeadline == 0) t.DisplayDeadline = t.Now + RidgeDisplay.SwitchTimeoutSeconds;
                if (display.Switching && t.Now < t.DisplayDeadline) return;
                if (!display.Lock())
                {
                    RetireTrial(t, "Cannot establish a stable display mode.");
                    return;
                }
                t.Start = t.Now;
                t.StartTick = drill.Tick;
                t.Width = Screen.width;
                t.Height = Screen.height;
                t.InsetAtStart = rig.InsetFrames;
                t.Ordered = Clock;
                drill.Accept(new Order(Command.March, t.Cohorts, t.Distinct ? 1 : 0));
                t.OrderDone = Clock;
                t.InitialMoving = drill.Moving;
                t.InitialOrders = CountTrialOrders(t, out t.LocalSquads);
                Select(new[] { t.ProbeSquad });
            }
            if (!display.Locked)
            {
                RetireTrial(t, "Display changed during scale trial.");
                return;
            }
            if (Screen.width != t.Width || Screen.height != t.Height)
            {
                RetireTrial(t, $"Surface changed from {t.Width}x{t.Height} to {Screen.width}x{Screen.height}");
                return;
            }
            if (t.ProbeId > 0)
            {
                ref Probe previous = ref t.Probes[t.ProbeId - 1];
                if (previous.Ready > 0 && previous.NextUpdate == 0) previous.NextUpdate = t.Now;
            }
            int tick = drill.Tick - t.StartTick;
            if (tick >= 200 && t.Closed == 0)
            {
                t.MovingAtFailure = drill.Moving;
                t.WaitingAtFailure = drill.Waiting;
                t.DisplacedAtFailure = drill.Displaced;
                t.IncidentOrders = CountTrialOrders(t, out _);
                t.IncidentTick = drill.Tick;
                t.Closed = Clock;
                drill.Accept(new Order(Command.Collapse));
                t.Planned = Clock;
                t.Eligible = drill.Eligible;
            }
            if (t.Pending && WindowPointer.TryRight(out Vector2 point) && !DispatchProbe(t, point))
            {
                RetireTrial(t, $"Expected a full squad move at {t.Target}, got {point}");
                return;
            }
            if (t.Pending && t.Now - t.Probes[t.ProbeId].Click > 1)
            {
                RetireTrial(t, "No AppKit response to trial click");
                return;
            }
            if (!t.Pending && t.ProbeId < t.Probes.Length && tick >= ScaleTrial.Slots[t.ProbeId] &&
                (t.ProbeId == 0 || t.Probes[t.ProbeId - 1].Complete))
            {
                float sign = t.ProbeId % 2 == 0 ? 1 : -1;
                Vector3 command = new Vector3(Mathf.Clamp(rig.Centre.x - rig.Distance * .12f, -790, -35),
                    0, sign * Mathf.Min(600, rig.Distance * .10f));
                t.Target = rig.Tactical.WorldToScreenPoint(command);
                t.Pending = true;
                t.Probes[t.ProbeId].Click = Clock;
                t.Probes[t.ProbeId].ClickUptime = Monotonic;
                WindowPointer.SendTrialClick(t.Target);
            }
            t.SimBegin = Clock;
        }

        // Called immediately after each offline Step, including catch-up ticks.
        private void MeasureTrialStep()
        {
            ScaleTrial? t = trial;
            if (t == null || t.Done || t.Start == 0) return;
            if (t.Closed > 0 && t.Rescheduled == 0 && drill.Tick > t.IncidentTick)
                t.Rescheduled = Clock;
            if (t.Diverted == 0 && drill.FirstDetourTick >= 0) t.Diverted = Clock;
            if (t.ProbeId == 0) return;
            ref Probe sample = ref t.Probes[t.ProbeId - 1];
            if (sample.Action > 0 || drill.Tick <= sample.StartTick) return;
            int sequence = drill.Squads[t.ProbeSquad].Sequence;
            if (sequence != sample.Sequence) return;
            for (int i = 0; i < t.Members.Length; i++)
                if (!t.Members[i].Advanced(drill.Units[t.ProbeSquad * Drill.SquadSize + i])) return;
            sample.Action = Clock;
            sample.ActionTick = drill.Tick;
            sample.ActionSequence = sequence;
        }

        partial void BeforePresent()
        {
            if (trial != null) trial.DrawBegin = Clock;
        }

        partial void AfterSimulation()
        {
            if (trial != null) trial.DrawEnd = Clock;
        }

        partial void EndFrame()
        {
            if (trial == null || trial.Done || trial.ProbeId == 0) return;
            ref Probe sample = ref trial.Probes[trial.ProbeId - 1];
            if (sample.Ready > 0 || guide.PingFrame != Time.frameCount || guide.SubmittedPing != sample.Sequence)
                return;
            sample.HudFrame = Time.frameCount;
            sample.Hud = Clock;
        }

        private void TrialCameraRendered(ScriptableRenderContext context, Camera camera)
        {
            ScaleTrial? t = trial;
            if (t == null || t.Done || camera != rig.Tactical || camera.targetTexture != null) return;
            t.CameraFrame = Time.frameCount;
            t.CameraPing = guide.PingFrame == t.CameraFrame ? guide.SubmittedPing : 0;
        }

        private IEnumerator CompleteFrames(ScaleTrial t)
        {
            var wait = new WaitForEndOfFrame();
            RenderPipelineManager.endCameraRendering += TrialCameraRendered;
            try
            {
                while (!t.Done)
                {
                    yield return wait;
                    if (t.Done || t.Start == 0) continue;
                    CaptureInterval(t);
                    if (t.VisualOnly)
                    {
                        CaptureOrder(t);
                        if (drill.Tick - t.StartTick > 50 && !t.Done) RetireTrial(t, "Missing order proof");
                        continue;
                    }
                    if (drill.Tick - t.StartTick < 330) continue;
                    if (t.ProbeId != t.Probes.Length || !t.Probes[t.ProbeId - 1].Complete)
                    {
                        RetireTrial(t, "Incomplete order, ping or motion evidence");
                        yield break;
                    }
                    t.Done = true;
                    SaveTrial(t);
                    Debug.Log($"CROSSING FINISHED {t.Intervals.Count} frames, {t.ProbeId} orders, {drill.Caught} caught, {drill.Rerouted} diverted");
                    Application.Quit();
                }
            }
            finally
            {
                RenderPipelineManager.endCameraRendering -= TrialCameraRendered;
            }
        }

        // Separate replay for optical evidence. Encoding blocks the render
        // thread, so this branch never calls SaveTrial or exports any timing.
        private void CaptureOrder(ScaleTrial t)
        {
            if (t.ProbeId > 1 || (t.ProbeId == 0 && !t.Pending)) return;
            ref Probe p = ref t.Probes[0];
            bool accepted = t.ProbeId == 1 && p.Ready > 0 && p.HudFrame == Time.frameCount;
            if (!accepted && t.ProbeId != 0) return;
            if (!ReadyToCapture()) { t.Done = true; return; }
            string folder = Path.GetFullPath("Logs/OrderProof");
            Directory.CreateDirectory(folder);
            string stage = accepted ? "acknowledged" : "before";
            Texture2D frame = ScreenCapture.CaptureScreenshotAsTexture();
            File.WriteAllBytes(Path.Combine(folder, stage + ".png"), frame.EncodeToPNG());
            Destroy(frame);
            Debug.Log($"ORDER PROOF {stage} army={drill.Units.Length} frame={Time.frameCount} " +
                $"target={t.Target} screen={Screen.width}x{Screen.height} sequence={p.Sequence} ping={t.CameraPing}");
            if (!accepted) return;
            t.Done = true;
            Application.Quit();
        }

        private bool SquadMotionInView(ScaleTrial t)
        {
            for (int i = 0; i < t.Members.Length; i++)
            {
                ref Walker w = ref drill.Units[t.ProbeSquad * Drill.SquadSize + i];
                if (!t.Members[i].AdvancedInView(w, fraction, age, rig.Tactical, formation)) return false;
            }
            return true;
        }

        private void CaptureInterval(ScaleTrial t)
        {
            // WaitForEndOfFrame follows camera rendering and GUI. A physical
            // input-to-display measurement still requires an external capture.
            double ready = Clock;
            if (t.ProbeId > 0 && t.CameraFrame == Time.frameCount)
            {
                ref Probe sample = ref t.Probes[t.ProbeId - 1];
                if (sample.Ready == 0 && sample.HudFrame == t.CameraFrame && t.CameraPing == sample.Sequence)
                {
                    sample.PingSequence = t.CameraPing;
                    sample.Ready = ready;
                }
                if (sample.Motion == 0 && sample.Action > 0 && sample.Ready > 0 &&
                    drill.Squads[t.ProbeSquad].Sequence == sample.Sequence && SquadMotionInView(t))
                {
                    sample.Motion = ready;
                    sample.MotionFrame = t.CameraFrame;
                }
            }
            var item = new Interval
            {
                Frame = Time.frameCount,
                Tick = drill.Tick,
                Start = t.Now - t.Start,
                Uptime = t.Uptime,
                Sim = t.DrawBegin - t.SimBegin,
                Draw = t.DrawEnd - t.DrawBegin,
                AckReady = ready - t.Now,
                Moving = drill.Moving,
                Waiting = drill.Waiting,
                Displaced = drill.Displaced,
                Rendered = formation.Rendered,
                Inset = rig.InsetFrames - t.InsetAtStart
            };
            // A poll may return the same or a delayed frame. Preserve its own
            // timestamp for the parser, independently of this Update's frame.
            if (FrameTimingManager.GetLatestTimings(1, t.Timings) > 0) item.Native = t.Timings[0];
            t.Intervals.Add(item);
        }

        private void SaveTrial(ScaleTrial t)
        {
            string directory = Path.GetFullPath("Logs/Scale");
            Directory.CreateDirectory(directory);
            ulong frequency = FrameTimingManager.GetCpuTimerFrequency();
            using (var output = new StreamWriter(Path.Combine(directory, "frames.csv")))
            {
                output.WriteLine("frame,tick,startSec,stepMs,drawMs,readyMs,inTransit,queued,submitted,insets," +
                    "displaced,updateUptimeSec," + TimingColumns);
                foreach (Interval row in t.Intervals)
                {
                    output.Write(Invariant($"{row.Frame},{row.Tick},{row.Start:F8},{1000*row.Sim:F6},{1000*row.Draw:F6},"));
                    output.Write(Invariant($"{1000*row.AckReady:F6},{row.Moving},{row.Waiting},{row.Rendered},{row.Inset},{row.Displaced},{row.Uptime:F9},"));
                    WriteTiming(output, row.Native, frequency);
                }
            }
            using (var output = new StreamWriter(Path.Combine(directory, "orders.csv")))
            {
                output.WriteLine("frame,tick,actionTick,dispatchMs,hudMs,readyMs,nextUpdateMs,actionMs,motionReadyMs," +
                    "members,sequence,pingSequence,actionSequence,clickUptimeSec,ackFrame,motionFrame");
                foreach (Probe p in t.Probes)
                {
                    if (p.Click == 0) break;
                    output.Write(Invariant($"{p.Frame},{p.StartTick},{p.ActionTick},{1000*(p.Dispatch-p.Click):F6},"));
                    output.Write(Invariant($"{1000*(p.Hud-p.Click):F6},{1000*(p.Ready-p.Click):F6},{1000*(p.NextUpdate-p.Click):F6},"));
                    output.Write(Invariant($"{1000*(p.Action-p.Click):F6},{1000*(p.Motion-p.Click):F6},"));
                    output.Write(Invariant($"{p.Members},{p.Sequence},{p.PingSequence},{p.ActionSequence},"));
                    output.WriteLine(Invariant($"{p.ClickUptime:F9},{p.HudFrame},{p.MotionFrame}"));
                }
            }
            using (var output = new StreamWriter(Path.Combine(directory, "incident.csv")))
            {
                output.WriteLine("individuals,squads,cohorts,distinct,mode,width,height,startTick,incidentTick,observedTick," +
                    "detourTick,launchMs,resolveMs,scheduleMs,divertMs,initialMoving,atIncident,waiting,ordersAffected," +
                    "diverted,caught,lost,maxWaitTicks,tickHz,cpuHz,vsync,initialOrders,incidentOrders,eligible,displacedAtIncident,clamped,localSquads");
                string mode = rig.Quality ? "quality" : "performance";
                output.Write(Invariant($"{drill.Units.Length},{drill.Squads.Length},{t.Cohorts},{t.Distinct},{mode},"));
                output.Write(Invariant($"{t.Width},{t.Height},{t.StartTick},{t.IncidentTick},{drill.SeenAt},{drill.FirstDetourTick},"));
                output.Write(Invariant($"{1000*(t.OrderDone-t.Ordered):F6},{1000*(t.Planned-t.Closed):F6},"));
                output.Write(Invariant($"{1000*(t.Rescheduled-t.Closed):F6},{1000*(t.Diverted-t.Closed):F6},"));
                output.Write(Invariant($"{t.InitialMoving},{t.MovingAtFailure},{t.WaitingAtFailure},{drill.AffectedOrders},"));
                output.Write(Invariant($"{drill.Rerouted},{drill.Caught},{drill.Lost},{drill.LongestWait},"));
                output.Write(Invariant($"{Drill.Hz},{frequency},{FrameTimingManager.GetVSyncsPerSecond()},"));
                output.Write(Invariant($"{t.InitialOrders},{t.IncidentOrders},{t.Eligible},{t.DisplacedAtFailure},"));
                output.WriteLine(Invariant($"{drill.Clamped},{t.LocalSquads}"));
            }
        }
    }
}
