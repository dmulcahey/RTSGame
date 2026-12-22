#nullable enable
using System;
using Unity.Collections;
using UnityEngine;
using UnityEditor;
using Object = UnityEngine.Object;

namespace Crossing.Editor
{
    public sealed class RidgeTracePlayback
    {
        readonly GameObject parent = new GameObject("Ridge trace technical check") { layer = 8 };
        readonly RenderTexture target = new RenderTexture(256,256,24,RenderTextureFormat.ARGB32);
        readonly Texture2D colors = new Texture2D(256,256,TextureFormat.RGBA32,false);
        NativeArray<RidgeTraceSample> samples = new(RidgeEffects.TracePool.BatchLimit, Allocator.Persistent);
        readonly Bounds box = new Bounds(Vector3.zero,new Vector3(5,3,1));
        // The lens covers y = [-4, 4]. Include the offscreen prefix and the
        // visible last slot in the published world bounds during reactivation.
        readonly Bounds fullBox = new Bounds(new Vector3(0,3.5f,0),new Vector3(5,6,1));
        Bounds activeBounds;
        Camera lens = null!;
        RidgeTraceSink? sink;
        int stage, step;
        bool bad;
        public static void Run()
        {
            RidgeTraceGraphTests.Run();
            if (!Application.isBatchMode || Application.isPlaying) throw new Exception("Isolated Editor only");
            new RidgeTracePlayback().Start();
        }
        void Start()
        {
            lens = new GameObject("Trace camera").AddComponent<Camera>();
            lens.transform.SetParent(parent.transform,false);
            lens.transform.position = new Vector3(0,0,-10);
            lens.enabled = true;
            lens.orthographic = true;
            lens.orthographicSize = 4;
            lens.clearFlags = CameraClearFlags.SolidColor;
            lens.backgroundColor = Color.black;
            lens.cullingMask = 1 << 8;
            lens.allowHDR = false;
            lens.allowMSAA = false;
            lens.targetTexture = target;
            EditorApplication.update += Next;
            EditorApplication.QueuePlayerLoopUpdate();
        }

        void Next()
        {
            try
            {
                if (step == 0)
                {
                    if (stage == 0 || stage == 6)
                    {
                        sink?.Dispose();
                        sink = stage == 0 ? new RidgeTraceGraph(parent.transform, RidgeEffects.TracePool.BatchLimit) : new RidgeTraceParticles(parent.transform, RidgeEffects.TracePool.BatchLimit, lens);
                        if (!sink.Ready) throw new Exception("Unsupported sink " + sink.GetType().Name);
                    }
                    var phase = stage%6;
                    int count = phase == 4 ? samples.Length : phase == 1 ? 2 : phase == 2 ? 1 : 0;
                    activeBounds = phase == 4 ? fullBox : count > 0 ? box : default;
                    for (int i = 0; i < count; ++i)
                    {
                        // No earlier slot can satisfy the final-slot pixel assertion.
                        float y = phase == 4 ? (i == count - 1 ? 1 : 6) : i == 0 && phase == 1 ? 1 : -1;
                        samples[i] = new RidgeTraceSample { Start = new Vector3(-2,y,0), End = new Vector3(2,y,0), Width=.15f,
                            Duration=.055f, Seed=(uint)(42+i), Tick=51, Serial=42+i, Profile=(uint)(y==1?2:5) };
                    }
                    sink!.Present(samples,count,activeBounds);
                }
                if (step > 0 && sink!.Count > 0) sink.Present(samples,sink.Count,activeBounds);
                lens.Render();
                if (++step >= 16)
                {
                    var old = RenderTexture.active;
                    RenderTexture.active = target;
                    colors.ReadPixels(new Rect(0,0,256,256),0,0,false);
                    colors.Apply();
                    RenderTexture.active = old;
                    int top=0,bottom=0,other=0,left=256,right=-1,low=256,high=-1;
                    var pixels=colors.GetPixels32();
                    for(int i=0;i<pixels.Length;i++)
                    {
                        var c=pixels[i];
                        if (c.r+c.g+c.b<20) continue;
                        int x=i%256,y=i/256;
                        if (Mathf.Abs(y-160)<=6) top++;
                        else if (Mathf.Abs(y-96)<=6) bottom++;
                        else other++;
                        left=Mathf.Min(x,left);right=Mathf.Max(x,right);
                        low=Mathf.Min(y,low);high=Mathf.Max(y,high);
                    }
                    string alive = sink is RidgeTraceGraph graph ? graph.Effect!.aliveParticleCount.ToString() : "cpu";
                    var phase=stage%6;
                    bool valid=(top>0)==(phase==1 || phase==4) && (bottom>0)==(phase==1 || phase==2) && other==0;
                    if (sink is RidgeTraceGraph g)
                    {
                        var effect = g.Effect!;
                        if (g.Count > 0)
                        {
                            g.VerifyCapacity();
                            valid &= !effect.culled && effect.GetComponent<Renderer>().bounds == activeBounds;
                            valid &= effect.aliveParticleCount == samples.Length;
                        }
                        else valid &= !effect.gameObject.activeInHierarchy && effect.aliveParticleCount == 0;
                        if (phase == 4 || phase == 5)
                        {
                            int index = samples.Length - 1;
                            var last = new RidgeTraceSample[1];
                            g.Samples!.GetData(last, 0, index, 1);
                            bool reset = phase == 5;
                            bool match = last[0].Equals(reset ? default(RidgeTraceSample) : samples[index]);
                            valid &= match && g.Count == (reset ? 0 : samples.Length);
                            Debug.Log($"RIDGE_SLOT index={index} reset={reset} readback={match} live={g.Count} spawned={alive}");
                        }
                    }
                    if(phase==1 || phase==2 || phase==4) valid &= Mathf.Abs(left-64)<=3 && Mathf.Abs(right-191)<=3;
                    Debug.Log($"RIDGE_PIXEL stage={stage} top={top} bottom={bottom} other={other} x={left},{right} y={low},{high} alive={alive} ok={valid}");
                    bad |= !valid;
                    step=0;
                    if(++stage>=12) { Finish(!bad); return; }
                }
                EditorApplication.QueuePlayerLoopUpdate();
            }
            catch (Exception e) { Debug.LogException(e); Finish(false); }
        }
        void Finish(bool success)
        {
            EditorApplication.update -= Next;
            sink?.Dispose();
            if (samples.IsCreated) samples.Dispose();
            lens.targetTexture=null;
            Object.DestroyImmediate(parent);
            target.Release();
            Object.DestroyImmediate(target);
            Object.DestroyImmediate(colors);
            Debug.Log("RIDGE_PIXEL_RESULT " + success);
            EditorApplication.Exit(success?0:1);
        }
    }
}
