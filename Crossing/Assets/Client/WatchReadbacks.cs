#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
#nullable enable
using System;
using System.Collections;
using System.IO;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using Source = Crossing.WatchReadbackOrder.Source;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        // A frame owns its display conversion until the GPU finishes. The scene
        // target may be rendered again as soon as its blit has been submitted.
        private sealed class WatchReadbacks : IDisposable
        {
            private sealed class Slot : WatchReadbackSlot
            {
                internal NativeArray<Color32> pixels;
                internal RenderTexture? display;
                internal bool ready, failed, bgra;
                internal int width, height;
                internal object? row;
                internal Source source;
                internal Action<byte[], string>? publish;
                internal string? reference, referencePixels;

                internal Slot() : base(Debug.LogException) { }

                internal void Submit(int frame)
                {
                    // The order requires strictly increasing frame numbers.
                    // Only this slot and a scalar ticket survive cancellation.
                    Begin(frame);
                    AsyncGPUReadbackRequest request;
                    try
                    {
                        request = AsyncGPUReadback.RequestIntoNativeArray(ref pixels, display!, 0,
                            result => Complete(frame, result));
                    }
                    catch { Finish(frame); throw; }
                    if (!request.hasError) return;
                    if (request.done) Finish(frame);
                    throw new InvalidDataException("Rejected Watch readback " + source.Label);
                }

                // Request status expires in the next player frame. Retain the
                // result here, but perform all publication from the coroutine.
                private void Complete(int frame, AsyncGPUReadbackRequest result)
                {
                    if (!result.done || !Finish(frame)) { failed = true; return; }
                    failed |= result.hasError || result.layerCount != 1 ||
                        result.layerDataSize != pixels.Length * 4;
                    if (!failed) { width = result.width; height = result.height; }
                    ready = true;
                }

                protected override void ReleaseDisplay()
                {
                    var owned = display;
                    display = null;
                    if (owned != null) RenderTexture.ReleaseTemporary(owned);
                }

                protected override void DisposePixels()
                {
                    if (pixels.IsCreated) pixels.Dispose();
                }

                protected override void ForgetPublication()
                {
                    row = null;
                    publish = null;
                    reference = referencePixels = null;
                    source = default;
                    ready = failed = false;
                }
            }

            private readonly string mode = Environment.GetEnvironmentVariable("CROSSING_READBACK") ??
                (SystemInfo.supportsAsyncGPUReadback ? "async" : "sync");
            private readonly WatchReadbackOrder order = new();
            private readonly Slot[] slots = new Slot[WatchReadbackOrder.Capacity];
            private StreamWriter? audit;
            private byte[] rgb = Array.Empty<byte>();
            private Color32[] colors = Array.Empty<Color32>();

            internal WatchReadbacks(string folder)
            {
                Debug.Log("Ridge readback " + mode);
                if (mode == "sync") return;
                if (mode != "async" && mode != "verify") throw new ArgumentException("Invalid CROSSING_READBACK.");
                if (!SystemInfo.supportsAsyncGPUReadback) throw new NotSupportedException("No asynchronous readback.");
                for (int i = 0; i < slots.Length; i++) slots[i] = new Slot();
                audit = new StreamWriter(File.Open(Path.Combine(folder, "readback.jsonl"), FileMode.CreateNew))
                    { AutoFlush = true };
            }

            internal void Capture(RenderTexture target, int generation, string label, int frame, object row,
                                  Action<byte[], string> publish)
            {
                if (frame != Time.frameCount) throw new InvalidDataException("Stale Watch draw " + label);
                if (mode == "sync")
                {
                    var image = WatchImage(target, out string raw);
                    publish(image, raw);
                    return;
                }

                while (order.Pending && slots[order.Head].ready) Publish();
                order.RequireRoom(frame, label);

                var display = ViewRig.DisplayCopy(target);
                try
                {
                    var source = new Source(frame, generation, label, JsonUtility.ToJson(row),
                        display.width, display.height, display.graphicsFormat.ToString());
                    var slot = slots[order.Reserve(source)];
                    slot.source = source;
                    slot.row = row;
                    slot.publish = publish;
                    slot.display = display;
                    display = null;
                    if (mode == "verify")
                    {
                        var image = ReadWatchDisplay(slot.display, out string raw);
                        slot.reference = WatchDigest(image);
                        slot.referencePixels = raw;
                    }
                    int length = checked(source.Width * source.Height);
                    if (!slot.pixels.IsCreated || slot.pixels.Length != length)
                    {
                        if (slot.pixels.IsCreated) slot.pixels.Dispose();
                        slot.pixels = new NativeArray<Color32>(length, Allocator.Persistent,
                            NativeArrayOptions.UninitializedMemory);
                    }
                    // Read native bytes without an additional transfer-function conversion.
                    slot.bgra = slot.display.graphicsFormat switch
                    {
                        GraphicsFormat.R8G8B8A8_SRGB or GraphicsFormat.R8G8B8A8_UNorm => false,
                        GraphicsFormat.B8G8R8A8_SRGB or GraphicsFormat.B8G8R8A8_UNorm => true,
                        _ => throw new NotSupportedException("Unsupported Watch format " + source.Format)
                    };
                    slot.Submit(source.Frame);
                }
                finally { if (display != null) RenderTexture.ReleaseTemporary(display); }
            }

            private void Publish()
            {
                var slot = slots[order.Head];
                var source = slot.source;
                var actual = new Source(source.Frame, source.Generation, source.Label, JsonUtility.ToJson(slot.row),
                    slot.width, slot.height, slot.display!.graphicsFormat.ToString());
                order.Publish(actual, !slot.ready || slot.failed, () =>
                {
                    if (colors.Length != slot.pixels.Length)
                    {
                        colors = new Color32[slot.pixels.Length];
                        rgb = new byte[colors.Length * 3];
                    }
                    slot.pixels.CopyTo(colors);
                    int j = 0;
                    if (slot.bgra)
                        foreach (var c in colors) { rgb[j++] = c.b; rgb[j++] = c.g; rgb[j++] = c.r; }
                    else
                        foreach (var c in colors) { rgb[j++] = c.r; rgb[j++] = c.g; rgb[j++] = c.b; }
                    var frame = new Texture2D(source.Width, source.Height, TextureFormat.RGB24, false);
                    try
                    {
                        frame.LoadRawTextureData(rgb);
                        var image = EncodeWatchFrame(frame, out string raw);
                        string png = WatchDigest(image);
                        audit!.WriteLine(JsonUtility.ToJson(new Readback {
                            mode = mode, name = source.Label, frame = source.Frame, generation = source.Generation,
                            published = Time.frameCount, width = source.Width, height = source.Height,
                            format = source.Format, frameSha256 = png, pixelsSha256 = raw,
                            controlFrame = slot.reference ?? "", controlPixels = slot.referencePixels ?? ""
                        }));
                        if (mode == "verify" && (raw != slot.referencePixels || png != slot.reference))
                            throw new InvalidDataException("Watch RGB or PNG parity failed " + source.Label);
                        slot.publish!(image, raw);
                    }
                    finally { Destroy(frame); }
                });
                slot.Published();
            }

            [Serializable] private sealed class Readback
            {
                public string mode = "", name = "", format = "", frameSha256 = "", pixelsSha256 = "",
                    controlFrame = "", controlPixels = "";
                public int frame, generation, published, width, height;
            }

            internal IEnumerable Drain()
            {
                int start = Time.frameCount;
                while (order.Pending)
                {
                    if (slots[order.Head].ready) Publish();
                    else if (Time.frameCount - start >= 240)
                        throw new TimeoutException("Late Watch readback " + order.First.Label);
                    else yield return null;
                }
                order.RequireDrained();
            }

            public void Dispose()
            {
                var writer = audit;
                if (writer == null) return;
                audit = null;
                WatchReadbackSlot.Close(slots, writer, Debug.LogException);
            }
        }
    }
}
#endif
