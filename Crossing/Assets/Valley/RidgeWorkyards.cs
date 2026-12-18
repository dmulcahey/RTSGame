#nullable enable
using UnityEngine;

namespace Crossing
{
    // Public, static survey lots. Neither the programme of a building nor the
    // clothes of its visitors depend on an occupied start, faction or report.
    // All placements belong to the returned root, including people and plants.
    internal static class RidgeWorkyards
    {
        private static Vector3 At(float x,float z,float level=0) => new(x,level,z);
        private static Quaternion Turn(float yaw) => Quaternion.Euler(0,yaw,0);

        private static Transform Group(Transform parent,string label,Vector3 point=default,float yaw=0)
        {
            var t=new GameObject(label){layer=8}.transform;
            t.SetParent(parent,false);
            t.SetLocalPositionAndRotation(point,Turn(yaw));
            return t;
        }

        internal static Transform Build(Transform basin,RidgeMap map,Material works,Material foliage)
        {
            var root=Group(basin,"Civilian service courts");
            if(map.WorkyardCount==0)return root;
            // Stagger the two waterside trades. The inland nursery has its
            // own draw, so adding the upper reach leaves both wharves intact.
            int first=(map.Dress(0)^map.Dress(1))&1;
            for(int bank=0;bank<RidgeMap.Players;bank++)
            for(int i=0;i<map.WorkyardCount;i++)
            {
                var lot=map.Workyard(bank,i);
                var entrance=map.WorkyardEntrance(bank,i);
                Vector3 centre=new Vector3(lot.X-RidgeLayout.OriginX,map.Grade(lot.X,lot.Y),map.MainY-lot.Y)*.001f;
                bool market=i==(first^bank);
                var court=Group(root,market?"Weigh market":i==2?"Tree nursery":"Cable exchange",
                    centre,entrance.Y<lot.Y?0:180);
                int seed=unchecked(map.Dress(bank)*3571+bank*101+i*701);
                var draw=new System.Random(seed);
                var yard=new Court(court,works,foliage,draw);
                // Local +Z meets the public road. Fit the two wings inside
                // the surveyed side returns and leave the centre apron open.
                float wing=lot.Width*.001f-2.98f;
                int hand=draw.Next(2)==0?-1:1;
                if(market) yard.Market(hand*wing);
                else if(i==2) yard.Nursery(hand*wing);
                else yard.Exchange(hand*wing);
            }
            return root;
        }

        private sealed class Court
        {
            // CU-W01 public lifts and shops, FS-W01 collector handling. The
            // linked kits share the shaft's original 3.91 m floor interval.
            private const float Storey=3.91f, DockTop=3.455f, Rear=-2.46f;
            private readonly Transform court;
            private readonly Material works,leaves;
            private readonly System.Random draw;
            private readonly ValleyMesh visitors=new();

            internal Court(Transform court,Material works,Material leaves,System.Random draw)
            {
                this.court=court;
                this.works=works;
                this.leaves=leaves;
                this.draw=draw;
            }

            private Transform Kit(string key,float x,float z,float y=0,float yaw=0)
            {
                var t=RidgeKit.Place(court,key,At(x,z,y),works);
                t.localRotation=Turn(yaw);
                return t;
            }

            private void Hood(float x,float z,bool pale,float y=0,float yaw=180,bool landing=false)
            {
                var roof=Kit(pale?"DockCanopyCU":"DockCanopyFS",x,z,y,yaw);
                // Extend the posts vertically to meet the upper sill. Both
                // authored hood levels have the same 3.455 m bearing plane.
                if(landing)roof.localScale=new Vector3(1,Storey/DockTop,1);
            }

            private void Planter(float x,float z,float yaw=0,float floor=0)
            {
                var tray=Kit("QuayTrough",x,z,floor,yaw);
                var plants=RidgeKit.Place(tray,"NurseryTrough",Vector3.up*.432f,leaves);
                if(draw.Next(2)==0)plants.localRotation=Turn(180);
            }

            private void Bed(float x,float z,bool tree=false)
            {
                // The tree and bedding share the soil cap of the saved well.
                var rim=Kit("GardenWell",x,z,.005f);
                var soil=Vector3.up*.439f;
                var plant=RidgeKit.Place(rim,draw.Next(2)==0?"GardenBedGold":"GardenBedViolet",soil,leaves);
                plant.localScale=new Vector3(1,draw.Next(85,109)*.01f,1);
                plant.localRotation=Turn(draw.Next(4)*90);
                if(!tree)return;
                // Long branches point into the courtyard. Keep both crown
                // and trunk in the same frame through all native LODs.
                bool broad=draw.Next(2)==0;
                var design=RidgeEast.TreeDesign(broad?1:0);
                var anchor=Group(rim,"Orchard shade",soil,x>0?0:180);
                float spread=draw.Next(62,73)*.01f;
                anchor.localScale=new Vector3(spread,draw.Next(81,103)*.01f,spread);
                RidgeKit.Place(anchor,design.name+"Wood",Vector3.zero,works);
                RidgeKit.Place(anchor,design.name+"Leaf",Vector3.zero,leaves);
            }

            private void Window(float x,float y,bool scale)
            {
                var shop=Kit(scale?"EastWeighBay":"EastMarketBay",x,Rear,y);
                RidgeGlass.Place(shop,"EastShopGlass");
            }

            private void Lift(float x,bool pale)
            {
                // Street access is on -Z of the original CU shaft. Its upper
                // door faces the loaded roof, not the street or an open drop.
                Hood(x,Rear,pale,landing:true);
                Kit("FreightRack",x,Rear+.35f,-.015f);
                var sill=Kit("CampusShaft",x,1.02f,0,180);
                RidgeGlass.Place(sill,"CampusGlazing");
                var car=RidgeKit.Place(sill,"PublicLift",Vector3.zero,works);
                RidgeGlass.Place(car,RidgeGlass.PublicCar);
                Window(x,Storey,false);
                Hood(x,Rear,pale,Storey);
                Planter(x+1.82f,Rear+.35f,90,Storey);
                Planter(x-1.82f,Rear+.35f,90,Storey);
            }

            private void Truck(float x,float z,bool nursery)
            {
                var cart=Kit(nursery?"NurseryTruck":"CollectorTruck",x,z,0,draw.Next(-14,15));
                for(int s=-1;s<=1;s+=2)
                {
                    RidgeKit.Place(cart,"QuayAxle",At(.548f*s,0,.166f),works);
                    if(!nursery)
                        RidgeKit.Place(cart,"QuayReel",At(.383f*s,0,.971f),works).localScale=Vector3.one*.68f;
                }
                if(!nursery)return;
                var tray=RidgeKit.Place(cart,"QuayTrough",Vector3.up*.478f,works);
                RidgeKit.Place(tray,"NurseryTrough",Vector3.up*.432f,leaves);
            }

            internal void Market(float wing)
            {
                // Preserve all fourteen nested slots and the five transparent
                // material bindings. RidgeKit.Place is for single finishes.
                var row=Object.Instantiate(Resources.Load<GameObject>("Valley/Assemblies/MarketRow"),court,false);
                row.transform.SetLocalPositionAndRotation(At(0,Rear),Quaternion.identity);
                foreach(var part in row.GetComponentsInChildren<Transform>(true))part.gameObject.layer=8;
                // Crosswise hoods put the rear posts *behind* the display
                // backs, with clear access on both sides of the weigh bar.
                for(int bay=-1;bay<=1;bay++)
                    Hood(4.23f*bay,Rear-.09f,bay!=0,yaw:bay<0?-90:90);
                for(int end=-1;end<=1;end+=2)
                    RidgeWaterfront.Resident(visitors,At(.23f,Rear+2.56f+end*.757f),true,false,0,
                        At(.23f,Rear+2.56f+end*.233f,1.168f));
                Lift(wing,true);
                Bed(-wing,-.44f,true);
                Bed(-wing,-3.48f);
                Truck(-wing,2.46f,true);
                Planter(-4.46f,3.97f);
                Planter(4.46f,3.97f);
                RidgeWaterfront.Attendant(visitors,At(wing*.54f,2.35f),false,true,3.06f);
                visitors.PlaceChildren(court,works);
            }

            internal void Exchange(float wing)
            {
                float hand=Mathf.Sign(wing);
                Lift(0,false);
                float dock=4.79f*hand;
                Hood(dock,Rear,false,landing:true);
                Kit("FreightRack",dock,Rear+.31f,-.015f);
                Kit("FreightRack",dock,Rear-.66f,Storey-.015f);
                Planter(dock,Rear+1.52f,0,Storey);
                Hood(-dock,Rear,true);
                Window(-dock,0,true);
                Bed(-wing,-.36f,true);
                Bed(-wing,2.48f);
                Truck(wing,-2.72f,false);
                Kit("QuayReel",wing-.53f*hand,.38f,.51f,90);
                Kit("QuayReel",wing+.84f*hand,.48f,.51f,90);
                // Original transverse lifting bar and worker contact, both
                // turned by the same local pivot as the loaded fork carriage.
                var dolly=Kit("QuayDolly",dock-hand*1.26f,1.99f,0,hand>0?0:180);
                RidgeKit.Place(dolly,"QuayReel",At(1.291f,0,.989f),works).localScale=Vector3.one*.91f;
                RidgeWaterfront.Resident(visitors,At(dolly.localPosition.x-.108f*hand,1.99f),false,false,0,
                    At(dolly.localPosition.x+.504f*hand,1.99f,1.162f));
                RidgeWaterfront.Attendant(visitors,At(-dock,1.23f),false,true,Mathf.PI);
                Planter(-dock,3.94f);
                visitors.PlaceChildren(court,works);
            }

            internal void Nursery(float wing)
            {
                // A shaded propagating bench facing the cart lane, open beds
                // at the opposite end and a low sales row between two trees.
                float hand=Mathf.Sign(wing);
                Bed(wing,-.41f,true);
                Bed(-wing,.08f,true);
                Hood(0,Rear,true);
                Window(0,0,true);
                float stall=4.84f*hand;
                Hood(stall,Rear,false);
                Kit("EastProduceStand",stall,Rear+.16f);
                for(int k=0;k<3;k++)
                {
                    Bed(-stall,Rear-.53f+k*2.05f);
                    Planter(stall,1.36f+k*1.29f);
                }
                Bed(-stall+hand*1.98f,Rear-.22f);
                Bed(-stall+hand*1.98f,Rear+1.86f);
                Truck(-stall,3.38f,true);
                RidgeWaterfront.Attendant(visitors,At(stall,Rear+1.35f),true,true,2.98f);
                RidgeWaterfront.Attendant(visitors,At(.78f,1.29f),false,false,2.85f);
                visitors.PlaceChildren(court,works);
            }
        }
    }
}
