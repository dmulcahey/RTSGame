#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Crossing
{
    // Presentation only. The camera looks at a relief map. One projected design
    // point on its deck stays equal to one server metre on both axes.
    internal sealed class DuelStage : IDisposable
    {
        private readonly Transform root;
        private readonly Camera lens;
        private readonly DuelModels models;
        private readonly Material deck;
        private readonly Texture2D apron;
        private readonly Texture? oldReflection = RenderSettings.customReflectionTexture;
        private readonly DefaultReflectionMode oldMode = RenderSettings.defaultReflectionMode;
        private readonly Transform floor;
        private readonly Transform[] display = new Transform[6];
        private readonly Dictionary<int,Transform> actors = new Dictionary<int,Transform>();
        private readonly List<int> gone = new List<int>();
        private readonly float oldIntensity=RenderSettings.reflectionIntensity;
        private const float Pitch = 55;
        private static readonly float Depth = 1f / Mathf.Sin(Pitch * Mathf.Deg2Rad);
        public void SetViewport(Rect area)
        {
            lens.pixelRect = new Rect(area.x,Screen.height-area.yMax,area.width,area.height);
        }

        public DuelStage(Transform parent)
        {
            root = new GameObject("Relief map").transform;
            root.SetParent(parent,false);
            var template = Resources.Load<Material>("RiverLit");
            models = new DuelModels(template);
            deck = new Material(template) {name="Command surface"};
            apron = Resources.Load<Texture2D>("Valley/metal_plate_02_Diffuse");
            RenderSettings.reflectionIntensity = .35f;
            RenderSettings.defaultReflectionMode = DefaultReflectionMode.Custom;
            RenderSettings.customReflectionTexture = Resources.Load<Cubemap>("Valley/HighRidge");
            deck.SetFloat("_Metallic", .04f);
            deck.SetFloat("_Smoothness", .15f);
            floor = GameObject.CreatePrimitive(PrimitiveType.Quad).transform;
            Object.Destroy(floor.GetComponent<Collider>());
            floor.SetParent(root,false);
            floor.rotation = Quaternion.Euler(90,0,0);
            var floorRenderer = floor.GetComponent<MeshRenderer>();
            floorRenderer.sharedMaterial = deck;
            floorRenderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            var rig = new GameObject("Table camera");
            rig.transform.SetParent(root,false);
            lens = rig.AddComponent<Camera>();
            lens.depth = 5;
            lens.clearFlags = CameraClearFlags.SolidColor;
            lens.backgroundColor = new Color(.035f,.076f,.095f);
            lens.orthographic = true;
            lens.nearClipPlane = .1f;
            lens.farClipPlane = 200;
            lens.aspect = 5f/3;
            var key = new GameObject("Hangar skylight");
            key.transform.SetParent(root,false);
            key.transform.rotation = Quaternion.Euler(48,128,0);
            var light = key.AddComponent<Light>();
            light.type = LightType.Directional;
            light.shadows = LightShadows.Soft;
            light.intensity = 1.24f;
            light.color = new Color(1,.927f,.83f);
            var fill = new GameObject("Gallery return");
            fill.transform.SetParent(root,false);
            fill.transform.rotation = Quaternion.Euler(27,-32,0);
            var rim = fill.AddComponent<Light>();
            rim.type = LightType.Directional;
            rim.intensity = .48f;
            rim.color = new Color(.67f,.84f,1);
            for (int i=0;i<display.Length;i++)
                display[i] = models.Create(root,(Side)(i/3),(Hull)(i%3));
        }

        private void Frame(float pitch, float halfHeight, Vector3 center)
        {
            lens.orthographicSize = halfHeight;
            lens.transform.rotation = Quaternion.Euler(pitch,0,0);
            lens.transform.position = center - lens.transform.forward * 100;
        }

        private static Vector3 Position(int x,int y) =>
            new Vector3((x-500)*.1f,0,(300-y)*.1f*Depth);

        public void Sync(DuelView? v, Side faction, Hull featured, Texture texture)
        {
            for (int i=0;i<display.Length;i++)
            {
                bool on = v == null && i/3 == (int)faction;
                if (display[i].gameObject.activeSelf != on) display[i].gameObject.SetActive(on);
            }
            gone.Clear();
            foreach (var pair in actors)
            {
                bool visible = false;
                if (v!=null)
                    foreach (var u in v.Units)
                        if (u.Id==pair.Key) { visible=true; break; }
                if (!visible) gone.Add(pair.Key);
            }
            foreach (int id in gone)
            {
                actors[id].gameObject.SetActive(false);
                Object.Destroy(actors[id].gameObject);
                actors.Remove(id);
            }
            if (v==null)
            {
                Frame(27,8.6f,new Vector3(0,3.4f,0));
                floor.localScale = new Vector3(75,75,1);
                deck.SetTexture("_BaseMap",apron);
                deck.SetTextureScale("_BaseMap",new Vector2(7,7));
                deck.SetColor("_BaseColor",new Color(.32f,.39f,.43f));
                for (int i=0;i<3;i++)
                {
                    var item = display[3*(int)faction+i];
                    int rank = (i-(int)featured+3)%3;
                    item.position = rank==0 ? new Vector3(-4,0,.9f) :
                        new Vector3(8.2f,0,rank==1 ? 10 : -.2f);
                    item.localScale = Vector3.one * (rank==0 ? 12.8f : 5.5f);
                    item.rotation = Quaternion.Euler(0,148 + 27*Mathf.Sin(Time.unscaledTime*.24f),0);
                }
                return;
            }
            Frame(Pitch,30,Vector3.zero);
            floor.localScale = new Vector3(100,60*Depth,1);
            deck.SetTextureScale("_BaseMap",Vector2.one);
            deck.SetTexture("_BaseMap",texture);
            deck.SetColor("_BaseColor",Color.white);
            foreach (var u in v.Units)
            {
                var p = Position(u.X,u.Y);
                if (!actors.TryGetValue(u.Id,out var unit))
                {
                    unit = models.Create(root,u.Seat==v.Seat ? v.Own : v.Rival,u.Kind);
                    actors.Add(u.Id,unit);
                    unit.localScale = Vector3.one * (u.Kind==Hull.Base ? 4.7f : u.Kind==Hull.Heavy ? 2.6f : 2.05f);
                    unit.rotation = Quaternion.Euler(0,u.Seat==0 ? 115 : -115,0);
                    unit.position = p;
                }
                var facing = p-unit.position;
                if (u.FiringAt>=0)
                    foreach (var other in v.Units)
                        if (other.Id==u.FiringAt) facing=Position(other.X,other.Y)-p;
                if (facing.sqrMagnitude>.001f && u.Kind!=Hull.Base)
                    unit.rotation = Quaternion.RotateTowards(unit.rotation,Quaternion.LookRotation(facing),Time.deltaTime*540);
                unit.position = p;
            }
        }

        public void Dispose()
        {
            RenderSettings.customReflectionTexture = oldReflection;
            RenderSettings.defaultReflectionMode = oldMode;
            root.gameObject.SetActive(false);
            RenderSettings.reflectionIntensity = oldIntensity;
            Object.Destroy(root.gameObject);
            Object.Destroy(deck);
            models.Dispose();
        }
    }
}
