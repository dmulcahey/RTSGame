#nullable enable
using UnityEngine;

namespace Crossing
{
    // Names and bearing points shared by the native prefabs and the transfer.
    // All court-local metres, +Z towards the surveyed road. No team bindings.
    internal static class RidgeCourtPlan
    {
        internal const string Apron = "CourtApron", Arcade = "CourtArcade",
            Skylight = "CourtArcadeGlass", Loft = "CourtLoft", Windows = "CourtGlass",
            Workshop = "CourtWorkshop", Gantry = "CourtGantry",
            Nursery = "CourtNursery", GreenhouseGlass = "CourtNurseryGlass";
        internal const float Rear = -2.46f, Floor = .005f;
        // CU-W01 reads from +Z. The lift and loading arch always sit to
        // the left of the public scale. Rotate the whole court on the far
        // bank without reversing its fittings or the clerk's handoff.
        internal const float TowerX = 9.46f, ScaleX = -2.42f, FreightX = 4.84f;
        internal const float ScaleGripX = ScaleX + .23f;
        internal const int DoorBay = 1; // omitted pair in original row
        internal const string DoorStock = "09 EastMarketBay", DoorPane = "10 EastShopGlass",
            ProduceStand = "11 EastProduceStand";
        internal static readonly Vector3 ProducePosition = new(-6.89f,Floor,2.60f);
        internal const float ProduceYaw = 79, ProduceScale = .82f;

        // The bar is part of the scale bay. The two people stand beside it,
        // retaining their arm reach even when the counter depth changes.
        internal static (Vector3 feet,Vector3 grip) Counter(Vector3 fit,int end,float x,float floor)
        {
            var grip=Vector3.Scale(fit,new Vector3(x,1.168f,2.56f+end*.233f));
            return (new Vector3(grip.x,floor*fit.y,grip.z+end*(.757f-.233f)),grip);
        }

        // Also used on an isolated instance by the authoring clearance check.
        // All coordinates are relative to MarketRow and its Counter socket.
        internal static Transform Dress(Transform row,float _)
        {
            Transform Slot(string name)
            {
                var part=row.Find(name);
                if(!part)throw new System.InvalidOperationException("Missing market "+name);
                return part;
            }
            // CU-W01. Remove the door bay and pane together, only on
            // this instance. The other four windows still show stock.
            Slot(DoorStock).gameObject.SetActive(false);
            Slot(DoorPane).gameObject.SetActive(false);
            Slot("06 EastProduceStand").gameObject.SetActive(false);
            Slot("14 EastDryStand").gameObject.SetActive(false);
            // Move paired windows and shelves as rigid units. Each native
            // unit is 2.50 m wide. Keep the rear edges throughout at -1.70.
            void Display(string body,string glass,float x)
            {
                var at=new Vector3(x,0,0);
                Slot(body).localPosition=at;
                Slot(glass).localPosition=at;
            }
            Display("01 EastMarketBay","02 EastShopGlass",ScaleX-5f);
            Display("04 EastMarketBay","05 EastShopGlass",ScaleX-2.50f);
            Display("07 EastWeighBay","08 EastShopGlass",ScaleX);
            Display("12 EastMarketBay","13 EastShopGlass",FreightX);
            // The lower fruit table runs along the outer pier. Leave
            // x 1.27..2.80 clear from the apron to the rear wall.
            var produce=Slot(ProduceStand);
            produce.SetLocalPositionAndRotation(ProducePosition,Quaternion.Euler(0,ProduceYaw,0));
            produce.localScale=Vector3.one*ProduceScale;
            Slot("03 EastDryStand").SetLocalPositionAndRotation(
                new Vector3(-10.82f,0,1.76f-Rear),Quaternion.Euler(0,90,0));
            return produce;
        }

#if UNITY_EDITOR
        internal const float Storey = 3.91f, Paving = .095f;
        internal static readonly Vector3 LoftDesk = new(.39f, Storey, .06f),
            Reader = new(-.59f, Storey, -.63f), UpperLamp = new(-.60f, Storey+2.77f, -.53f),
            MarketLamp = new(-2.40f, 3.28f, 2.27f), CounterLamp = new(0, 2.89f, 1.48f),
            GreenhouseLamp = new(0, 2.76f, .10f);
#endif
    }

    // CU-W01. Both parked trucks have an empty cab. The same four tyre
    // contacts set the origin on the yard deck and the raised shop floor.
    internal static class RidgeForklift
    {
        internal const string Body="CourtForklift", Glass="CourtForkliftGlass";
        internal static readonly Vector3 Bay=new(4.12f,RidgeCourtPlan.Floor,RidgeCourtPlan.Rear+2.40f);
        internal const float BayYaw=98;

        internal static void Place(Transform parent,Material material,Vector3 feet,float yaw=0)
        {
            var truck=RidgeKit.Place(parent,Body,feet,material);
            truck.localRotation=Quaternion.Euler(0,yaw,0);
            truck.localScale=RidgeKit.Factor("Forklift");
            RidgeGlass.Place(truck,Glass);
        }
    }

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

        private static Vector3 Mount(Transform room,string name)
        {
            var socket=room.Find(name);
            if(!socket)throw new System.InvalidOperationException("Missing "+room.name+" attachment "+name);
            return socket.localPosition;
        }

        internal static Transform Build(Transform basin,RidgeMap map,Material works,Material foliage,Material courtFinish)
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
                var fit=market ? RidgeKit.Factor("Market-with-lift") : Vector3.one;
                var yard=new Court(court,works,foliage,draw,fit);
                // The apron top is the zero for wheels, feet, doorways and wells.
                // The leading edge slopes down within the existing public lot.
                var paving=RidgeKit.Place(court,RidgeCourtPlan.Apron,Vector3.zero,market?courtFinish:works);
                paving.localScale=fit;
                court.localPosition-=Vector3.up*(Mount(paving,"Road").y*fit.y);
                float wing=lot.Width*.001f-2.98f;
                int hand=draw.Next(2)==0?-1:1;
                if(market) yard.Market(courtFinish);
                else if(i==2) yard.Nursery(hand*wing);
                else yard.Exchange(hand*wing);
            }
            return root;
        }

        private sealed class Court
        {
            private const float Rear=RidgeCourtPlan.Rear;
            private readonly Transform court;
            private readonly Material works,leaves;
            private readonly System.Random draw;
            private readonly ValleyMesh visitors=new();
            private readonly Vector3 lot;

            internal Court(Transform court,Material works,Material leaves,System.Random draw,Vector3 fit)
            {
                this.court=court;
                this.works=works;
                this.leaves=leaves;
                this.draw=draw;
                lot=fit;
            }

            // Structural frames take the site ratio. Independent trees,
            // people and vehicles only take a position on that site.
            private Vector3 Site(Vector3 point) => Vector3.Scale(lot,point);

            private Transform Room(string asset,string design,float x,Material? material=null)
            {
                var room=RidgeKit.Place(court,asset,Site(At(x,Rear)),material ?? works);
                room.localScale=Site(RidgeKit.Factor(design));
                return room;
            }

            private static Vector3 Position(Transform room,Vector3 point) =>
                room.localPosition+Vector3.Scale(room.localScale,point);

            private Transform Kit(string key,float x,float z,float y=0,float yaw=0)
            {
                var t=RidgeKit.Place(court,key,Site(At(x,z,y)),works);
                t.localRotation=Turn(yaw);
                return t;
            }

            // As in RidgeWaterfront.Pool, one short unshadowed cone per active
            // room, at its physical fitting. Never add a per-pane camera.
            private static void Practical(Transform room,float floor=0)
            {
                var point=Mount(room,"Pendant");
                var fixture=Group(room,"Counter light",point);
                fixture.localRotation=Quaternion.Euler(90,0,0);
                var lamp=fixture.gameObject.AddComponent<Light>();
                lamp.type=LightType.Spot;
                lamp.innerSpotAngle=56;
                lamp.spotAngle=93;
                lamp.range=(point.y-floor)*room.localScale.y+.73f;
                lamp.intensity=6.3f;
                lamp.color=new Color(1,.71f,.43f);
                lamp.shadows=LightShadows.None;
            }

            private void Planter(float x,float z,float yaw=0,float floor=0)
                => Planter(Site(At(x,z,floor)),yaw);

            private void Planter(Vector3 position,float yaw)
            {
                var tray=RidgeKit.Place(court,"QuayTrough",position,works);
                tray.localRotation=Turn(yaw);
                var plants=RidgeKit.Place(tray,"NurseryTrough",Vector3.up*.432f,leaves);
                if(draw.Next(2)==0)plants.localRotation=Turn(180);
            }

            private void Bed(float x,float z,bool tree=false,bool besideArcade=false)
            {
                var rim=Kit("GardenWell",x,z,.005f);
                var soil=Vector3.up*.439f;
                var plant=RidgeKit.Place(rim,draw.Next(2)==0?"GardenBedGold":"GardenBedViolet",soil,leaves);
                plant.localScale=Vector3.Scale(plant.localScale,new Vector3(1,draw.Next(85,109)*.01f,1));
                plant.localRotation=Turn(draw.Next(4)*90);
                if(!tree)return;
                // Limit inward spread to the space left by the widest portal.
                // Face the longer crown towards the court on each hand.
                var anchor=Group(rim,"Orchard shade",soil,x>0?0:180);
                // Keep all three survey draws so the same cart, bed colours
                // and planting face the street on either bank. Only the well
                // by the arcade carries the high, spreading CU-W01 parasol.
                int form=draw.Next(2);
                float spread=draw.Next(43,49)*.01f;
                float height=draw.Next(81,103)*.01f;
                if(besideArcade) (form,spread,height)=(1,.77f,1.28f);
                var design=RidgeEast.TreeDesign(form);
                anchor.localScale=Vector3.Scale(RidgeKit.Factor(design.name),new Vector3(spread,height,spread));
                RidgeKit.Place(anchor,design.name+"Wood",Vector3.zero,works);
                RidgeKit.Place(anchor,design.name+"Leaf",Vector3.zero,leaves);
            }

            private void Counter(float x)
            {
                var hall=Room(RidgeCourtPlan.Workshop,"Canteen",x);
                var shop=RidgeKit.Place(hall,"EastWeighBay",Mount(hall,"Counter"),works);
                RidgeGlass.Place(shop,"EastShopGlass");
                Practical(hall);
            }

            private void Lift(float x)
            {
                // The lower passage is open for unloading. The shaft's
                // original upper door and landing meet at the street sill.
                var room=Room(RidgeCourtPlan.Loft,"Loft",x);
                RidgeGlass.Place(room,RidgeCourtPlan.Windows);
                var landing=Mount(room,"Landing");
                var sill=RidgeKit.Place(court,"CampusShaft",Position(room,At(0,landing.z+1.53f)),works);
                sill.localRotation=Turn(180);
                sill.localScale=room.localScale;
                RidgeGlass.Place(sill,"CampusGlazing");
                RidgeKit.Lift(sill,works,fitShaft:true);
                var rack=RidgeKit.Place(court,"FreightRack",Position(room,At(0,.35f,-.015f)),works);
                rack.localScale=room.localScale;
                // Turn the stock to one side. The rear window now looks into
                // the checking aisle instead of the solid back of the shelf.
                var desk=RidgeKit.Place(room,"EastMarketBay",Mount(room,"Stock"),works);
                desk.localRotation=Turn(-90);
                RidgeGlass.Place(desk,"EastShopGlass");
                RidgeWaterfront.Attendant(visitors,Position(room,Mount(room,"Clerk")),true,true,-1.43f);
                Planter(Position(room,At(-1.73f,.11f,landing.y)),90);
                Planter(Position(room,At(.64f,-1.565f,landing.y)),0);
                Practical(room,landing.y);
            }

            private void Truck(float x,float z,bool nursery)
                => RidgeCart.Park(court,works,nursery ? leaves : null,Site(At(x,z)),draw.Next(-14,15));

            internal void Market(Material courtFinish)
            {
                // Preserve all fourteen nested slots and the five transparent
                // material bindings. RidgeKit.Place is for single finishes.
                var arcade=Room(RidgeCourtPlan.Arcade,"Market",0,courtFinish);
                var row=RidgeKit.PlaceMarketRow(arcade,Mount(arcade,"Counter"),Quaternion.identity,useLiveLayer:true);
                RidgeGlass.Place(arcade,RidgeCourtPlan.Skylight);
                var produce=RidgeCourtPlan.Dress(row,RidgeCourtPlan.TowerX);
                const float floor=RidgeCourtPlan.Floor;
                // Receiving staff pick directly from open shelves on either
                // side of the 1.53 m aisle. The taller bay fits into the pier
                // recess and the low stand abuts the glazed freight display.
                void OpenStock(string key,Vector3 at,float yaw,float scale)
                {
                    var stock=RidgeKit.Place(arcade,key,at,works);
                    stock.localRotation=Turn(yaw);
                    stock.localScale=Vector3.one*scale;
                }
                OpenStock("EastMarketBay",At(.845f,-.55f),90,.87f);
                OpenStock("EastDryStand",At(3.196f,-.59f,floor),-90,.95f);
                RidgeMarketLighting.Install(arcade,row);
                // The shopkeeper hands the tray across the scale. Both pairs
                // of grips stay centred on the transverse bars in the scale bay.
                var counter=Position(arcade,row.localPosition);
                var scale=Vector3.Scale(arcade.localScale,row.localScale);
                for(int end=-1;end<=1;end+=2)
                {
                    var (feet,grip)=RidgeCourtPlan.Counter(scale,end,RidgeCourtPlan.ScaleGripX,floor);
                    RidgeWaterfront.Resident(visitors,counter+feet,true,false,0,counter+grip,
                        giver:end<0,gripScale:scale.x);
                }
                var reader=produce.localRotation*At(0,1.30f);
                var position=counter+Vector3.Scale(scale,produce.localPosition)+reader;
                RidgeWaterfront.Attendant(visitors,position,false,true,Mathf.Atan2(reader.x,-reader.z));
                // Park with bare tines inside the service arch. The carrier
                // passes the nose of the pier, clear of the public aisle.
                RidgeForklift.Place(court,works,Position(arcade,RidgeForklift.Bay-At(0,Rear)),RidgeForklift.BayYaw);
                RidgeWaterfront.Attendant(visitors,Site(At(.63f,2.35f)),false,false,-1.20f);
                Lift(RidgeCourtPlan.TowerX);
                Bed(-10.51f,-.44f,true,besideArcade:true);
                Bed(-10.51f,-3.48f);
                // Nursery delivery faces the dry stand across the side aisle.
                Truck(-8.22f,2.30f,true);
                Planter(-8.10f,.01f,90,floor);
                Planter(6.41f,3.52f,-12);
                visitors.PlaceChildren(court,works);
            }

            internal void Exchange(float wing)
            {
                float hand=Mathf.Sign(wing);
                Lift(0);
                float dock=4.79f*hand;
                var gantry=Room(RidgeCourtPlan.Gantry,"Cable-gantry",dock);
                RidgeKit.Place(gantry,"FreightRack",Mount(gantry,"Lower rack"),works);
                RidgeKit.Place(gantry,"FreightRack",Mount(gantry,"Upper rack"),works);
                Planter(Position(gantry,At(0,1.52f,Mount(gantry,"Landing").y)),0);
                Counter(-dock);
                Bed(-wing-hand*.58f,-.36f,true);
                Bed(-wing,2.48f);
                Truck(wing,-2.72f,false);
                Kit("QuayReel",wing-.53f*hand,.38f,.51f,90);
                Kit("QuayReel",wing+.84f*hand,.48f,.51f,90);
                RidgeCart.Handcart(court,works,visitors,At(dock-hand*1.26f,1.99f),hand>0?0:180);
                RidgeWaterfront.Attendant(visitors,At(-dock,1.23f),false,true,Mathf.PI);
                Planter(-dock,3.94f);
                visitors.PlaceChildren(court,works);
            }

            internal void Nursery(float wing)
            {
                float hand=Mathf.Sign(wing);
                Bed(wing+hand*.58f,-.41f,true);
                Bed(-wing-hand*.58f,.08f,true);
                Counter(0);
                float stall=4.84f*hand;
                var shade=Room(RidgeCourtPlan.Nursery,"Glasshouse",stall);
                RidgeGlass.Place(shade,RidgeCourtPlan.GreenhouseGlass);
                Practical(shade);
                RidgeKit.Place(shade,"EastProduceStand",Mount(shade,"Propagation"),works);
                // A second propagating bench is visible from the field side.
                Planter(stall,Rear-1.45f);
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
                RidgeWaterfront.Attendant(visitors,At(stall-hand*1.48f,Rear-1.17f),false,false,-hand*1.62f);
                visitors.PlaceChildren(court,works);
            }
        }
    }
}
