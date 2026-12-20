#nullable enable
using UnityEngine;

namespace Crossing
{
    // Shared authored objects live under Resources/Valley/Kits. The surface is
    // the actual valley material, including its maps and current wet lighting.
    internal static class RidgeKit
    {
        private const int LiveLayer = 8;

        // The editor can probe for an optional kit during a staged import.
        // All required users share the same Unity resource and failure check.
        internal static GameObject? FindPrefab(string asset) => Resources.Load<GameObject>("Valley/Kits/" + asset);

        internal static GameObject RequirePrefab(string asset)
        {
            var source = FindPrefab(asset);
            if (source == null) throw new System.InvalidOperationException("Missing Ridge kit " + asset);
            return source;
        }

        // A catalogue key describes a whole assembly. Only its site frame
        // takes the ratio. A loose pane, reel or shop in another kit retains
        // the scale and sockets assigned by that other assembly.
        internal static Vector3 Factor(RidgeSize size) => new(size.ScaleX,size.ScaleY,size.ScaleZ);
        internal static Vector3 Factor(string key,RidgeScaleSnapshot? scale=null) =>
            Factor((scale ?? RidgeScale.Default).Get(key));
        internal static Vector3 BeforeFit(Vector3 point,Vector3 fit) =>
            new(point.x/fit.x,point.y/fit.y,point.z/fit.z);

        // Top surfaces of the two authored cabin floors. A taller car
        // still opens onto the same station at every stop.
        internal const float EastDeck=.4215f, PublicDeck=.3035f;
        // PublicLift's 16-sided upper floor has a 1.069 m circumradius.
        // Its inscribed circle also fits the coarser 1.11 m ten-sided deck.
        internal static readonly float PublicInradius = 1.069f * Mathf.Cos(Mathf.PI / 16);
        internal static float LiftDatum(bool east,float vertical) =>
            (east ? EastDeck : PublicDeck)*(1-vertical);

        internal static Transform Lift(Transform sill, Material finish, bool east=false,
                                       Vector3 position=default, bool fitShaft=false, bool field=false,
                                       RidgeScaleSnapshot? scale=null)
        {
            var fit=Factor((scale ?? RidgeSceneClock.ScaleOf(sill)).Get(east ? "Lift-east" : "Lift-public"));
            position.y+=LiftDatum(east,fit.y);
            var car=Place(sill,east ? "EastLift" : "PublicLift",position,finish);
            // A native shaft owns the guide spacing, but storey heights
            // belong to its building. Apply each axis once.
            if(fitShaft)
            {
                sill.localScale=Vector3.Scale(sill.localScale,new Vector3(fit.x,1,fit.z));
                car.localScale=new Vector3(1,fit.y,1);
            }
            else car.localScale=fit;
            RidgeGlass.Place(car,east ? RidgeGlass.EastCar : RidgeGlass.PublicCar,cabin:true);
            // HQ and watch refit their moving cars together with the shaft.
            // Public buildings keep the signed outer envelope at every stop.
            if(!east && !field) RidgeSceneClock.Cabins(sill).FitPublic(car);
            return car;
        }

        // The linked stalls and panes keep their own materials. The east
        // district retains authored layers. Live sites skip static cube capture.
        internal static Transform PlaceMarketRow(Transform site, Vector3 position, Quaternion rotation, bool useLiveLayer)
        {
            var source = Resources.Load<GameObject>("Valley/Assemblies/MarketRow");
            if (source == null) throw new System.InvalidOperationException("Missing Ridge assembly MarketRow");
            var row = Object.Instantiate(source, site, false);
            row.transform.SetLocalPositionAndRotation(position, rotation);
            row.transform.localScale = Factor("MarketRow",RidgeSceneClock.ScaleOf(site));
            if (useLiveLayer)
                foreach (var part in row.GetComponentsInChildren<Transform>(true))
                    part.gameObject.layer = LiveLayer;
            return row.transform;
        }

        public static Transform Place(Transform site, string asset, Vector3 position, Material material)
        {
            Transform root = Object.Instantiate(RequirePrefab(asset), site, false).transform;
            root.name = asset;
            root.localPosition = position;
            bool moves = asset is "PublicLift" or "FreightRack" or "EastLift";
            root.gameObject.layer = moves ? LiveLayer : site.gameObject.layer;
            foreach (var renderer in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                renderer.gameObject.layer = root.gameObject.layer;
                renderer.sharedMaterial = material;
            }
            return root;
        }
    }
}
