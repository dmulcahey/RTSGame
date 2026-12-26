#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Crossing
{
    // One history per real lens. Cuts survive frames without a drawable or a
    // submission. Unity increments resetHistoryFrames on every true assignment,
    // so coalesce all cuts and arm once, on the render that will consume them.
    internal sealed class RidgeMetalHistory : IDisposable
    {
        private sealed class State
        {
            internal bool Pending=true;
            internal ulong Cut;
            internal RidgeMetalHistory? Reader;
        }
        private static readonly ConditionalWeakTable<Camera,State> Lenses=new();
        // Draw producers run before the render callback consumes Pending.
        // Reading this serial neither arms the reset nor claims its ownership.
        internal static ulong CutSerial(Camera lens) =>
            Lenses.TryGetValue(lens,out var state) ? state.Cut : 0;

        internal static void Cut(Camera lens)
        {
            if (!lens) return;
            var state=Lenses.GetValue(lens,static _ => new State());
            state.Cut=checked(state.Cut+1);
            state.Pending=true;
            state.Reader?.Forget();
        }

        private readonly Camera lens;
        private readonly State state;
        private DuelView? previous;
        private RenderTexture? surface;
        private int width, height;
        private float scale;
        private bool inFlight;
        internal int Generation { get; private set; }
        internal bool Reset { get; private set; }
        internal const string Temporal="apple.metalfx-temporal";
        internal const string Automatic="unity.auto";

        // At native scale URP can start without an active upscaler. Its
        // camera path then resolves the automatic spatial filter. Restore
        // that same choice after borrowing the pipeline for this lens.
        internal static string? RestoreId(string name, IReadOnlyList<string> available)
        {
            string? id=null;
            for (int i=0;i<available.Count;i++)
            {
                string key=available[i];
                if (name.Length==0)
                {
                    if (key==Automatic) return key;
                    continue;
                }
                if (!UpscalerRegistry.s_RegisteredUpscalers.TryGetValue(key,out var row) ||
                    row.DisplayName!=name) continue;
                if (id!=null) return null; // Ambiguous third-party display name.
                id=key;
            }
            return id;
        }

        internal RidgeMetalHistory(Camera camera)
        {
            lens=camera;
            state=Lenses.GetValue(camera,static _ => new State());
            if (state.Reader!=null) throw new InvalidOperationException("Overlapping temporal camera owners.");
            state.Reader=this;
            state.Pending=true;
        }

        private void Forget() => previous=null;

        // The published reports already own immutable authorized memberships.
        // Reuse their id lookup and stop at the first lost identity.
        private static bool LostVisible(DuelView prior,DuelView report)
        {
            if (ReferenceEquals(prior,report)) return false;
            foreach (var actor in prior.Contacts)
            {
                if (actor.Health<=0 || actor.Concealed) continue;
                var current=report.ReportedContact(actor.Id);
                if (current==null || current.Health<=0 || current.Concealed ||
                    !new RidgeActorKey(prior,actor).Equals(new RidgeActorKey(report,current))) return true;
            }
            return false;
        }

        internal void Prepare(DuelView report, bool cut, float requestedScale)
        {
            if (state.Reader!=this || inFlight)
                throw new InvalidOperationException("Stale or overlapping camera history.");
            int w=lens.pixelWidth,h=lens.pixelHeight;
            bool reset=state.Pending || cut || previous==null || !RidgeSelection.SameSession(previous,report) ||
                previous.PublicAudience!=report.PublicAudience || previous.Seat!=report.Seat ||
                previous.Tick>report.Tick || surface!=lens.targetTexture || w!=width || h!=height ||
                requestedScale!=scale || LostVisible(previous,report);
            previous=report;
            surface=lens.targetTexture;
            width=w;
            height=h;
            scale=requestedScale;
            Reset=reset;
            state.Pending=false;
            inFlight=true;
        }

        internal void Arm(UniversalAdditionalCameraData data)
        {
            if (state.Reader!=this || !inFlight || state.Pending || data.gameObject!=lens.gameObject)
                throw new InvalidOperationException("Cut or lens changed during temporal submission.");
            if (Reset && !data.resetHistory) data.resetHistory=true;
        }

        internal void Complete(bool observedReset)
        {
            if (state.Reader!=this || !inFlight || state.Pending || Reset && !observedReset)
                throw new InvalidOperationException("Temporal history failed to reset at the camera boundary.");
            if (observedReset) Generation=checked(Generation+1);
            inFlight=false;
        }

        public void Dispose()
        {
            if (state.Reader!=this) return;
            state.Reader=null;
            state.Pending=true;
            inFlight=false;
            Forget();
        }

        // Select on the owning camera only. The graph witness separately
        // validates context creation, actual output, resolution and reset.
        internal static void Select(UniversalRenderPipeline urp, UniversalRenderPipelineAsset asset,
                                    string id,float renderScale)
        {
            asset.renderScale=renderScale;
            if (asset.renderScale!=renderScale || !urp.SetUpscaler(id))
                throw new InvalidOperationException($"Requested upscaler {id} or scale {renderScale} unavailable.");
        }
    }
}
