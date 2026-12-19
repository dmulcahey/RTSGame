#nullable enable
using UnityEngine;
using static Crossing.RidgeBuildingFit;

namespace Crossing
{
    internal sealed partial class RidgeIndustry
    {
        // The local zero-heading site uses the same five receipt slots and
        // fallback stands as the simulation. The root supplies heading once.
        private const int BankPorts = RidgeLayout.SlotCount * 2;
        private const int PortCount = BankPorts + RidgeSite.Faces / 2;
        private const float SocketRadius = .166f, SocketLength = .477f, PortDepth = .085f;
        private static Vector3 Socket(RidgeSite site, int index, out Vector3 normal)
        {
            bool bank = index < BankPorts;
            var p = bank ? site.Delivery(index % RidgeLayout.SlotCount, index < RidgeLayout.SlotCount)
                         : site.Approach(2 + (index-BankPorts)/2 * 4 + (index-BankPorts)%2);
            normal = bank ? Vector3.forward * Mathf.Sign(-p.Y) : Vector3.right * Mathf.Sign(p.X);
            // Recess the flanges in the plate edge, below the walking line.
            // Stand offset varies with worker size. The port belongs to the wall.
            var lane = bank ? Vector3.right * (p.X * .001f) : Vector3.back * (p.Y * .001f);
            return lane + Vector3.down * PortDepth + normal *
                ((bank ? site.LocalHalfY : site.LocalHalfX) * .001f - SocketLength + .008f);
        }

        internal static Vector3 ServicePoint(Contact receiver, Side faction, Vector3 center, Vector3 from) =>
            ServicePoint(receiver,faction,center,from,out _);

        internal static Vector3 ServicePoint(Contact receiver, Side faction, Vector3 center, Vector3 from,
            out Quaternion facing)
        {
            var rotation = Quaternion.Euler(0,receiver.Heading * .1f,0);
            facing = rotation;
            Vector3 local = Quaternion.Inverse(rotation) * from;
            var size = new RidgeBuildingFit(faction,receiver.Kind);
            Vector3 seat;
            if (size.Watch)
            {
                if (size.City)
                {
                    var foot = new Vector3(Mathf.Sign(local.x)*.741f,.487f,0);
                    foot += Mathf.Abs(local.x) > Mathf.Abs(local.z) ? Vector3.right * (.2025f * Mathf.Sign(local.x))
                        : Vector3.forward * (.4805f * Mathf.Sign(local.z));
                    seat = Vector3.Scale(foot, WatchLegs(size));
                }
                else seat = new Vector3(0,1.85f,size.Hatch - .499f);
            }
            else
            {
                var survey = new RidgeSite(true,0,receiver.Seat,receiver.Kind,0,0);
                float best = float.PositiveInfinity;
                seat = default;
                for (int i=0;i<PortCount;i++)
                {
                    var point = Socket(survey,i,out var normal) + normal * SocketLength;
                    float distance = (local-point).sqrMagnitude;
                    if (distance >= best) continue;
                    best = distance;
                    seat = point;
                    facing = rotation * Quaternion.LookRotation(normal);
                }
            }
            return center + Vector3.up * PadHeight + rotation * seat;
        }

        private static Vector3 WatchLegs(RidgeBuildingFit fit) =>
            new Vector3(fit.Size.ScaleX,fit.Bearing / WatchJoint,fit.Depth * .309f);

        // QuayAxle carries two end fittings only. Where an exposed joint
        // needs a continuous spindle use the through-shaft of the reel.
        private static void Axle(Transform parent, Material works, Vector3 a, Vector3 b, float radius)
        {
            var pivot = RidgeKit.Place(parent,"QuayReel",(a+b)*.5f,works);
            Vector3 line = b-a;
            pivot.localRotation = Quaternion.LookRotation(line,
                Mathf.Abs(line.normalized.y) > .99f ? Vector3.forward : Vector3.up);
            pivot.localScale = new Vector3(radius/.51f,radius/.51f,line.magnitude/1.16f);
        }

        private sealed partial class Building
        {
            private readonly RidgeBuildingFit fit;
            private readonly Battery? battery;
            private LiftCar? upper, lower;
            private Transform? hatch;
            private int lastRepair = -1, repairStart;
            private float liftSeconds, lastClock;
            private bool carKnown;

            private void Assemble(Transform shell, Material works, Material foliage, ValleyMesh shift, RidgeBuildingCabin lifts)
            {
                if (fit.Watch)
                {
                    if (fit.City) Gallery(shell,works,shift,lifts);
                    else BatteryDrum(shell,works);
                    return;
                }
                var survey = new RidgeSite(true,0,Seat,Kind,0,0);
                for (int i=0;i<PortCount;i++)
                {
                    var point = Socket(survey,i,out var normal);
                    var coupling = RidgeKit.Place(fittings,"QuayAxle",point,works);
                    coupling.localRotation = Quaternion.LookRotation(normal);
                    coupling.localScale = new Vector3(1,.36f,1);
                }
                if (!fit.Office) Dispatch(shell,works,foliage,shift);
                else if (fit.City) CommandArch(shell,works,foliage,shift,lifts);
                else MachineDeck(shell,works,shift);
            }

            // Cars turn between the shaft’s outward lower entrance and its
            // inward upper landing. A power interruption freezes both axes.
            private sealed class LiftCar
            {
                private readonly Transform car;
                private readonly RidgeWaterfront? riders;
                private readonly float datum, travel;

                internal LiftCar(Transform root, Material works, RidgeBuildingCabin lifts,
                    Vector3 point, float stop, float rear)
                {
                    var sill = Child(root,"Public lift sill");
                    sill.localPosition = point;
                    var shaft = RidgeKit.Place(sill,"CampusShaft",Vector3.zero,works);
                    RidgeGlass.Place(shaft,"CampusGlazing");
                    car = RidgeKit.Lift(sill,works,fitShaft:true);
                    travel = stop-CabinFloor;
                    lifts.Fit(shaft,car,stop);
                    datum = car.localPosition.y;
                    var passenger = new ValleyMesh();
                    RidgeWaterfront.Passenger(passenger,new Vector3(-.2f,0,-.33f),2.61f);
                    var rider = Child(car,"Lift passenger");
                    var s = Vector3.Scale(car.localScale,sill.localScale);
                    rider.localScale = new Vector3(1/s.x,1/s.y,1/s.z);
                    rider.localPosition = Vector3.up * CabinFloor;
                    passenger.PlaceChildren(rider,works);
                    riders = rider.GetComponent<RidgeWaterfront>();

                    // The apron, the two landing steps and the railings are
                    // fixed. Nothing bridges the moving interior of the car.
                    float edge = CabinRadius * sill.localScale.z + .018f;
                    for (int i=0;i<2;i++)
                        Step(root,works,point.x,point.z-edge-.152f-i*.30f,CabinFloor*(1-i*.5f),1.27f,.30f);
                    var bridge = RidgeKit.Place(root,"BluewayRamp",
                        point+new Vector3(0,stop-.035f,edge),works);
                    bridge.localScale = new Vector3(.337f,1,(rear-point.z-edge+.12f)/4);
                }

                internal void Present(float phase,bool animate)
                {
                    float fraction = Mathf.SmoothStep(0,1,.5f - .62f * Mathf.Cos(phase));
                    car.SetLocalPositionAndRotation(Vector3.up * (datum+travel*fraction),
                        Quaternion.Euler(0,180*Mathf.SmoothStep(0,1,(fraction-.1f)/.8f),0));
                    if (riders != null && riders.enabled != animate) riders.enabled = animate;
                }
            }

            private static void Step(Transform root,Material works,float x,float z,float height,float width,float depth)
            {
                var tread = RidgeKit.Place(root,"QuayTrough",new Vector3(x,height,z),works);
                tread.localRotation = Quaternion.Euler(180,0,0);
                tread.localScale = new Vector3(width/1.56f,height/.4345f,depth/.58f);
            }

            // Landing and observation room face each other. The car stops
            // outside the finished floor instead of underneath a sealed disc.
            private LiftCar Room(Material works, ValleyMesh shift, RidgeBuildingCabin lifts,
                Vector3 centre, float width, float depth, float height,float liftX)
            {
                // The floor skin begins 11 mm above the datum of the
                // original car. Seat it into the lower cap at both levels.
                centre.y -= .026f;
                height += .03f;
                var room = RidgeKit.Place(fittings,"PublicLift",centre,works);
                room.localScale = new Vector3(width / (2*CabinRadius),height / CabinHeight,depth / (2*CabinRadius));
                RidgeGlass.Place(room,RidgeGlass.PublicCar);
                float floor = height * (CabinFloor / CabinHeight);
                foreach (int side in new[]{-1,1})
                {
                    var point = centre + new Vector3(side * width * .209f,floor,depth * .16f);
                    RidgeWaterfront.Attendant(shift,point,true,side>0,side * .4f);
                }
                return new LiftCar(fittings,works,lifts,new Vector3(liftX,0,fit.LiftZ),
                    centre.y+floor,centre.z-depth*.5f);
            }

            private void Gallery(Transform shell, Material works, ValleyMesh shift, RidgeBuildingCabin lifts)
            {
                shell.localScale = WatchLegs(fit);
                float h = fit.Crown - fit.Bearing;
                upper = Room(works,shift,lifts,new Vector3(0,fit.Bearing,fit.RoomZ),
                    2*fit.Ring,fit.Depth*.665f,h,0);
                var mast = Vector3.up * fit.BatteryY;
                var scale = Vector3.one * ((fit.Top - fit.BatteryY) / .682f);
                RidgeKit.Place(fittings,"ScoutMountCU",mast,works).localScale = scale;
                RidgeKit.Place(fittings,"ScoutPaddleCU",mast,works).localScale = scale;
            }

            private void BatteryDrum(Transform shell, Material works)
            {
                // The old four-shoe pedestal becomes the compact slew drive
                // on top of the armored drum. The moving rail clears its cap.
                shell.localScale = new Vector3(fit.Ring / 2.551f,fit.Bearing / Roof,fit.Ring / 1.893f);
                var drive = Support(fittings,Faction,works);
                drive.localPosition = Vector3.up * fit.Bearing;
                drive.localScale = new Vector3(1.42f,(fit.BatteryY-fit.Bearing) / WatchJoint,1.42f);
                // The service hatch folds up from a fixed machinery rack.
                // The four treads lead to its sill, not to the upper rail.
                var rack = RidgeKit.Place(fittings,"FreightRack",new Vector3(0,-RackFeet*2.2f,fit.Hatch+.91f),works);
                rack.localScale = new Vector3(1,2.2f,1);
                hatch = Child(fittings,"Service hinge");
                hatch.localPosition = new Vector3(0,3f,fit.Hatch);
                var pin = Vector3.right * 1.23f;
                Axle(fittings,works,hatch.localPosition-pin,hatch.localPosition+pin,.163f);
                var door = RidgeKit.Place(hatch,"RadiatorHatchFS",Vector3.down * 1.15f,works);
                door.localRotation = Quaternion.Euler(0,90,0);
                for (int i=0;i<4;i++)
                    Step(fittings,works,0,fit.Hatch-.629f-i*.29f,.17f*(4-i),1.32f,.29f);
            }

            private void CommandArch(Transform shell, Material works, Material foliage, ValleyMesh shift, RidgeBuildingCabin lifts)
            {
                float z = fit.RoomZ;
                shell.localPosition = Vector3.forward * z;
                shell.localScale = new Vector3(fit.Size.ScaleX,fit.Deck / Roof,fit.Depth * .177f);
                float offset = fit.Width * .089f, entry = fit.Width * .139f;
                lower = Room(works,shift,lifts,new Vector3(-offset,fit.Deck,z),
                    fit.Width*.81f,fit.Depth*.665f,fit.Storey,-entry);
                upper = Room(works,shift,lifts,new Vector3(offset,fit.Deck+fit.Storey,z),
                    fit.Width*.794f,fit.Depth*.61f,fit.Storey,entry);
                float sill = .073f * shell.localScale.y;
                for (int sign=-1;sign<=1;sign+=2)
                {
                    var station = RidgeKit.Place(fittings,"EastMarketBay",
                        new Vector3(sign * 2.23f,sill-.006f,-.45f),works);
                    station.localRotation = Quaternion.Euler(0,180,0);
                    RidgeGlass.Place(station,"EastShopGlass");
                    Garden(fittings,works,foliage,new Vector3(sign * 2.22f * shell.localScale.x,
                        2.48f * shell.localScale.y,z),90 * sign);
                    RidgeWaterfront.Attendant(shift,new Vector3(sign*2.24f,sill,-1.67f),true,sign>0,sign*.27f);
                }
            }

            private void Partition(Material works,Vector3 centre,float width,float height,bool rear = false)
            {
                Screen(fittings,centre,width,height,rear);
                for (int side=-1;side<=1;side+=2)
                {
                    var edge = centre + Vector3.right * (side*width*.5f);
                    Axle(fittings,works,edge - Vector3.up*edge.y,edge + Vector3.up*(height*.5f),.068f);
                }
            }

            private void MachineDeck(Transform shell, Material works, ValleyMesh shift)
            {
                shell.localScale = new Vector3(fit.Size.ScaleX,fit.Bearing / Roof,fit.Size.ScaleZ);
                RidgeKit.Place(fittings,"FreightRack",fit.Sample - Vector3.up * RackTop,works);
                RidgeCart.Handcart(fittings,works,shift,new Vector3(-fit.Width * .235f,0,-fit.Depth * .256f),0);
                RidgeWaterfront.Attendant(shift,new Vector3(fit.Width * .154f,0,-fit.Depth * .274f),false,true,1.80f);
                Partition(works,new Vector3(3.21f,1.7f,-1.57f * shell.localScale.z),1.28f,1.05f);
                for (int sign=-1;sign<=1;sign+=2)
                {
                    var wing = RidgeKit.Place(fittings,"AssayTray",Vector3.Scale(
                        new Vector3(1.7f * sign,3.01f,0),shell.localScale),works);
                    float angle = Mathf.Atan(.342f * shell.localScale.y / shell.localScale.x) * Mathf.Rad2Deg;
                    wing.localRotation = Quaternion.Euler(0,0,-angle * sign);
                    wing.localScale = new Vector3(shell.localScale.x * .8f,1,shell.localScale.z * .96f);
                }
            }

            private void Dispatch(Transform shell, Material works, Material foliage, ValleyMesh shift)
            {
                // Move the roof and its columns together. Leave a separate
                // service apron behind it for the paid receiver and cases.
                shell.localPosition = Vector3.forward * fit.Gate;
                shell.localScale = new Vector3(fit.Size.ScaleX,fit.Top / Roof,fit.Depth * .156f);
                for (int level=0;level<2;level++)
                    RidgeKit.Place(fittings,"FreightRack",new Vector3(fit.RackX,
                        level * RackHeight - RackFeet,fit.RackZ),works);
                float desk = -fit.Width * .314f;
                if (fit.City)
                {
                    var bay = RidgeKit.Place(fittings,"EastWeighBay",new Vector3(desk,-.006f,-1.33f),works);
                    RidgeGlass.Place(bay,"EastShopGlass");
                    RidgeWaterfront.Attendant(shift,new Vector3(desk+.32f,0,-.89f),true,true,2.5f);
                    RidgeWaterfront.Attendant(shift,new Vector3(desk+.35f,0,.16f),true,false,-.64f);
                    var arch = RidgeKit.Place(frame,"CommandArchCU",new Vector3(fit.Width * .056f,0,fit.Depth * .379f),works);
                    arch.localScale = new Vector3(fit.Width * .166f,fit.Top * (3.12f / (Roof * Roof)),.235f);
                    for (int sign=-1;sign<=1;sign+=2)
                        Garden(fittings,works,foliage,new Vector3(fit.Width * .34f * sign,fit.Top,
                            fit.Gate + sign * .48f),90 * sign);
                }
                else
                {
                    RidgeKit.Place(fittings,"FreightRack",new Vector3(desk,-RackFeet,.95f),works);
                    var tray = RidgeKit.Place(fittings,"AssayTray",new Vector3(desk+.64f,0,-.93f),works);
                    RidgeKit.Place(AssayFloor(tray),"QuayReel",Vector3.up * .51f,works);
                    RidgeWaterfront.Attendant(shift,new Vector3(desk,0,2.43f),false,true,2.84f);
                    Partition(works,new Vector3(desk,2.02f,2.97f),1.68f,2.2f,true);
                    // Recess the upright cassettes on the separate apron.
                    for (int side=-1;side<=1;side+=2)
                    {
                        Vector3 bearing = new Vector3(-fit.RackX + side * .92f,.166f,fit.RackZ);
                        RidgeKit.Place(fittings,"QuayAxle",bearing,works);
                        var plate = RidgeKit.Place(fittings,"AssayTray",Vector3.zero,works);
                        plate.localRotation = Quaternion.Euler(0,0,-68 * side);
                        plate.localPosition = bearing - plate.localRotation * new Vector3(.675f * side,.10f,0);
                    }
                }
            }

            private void Operate(Contact unit,DuelView view,float clock)
            {
                battery?.Present(clock,view.EffectsThrough);
                if (hatch != null)
                {
                    if (!carKnown || clock < lastClock) lastRepair = -1;
                    foreach (var change in view.Events)
                        if (change.Target == unit.Id && change.Repaired > 0 && change.Tick > lastRepair)
                        {
                            if (lastRepair < 0 || change.Tick-lastRepair > Duel.Rate) repairStart = change.Tick;
                            lastRepair = change.Tick;
                        }
                    float age = lastRepair < 0 ? 2 : clock - lastRepair / (float)Duel.Rate;
                    float elapsed = clock - repairStart / (float)Duel.Rate;
                    float open = Mathf.SmoothStep(0,1,elapsed/.28f) * Mathf.SmoothStep(1,0,(age-.82f)/.52f);
                    hatch.localRotation = Quaternion.Euler(open*31,0,0);
                    lastClock = clock;
                    carKnown = true;
                }
                if (upper == null) return;
                bool powered = (unit.GridHeld & RidgeGrid.Power) == 0;
                // Hold the actual car during a visible power loss and resume
                // from that pose. A new sighting has no private prior history.
                if (!carKnown || clock < lastClock) liftSeconds = powered ? clock : 0;
                else if (powered && !view.Paused) liftSeconds += clock - lastClock;
                lastClock = clock;
                carKnown = true;
                bool animate = powered && !view.Paused && CrewInView();
                upper.Present(liftSeconds*.34f,animate);
                lower?.Present(liftSeconds*.49f,animate);
            }
        }
    }
}
