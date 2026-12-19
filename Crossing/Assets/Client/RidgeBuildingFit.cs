#nullable enable
using System;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Crossing
{
    // Local metres above the finished plate. Plan dimensions belong to the
    // survey. Tools and apertures keep their own working dimensions.
    internal readonly struct RidgeBuildingFit
    {
        internal readonly RidgeSize Size;
        internal readonly bool City, Watch, Office;
        internal RidgeBuildingFit(Side side, Hull kind)
        {
            Size = RidgeScale.For(side,kind);
            City = side == Side.Custodians;
            Watch = kind == Hull.Tower;
            Office = kind == Hull.Base;
        }

        internal float Width => Size.WidthM;
        internal float Depth => Size.DepthM;
        internal float Top => Size.HeightM - RidgeIndustry.PadHeight;
        internal float Radius => Mathf.Min(Width, Depth) * .5f;
        internal float Ring => Radius * (City ? 5f / 6 : 4.6f / 6);
        internal float Crown => Top * .870f;
        internal float Bearing => Watch ? Top * (City ? .647f : .51f) : Top * (City ? .836f : .735f);
        internal float Deck => Top * .344f;
        internal float Storey => (Bearing - Deck) * .5f;
        // Fit the whole battery in local metres. Side plates, recoil travel
        // and both bearings follow the same working width. On CU, native
        // X becomes height after rolling the twin bores into their stack.
        internal float UpperX => Width * .089f;
        internal float MantleWidth => Width * (Watch ? .383f : .298f);
        internal float MantleDepth => Depth * (Watch ? .2903f : .3012f);
        internal float MantleHeight => Watch ? Size.HeightM * (City ? .065f : .141f) : BatteryY - Bearing + .125f;
        internal float Pin => MantleWidth * .385f;
        internal float Journal => MantleWidth * .39f;
        // Fit across, vertically and along the bore separately. The CU
        // stack is rolled after fitting. Its local X becomes world up.
        private Vector3 GunScale(float across, float high, float reach) =>
            City ? new Vector3(high,across,reach) : new Vector3(across,high,reach);
        internal Vector3 TubeScale => GunScale(MantleWidth * (City ? .399f : .442f),
            Size.HeightM * (Watch ? City ? .0865f : .1935f : City ? .1082f : .248f),
            MantleDepth * (Watch ? .619f : .5185f));
        internal float BatteryY => Watch && !City ? Top * .705f :
            Top - (City ? .479f * TubeScale.x : .197f * TubeScale.y) - .052f;
        internal Vector3 BatteryStation => Office && City ?
            new Vector3(UpperX,BatteryY,RoomZ + Depth * .024f) : Vector3.up * BatteryY;
        internal float Rail => Watch ? City ? Mathf.Max(Width,Depth)*.5f + MantleWidth * .223f :
            Ring + (Radius - Ring) * .86f : 0;
        internal float PortY => Size.HeightM * (City ? .04435f : .06f);
        internal Vector3 PortScale => GunScale(MantleWidth * .084f,PortY * .785f,MantleDepth * .1108f);
        internal float PortRadius => MantleWidth * .0558f;
        internal float LiftZ => -Depth * .356f;
        internal float RoomZ => Depth * .112f;
        internal float Hatch => -Ring * .87f;
        internal float Gate => Depth * .14f;
        internal float RackX => Width * .284f;
        internal float RackZ => -Depth * .337f;
        internal Vector3 SkidScale => new(1,.21f,1);
        internal Vector3 ReelScale => new(1.84f,1.84f,.16f);
        internal Vector3 Receiver => new(RackX, 2 * RackHeight - RackFeet * SkidScale.y, RackZ);
        internal Vector3 Sample => City ? new Vector3(-Width * .282f,0,-Depth * .285f)
            : new Vector3(0,RackHeight,Depth * .263f);
        internal Vector3 Lamp => !Office ? new Vector3(0,Top * (3.07f / Roof),Gate - 1.81f * Depth * .156f) :
            City ? new Vector3(0,Deck * (2.79f / Roof),Depth * .112f - 1.59f * Depth * .177f) :
            new Vector3(0,Bearing * (2.15f / Roof),-1.59f * Size.ScaleZ);

        internal const float Roof = 3.455f, RackFeet = .015f, RackTop = 1.38f, RackHeight = RackTop - RackFeet;
        internal const float WatchJoint = 2.36f, CabinFloor = RidgeKit.PublicDeck;
        internal static float CabinHeight => RidgeScale.Get("Lift-public").SourceHeight * .001f;
        internal static float CabinRadius => RidgeScale.Get("Lift-public").SourceWidth * .0005f;


        // Instantiate the native group, including *all* child renderers and
        // LOD bindings. Never instantiate a combat head at an unarmed site.
        internal static Transform Support(Transform parent, Side side, Material works)
        {
            var prefab = RidgeKit.RequirePrefab(side == Side.Custodians ? "WatchTowerCU" : "WatchTowerFS");
            var part = prefab.transform.Find("Base") ?? throw new InvalidOperationException("Missing watch support");
            Transform body = Object.Instantiate(part, parent, false);
            body.name = part.name;
            foreach (var renderer in body.GetComponentsInChildren<MeshRenderer>(true))
            {
                renderer.gameObject.layer = parent.gameObject.layer;
                renderer.sharedMaterial = works;
            }
            return body;
        }

        internal static void Signal(Transform post, Side side, Material works)
        {
            bool city = side == Side.Custodians;
            var size = RidgeScale.Get(city ? "CU-Signal" : "FS-Signal");
            var body = Support(post,side,works);
            // The original reel intersected the CU shoe. Leave an actual
            // gap to the flange within the original surveyed cliff width.
            float half = (size.WidthM - 1.02f - .075f) * .5f;
            body.localScale = new Vector3(half / (city ? 1.034f : .827f), size.ScaleY,
                .5f * size.DepthM / (city ? .791f : .827f));
            var joint = new Vector3(0,WatchJoint * body.localScale.y,0);
            Vector3 scale = Vector3.one * ((size.HeightM - joint.y) / (city ? .682f : .695f));
            if (city)
                RidgeKit.Place(post,"ScoutMountCU",joint,works).localScale = scale;
            RidgeKit.Place(post,city ? "ScoutPaddleCU" : "ScoutFanFS",joint,works).localScale = scale;
            RidgeKit.Place(post,"QuayReel",new Vector3(half + .075f + .51f,.51f,0),works);
        }
    }
}
