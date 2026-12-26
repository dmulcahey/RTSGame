// Added only to the disposable Watch diagnostic by stage.py --watch --lod.
// Keep declared memberships separate from actual lens draws and batch submissions.
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        private sealed partial class StopRow
        {
            public WatchLod.Snapshot? lod;
        }

        private sealed partial class StopPart
        {
            // Only the runtime changes. The host still verifies the original
            // positions of a split rig and the complete index list of a fit.
            public string liveIndices = "", livePositions = "";
            internal void RecordVariant(Mesh source)
            {
                if (!source.isReadable || !mesh.Contains("_LOD") || !mesh.Contains(" ")) return;
                string Encoded(Array values)
                {
                    var bytes = new byte[Buffer.ByteLength(values)];
                    Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
                    return Convert.ToBase64String(bytes);
                }
                livePositions = Encoded(source.vertices.SelectMany(v => new[] {v.x, v.y, v.z}).ToArray());
                liveIndices = Encoded(source.GetIndices(0));
            }
        }

        internal static void InstrumentGeometry(WatchLod.Collector target,Mesh mesh)
        {
            var part=new StopPart { mesh=mesh.name };
            part.RecordVariant(mesh);
            target.livePositions=part.livePositions;
            target.liveIndices=part.liveIndices;
        }

        internal static float[] CollectorMatrix(Matrix4x4 m) => StopMatrix(m);
        private static string? lodSource;
        internal static string LodSource => lodSource ??= WatchDigest(Resources.Load<TextAsset>("RidgeLod").bytes);
    }

    internal static class WatchLod
    {
        [Serializable] internal sealed class Level
        {
            public float threshold;
            public string[] paths = Array.Empty<string>(), meshes = Array.Empty<string>();
            public bool[] available = Array.Empty<bool>();
        }

        [Serializable] internal sealed class Group
        {
            public string path = "";
            public Vector3 centre, scale;
            public float size;
            public bool active;
            public Level[] levels = Array.Empty<Level>();
        }

        [Serializable] internal sealed class Body
        {
            public int actor, frame, tier = -1, submitted, prior, selected, motion, shadows;
            public Vector3 centre, extent;
            public float height, breadth, pixels, detail, articulated, assist = RidgeCompany.AssistHysteresis;
            public string[] meshes = Array.Empty<string>();
            public string mesh = "", shadow = "";
            public bool suppressed;
        }

        [Serializable] internal sealed class Snapshot
        {
            public string source = DuelDesk.LodSource;
            public float bias = QualitySettings.lodBias;
            public int maximumLODLevel = QualitySettings.maximumLODLevel;
            public Group[] groups = Array.Empty<Group>();
            public Body? body;
            public Collector? collector,reflectedCollector;
            public bool usesCollector,usesInstruments;
            public Collector[] instruments=Array.Empty<Collector>(),reflectedInstruments=Array.Empty<Collector>();
        }

        // These are live instance commands. Do not count a Renderer
        // callback for them or create a substitute GameObject in Watch.
        [Serializable] internal sealed class Collector
        {
            public int actor,frame,tier,submitted,shadows,layer;
            public bool visible,suppressed,mirror,orthographic;
            public Vector3 eye;
            public float focal,history;
            public string group="",mesh="",path="";
            public string livePositions="",liveIndices="";
            public string[] materials=Array.Empty<string>();
            public float[] world=Array.Empty<float>(),bounds=Array.Empty<float>();
            public int draw=-1;
        }

        private static Collector? collector,reflected;
        private static Group? trayGroup;
        private static bool hideCollector;
        private static readonly List<Group> sights=new();
        private static readonly List<Collector> primaryParts=new(),riverParts=new();
        private static string hideInstrument="";
        private static int sightFrame=-1;

        private static void ClearSights()
        {
            sights.Clear();
            primaryParts.Clear();
            riverParts.Clear();
            sightFrame=Time.frameCount;
        }

        private static string Key(Mesh mesh) => mesh.name.Substring(0,mesh.name.IndexOf("_LOD",StringComparison.Ordinal));

        internal static void InstrumentGroup(Camera lens,float[] cuts,Vector3 centre,Vector3 scale,float size,
            int tier,params Mesh[][] parts)
        {
            if (sightFrame!=Time.frameCount) ClearSights();
            if (lens!=main) return;
            string key=Key(parts[0][0]);
            bool hidden=key.ToLowerInvariant()==hideInstrument;
            sights.Add(new Group { path=key,active=true,centre=centre,scale=scale,size=size,
                levels=cuts.Select((cut,i)=>new Level {
                    threshold=cut,meshes=parts.Select(m=>m[i].name).ToArray(),
                    paths=parts.Select(m=>key+"/"+m[i].name).ToArray(),
                    available=parts.Select(_=>!hidden || (parts.Length==1 && i!=tier)).ToArray()
                }).ToArray() });
        }

        internal static Collector Instrument(Camera lens,Mesh mesh,int tier,Bounds bounds,bool visible)
        {
            string key=Key(mesh);
            var min=bounds.min;
            var max=bounds.max;
            bool hidden=main==lens && key.ToLowerInvariant()==hideInstrument;
            var command=new Collector {
                actor=actor,frame=Time.frameCount,tier=tier,visible=visible,suppressed=hidden,mirror=lens!=main,
                group=key,path=key+"/"+mesh.name,eye=lens.transform.position,
                focal=.5f*Mathf.Abs(lens.projectionMatrix.m11),orthographic=lens.orthographic,
                bounds=new[] {min.x,min.y,min.z,max.x,max.y,max.z}
            };
            // Preserve source order even when an omitted sibling never
            // flushes or adjacent parts reach their batch limits separately.
            // Only TraySubmitted may populate the actual draw evidence.
            (command.mirror ? riverParts : primaryParts).Add(command);
            return command;
        }

        internal static bool Tray(Camera lens,int id,string key,float[] cuts,Mesh[] levels,Vector3 centre,
            Vector3 scale,float size,int tier,Bounds bounds,bool visible)
        {
            bool mirror=lens!=main;
            bool hidden=!mirror && hideCollector;
            var min=bounds.min;
            var max=bounds.max;
            var current=new Collector {
                actor=id,frame=Time.frameCount,tier=tier,visible=visible,suppressed=hidden,mirror=mirror,
                group=key,path=key+"/"+levels[tier].name,
                eye=lens.transform.position,focal=.5f*Mathf.Abs(lens.projectionMatrix.m11),
                orthographic=lens.orthographic,bounds=new[] {min.x,min.y,min.z,max.x,max.y,max.z}
            };
            if (mirror) reflected=current;
            else
            {
                collector=current;
                trayGroup=new Group {
                    path=key,active=true,centre=centre,scale=scale,size=size,
                    levels=levels.Select((m,i) => new Level { threshold=cuts[i],meshes=new[]{m.name},
                        paths=new[]{key+"/"+m.name},available=new[]{!hidden || i!=tier} }).ToArray()
                };
            }
            return hidden;
        }

        internal static void TraySubmitted(RenderParams draw,Mesh mesh,RidgeRoles.CollectorTransform[] poses,
            int slot,int count,Collector? instrument)
        {
            var current=instrument ?? (draw.camera==main ? collector : reflected);
            if (current==null || current.actor!=actor || current.frame!=Time.frameCount || slot<0 || slot>=count)
                throw new InvalidOperationException("Stale tray command");
            current.draw=Time.frameCount;
            current.submitted++;
            if (draw.shadowCastingMode!=ShadowCastingMode.Off) current.shadows++;
            current.visible=draw.shadowCastingMode!=ShadowCastingMode.ShadowsOnly;
            current.layer=draw.layer;
            current.materials=new[]{draw.material.name};
            current.mesh=mesh.name;
            current.world=DuelDesk.CollectorMatrix(poses[slot].objectToWorld);
            current.history=draw.matProps?.GetFloatArray("_RidgeRoleHistory")?[slot] ?? 0;
            if (instrument!=null)
            {
                if (current.mirror!=(draw.camera!=main) || current.path!=current.group+"/"+mesh.name)
                    throw new InvalidOperationException("Wrong instrument command");
                DuelDesk.InstrumentGeometry(current,mesh);
            }
        }

        private static Camera? main;
        private static int actor;
        private static bool absent;
        private static Body? body;

        internal static void Follow(Camera lens, int target, string label)
        {
            main = lens;
            actor = target;
            absent = label.StartsWith("lod-", StringComparison.Ordinal) &&
                label.EndsWith("-hide-body", StringComparison.Ordinal);
            body = null;
            collector=reflected=null;
            trayGroup=null;
            ClearSights();
            int hide=label.LastIndexOf("-hide-scout",StringComparison.Ordinal);
            hideInstrument=hide>0 && label.StartsWith("lod-",StringComparison.Ordinal)
                ? label.Substring(hide+"-hide-".Length) : "";
            hideCollector=label.StartsWith("lod-",StringComparison.Ordinal) &&
                label.EndsWith("-hide-collector",StringComparison.Ordinal);
        }

        internal static void Measure(Camera lens, int serial, Bounds bounds, float breadth, float pixels,
                                     float detail, float articulated, int prior, int selected, Mesh[] levels)
        {
            if (lens == main && actor == serial + 1)
                body = new Body { frame = Time.frameCount, actor = actor, centre = bounds.center,
                    extent = bounds.extents, height = bounds.size.y, breadth = breadth, pixels = pixels,
                    detail = detail, meshes = levels.Select(m => m.name).ToArray(),
                    articulated = articulated, prior = prior, selected = selected };
        }

        // Remove only this serial on an explicit control. Keep the actor in
        // the simulation and in selection, promotion and history.
        internal static bool Suppress(RenderParams draw, int serial, Mesh mesh, int motion)
        {
            if (body == null || draw.camera != main || actor != serial + 1) return false;
            if (draw.shadowCastingMode != ShadowCastingMode.ShadowsOnly)
            {
                body.tier = Array.IndexOf(body.meshes, mesh.name);
                body.motion = motion;
                body.suppressed = absent;
            }
            return absent;
        }

        internal static void Submitted(RenderParams draw, Mesh mesh, float[] serial, int count)
        {
            if (body == null || draw.camera != main) return;
            for (int i = 0; i < count; i++)
                if (actor == serial[i] + 1)
                {
                    if (draw.shadowCastingMode != ShadowCastingMode.ShadowsOnly)
                    {
                        body.submitted++;
                        body.mesh = mesh.name;
                    }
                    if (draw.shadowCastingMode != ShadowCastingMode.Off)
                    {
                        body.shadows++;
                        body.shadow = mesh.name;
                    }
                }
        }

        internal static Snapshot Capture(Transform? root)
        {
            var result = new Snapshot { body = body };
            if (collector!=null && collector.frame==Time.frameCount && trayGroup!=null)
            {
                if (root) throw new InvalidOperationException("Both a direct and an instanced tray");
                result.usesCollector=true;
                result.collector=collector;
                result.groups=new[]{trayGroup};
                if (reflected?.frame==Time.frameCount) result.reflectedCollector=reflected;
            }
            if (sightFrame==Time.frameCount && sights.Count!=0)
            {
                if (root || result.usesCollector) throw new InvalidOperationException("Duplicate Scout equipment");
                result.groups=sights.ToArray();
                result.usesInstruments=true;
                result.instruments=primaryParts.ToArray();
                result.reflectedInstruments=riverParts.ToArray();
            }
            if (!root) return result;
            string PathOf(Transform t) => AtlasDrawWitness.PathOf(t, root);
            string MeshName(Renderer r)
            {
                var mesh = r is SkinnedMeshRenderer skin ? skin.sharedMesh : r.GetComponent<MeshFilter>()?.sharedMesh;
                return mesh ? mesh.name : "";
            }
            result.groups = root!.GetComponentsInChildren<LODGroup>(true).Select(g => new Group {
                path = PathOf(g.transform), active = g.enabled && g.gameObject.activeInHierarchy,
                scale = g.transform.lossyScale, centre = g.transform.TransformPoint(g.localReferencePoint),
                size = g.size, levels = g.GetLODs().Select(level => new Level {
                    threshold = level.screenRelativeTransitionHeight,
                    paths = level.renderers.Select(r => PathOf(r.transform)).ToArray(),
                    meshes = level.renderers.Select(MeshName).ToArray(),
                    available = level.renderers.Select(r =>
                        r.enabled && r.gameObject.activeInHierarchy && !r.forceRenderingOff).ToArray()
                }).ToArray()
            }).ToArray();
            return result;
        }
    }
}
