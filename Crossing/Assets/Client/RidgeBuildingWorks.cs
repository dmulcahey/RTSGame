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

        // The receivers have delivery banks. Towers instead key the watch
        // ring to the same surveyed skirt. Assay and specialist pads keep
        // the original material without any per-instance properties.
        private static void FinishApron(Transform skirt, RidgeSite site, bool city)
        {
            if (site.Kind is not (Hull.Base or Hull.Depot or Hull.Tower)) return;
            var paint = new MaterialPropertyBlock();
            var scale = skirt.localScale;
            paint.SetVector("_ApronSize", new Vector4(site.LocalHalfX * .001f,site.LocalHalfY * .001f,
                scale.x,scale.z));
            // Outer socket centres in the zero-heading frame used below.
            // Positive local Z is the north delivery face.
            paint.SetVector("_ApronBanks", site.Kind == Hull.Tower ? Vector4.zero :
                new Vector4(Mathf.Abs(Socket(site,0,out _).x),
                Mathf.Abs(Socket(site,RidgeLayout.SlotCount,out _).x),
                Mathf.Abs(Socket(site,PortCount-1,out _).z),RidgeLayout.SlotCount / 2));
            paint.SetVector("_ApronEdge", new Vector4(RidgeFootingCuts.Corner,SocketRadius,
                PlateDepth,city ? 1 : 0));
            skirt.GetComponent<MeshRenderer>().SetPropertyBlock(paint);
        }

        // Set each delivery plate on the same structural member that carries
        // the door. The receiving face, clamp and flash share a single frame.
        private const float LiftEntry = .139f, TreadWidth = 1.27f, TreadDepth = .30f;
        // The gallery, its bridge, stair and car share a single radial frame.
        // Fan the two wings away from the arch about their storey centres.
        // The offset of the approaches follows the aspect of the building.
        private static Quaternion GalleryFrame(RidgeBuildingFit fit, float side, out Vector3 origin)
        {
            float splay = Mathf.Atan2(fit.Width * .094f, fit.RoomZ - fit.LiftZ);
            var turn = Quaternion.AngleAxis(-side * splay * Mathf.Rad2Deg, Vector3.up);
            var centre = new Vector3(side * fit.UpperX, 0, fit.RoomZ);
            origin = centre - turn * centre;
            return turn;
        }

        private static float ApronEdge(RidgeScaleSnapshot scale) =>
            scale.Get("Lift-public").SourceDepth * .0005f + .018f;
        private static float StepCentre(float z,float edge,int stair) =>
            z - edge - .002f - TreadDepth * (stair + .5f);

        private static class Shoe
        {
            // All levels have the same origin at the underside of the plate.
            internal static readonly Bounds Size = RidgeKit.RequirePrefab("IntakeShoe")
                .GetComponent<LODGroup>().GetLODs()[0].renderers[0].GetComponent<MeshFilter>().sharedMesh.bounds;
        }

        private static Vector3 IntakeSupport(RidgeBuildingFit fit, Vector3 socket, Vector3 normal)
        {
            Vector3 at = socket + Vector3.up * PortDepth + normal * (SocketLength - SocketRadius);
            if (!fit.Office || normal.z == 0) return at;
            var half = Shoe.Size.extents;
            if (fit.City)
            {
                // Only the approach side has stairways. Dock at the centre
                // of the lower tread when it covers the regular intake.
                if (normal.z < 0)
                {
                    float side = Mathf.Sign(at.x);
                    var turn = GalleryFrame(fit,side,out var origin);
                    var local = Quaternion.Inverse(turn) * (at - origin);
                    float entry = side * fit.Width * LiftEntry;
                    float edge = ApronEdge(fit.Scale);
                    float lower = StepCentre(fit.LiftZ,edge,1);
                    var across = turn * Vector3.right;
                    float hx = Mathf.Abs(across.x) * half.x + Mathf.Abs(across.z) * half.z;
                    float hz = Mathf.Abs(across.z) * half.x + Mathf.Abs(across.x) * half.z;
                    if (Mathf.Abs(local.x-entry) < TreadWidth*.5f + hx &&
                        local.z + hz > lower - TreadDepth*.5f && local.z - hz < fit.LiftZ - edge)
                        return origin + turn * new Vector3(entry,CabinFloor*.5f,lower);
                }
            }
            else
            {
                // Both CommandKilnFS entries have the same native tread.
                // Allow the shallow grip strips to key into the plate.
                float width = 1.355f * fit.Size.ScaleX;
                if (Mathf.Abs(at.x) < width + half.x)
                {
                    at.x = Mathf.Clamp(at.x,half.x-width,width-half.x);
                    at.y = .046f * fit.Bearing / Roof;
                    at.z = normal.z * (1.849f + 1.693f) * .5f * fit.Size.ScaleZ;
                }
            }
            return at;
        }

        internal static Vector3 ServicePoint(Contact receiver, Side faction, Vector3 center, Vector3 from) =>
            ServicePoint(receiver,faction,center,from,out _);

        internal static Vector3 Intake(Contact receiver, Side faction, Vector3 center, Vector3 from, out Quaternion facing) =>
            ServicePoint(receiver,faction,center,from,out facing,true);

        internal static Vector3 ServicePoint(Contact receiver, Side faction, Vector3 center, Vector3 from,
            out Quaternion facing, bool unload=false,int? bank=null)
        {
            var rotation = Quaternion.Euler(0,receiver.Heading * .1f,0);
            facing = rotation;
            Vector3 local = Quaternion.Inverse(rotation) * from;
            var size = new RidgeBuildingFit(faction,receiver.Kind,receiver.Scale);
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
                var survey = new RidgeSite(true,0,receiver.Seat,receiver.Kind,0,0,scale:receiver.Scale,bank:bank);
                float best = float.PositiveInfinity;
                seat = default;
                for (int i=0;i<PortCount;i++)
                {
                    var socket = Socket(survey,i,out var normal);
                    var point = socket + normal * SocketLength;
                    float distance = (local-point).sqrMagnitude;
                    if (distance >= best) continue;
                    best = distance;
                    seat = unload ? IntakeSupport(size,socket,normal) + Vector3.up * Shoe.Size.max.y : point;
                    facing = rotation * Quaternion.LookRotation(normal);
                }
            }
            return center + Vector3.up * PadHeight + rotation * seat;
        }

        private static Vector3 WatchLegs(RidgeBuildingFit fit) =>
            new Vector3(fit.Size.ScaleX,fit.Bearing / WatchJoint,fit.Depth * .309f);

        // Structural collars and partition posts need a continuous shaft,
        // without the winding of a loaded drum. Keep the axial end faces
        // on a and b as the owning frame changes scale.
        private static void Axle(Transform parent, Material works, Vector3 a, Vector3 b, float radius)
        {
            var pivot = RidgeKit.Place(parent,"QuaySpindle",(a+b)*.5f,works);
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

            private void Assemble(Transform shell, Material works, Material foliage, RidgeBuildingCabin lifts)
            {
                var survey = new RidgeSite(true,0,Seat,Kind,0,0,scale:fit.Scale,bank:Bank);
                FinishApron(skirt,survey,fit.City);
                if (fit.Watch)
                {
                    if (fit.City) Gallery(shell,works,lifts);
                    else BatteryDrum(shell,works);
                    return;
                }
                for (int i=0;i<PortCount;i++)
                {
                    var point = Socket(survey,i,out var normal);
                    var coupling = RidgeKit.Place(fittings,"QuayAxle",point,works);
                    var plate = RidgeKit.Place(fittings,"IntakeShoe",IntakeSupport(fit,point,normal),works);
                    plate.localRotation = coupling.localRotation = Quaternion.LookRotation(normal);
                    coupling.localScale = new Vector3(1,.36f,1);
                }
                if (!fit.Office) Dispatch(shell,works,foliage);
                else if (fit.City) CommandArch(shell,works,foliage,lifts);
                else MachineDeck(shell,works);
            }

            // Cars turn between the shaft’s outward lower entrance and its
            // inward upper landing. A power interruption freezes both axes.
            private sealed class LiftCar
            {
                private readonly Transform car;
                private readonly float travel;

                internal LiftCar(Transform root, Material works, RidgeBuildingCabin lifts,
                    Vector3 point, float stop, Transform room)
                {
                    var sill = Child(root,"Public lift sill");
                    sill.localPosition = point;
                    var shaft = RidgeKit.Place(sill,"CampusShaft",Vector3.zero,works);
                    RidgeGlass.Place(shaft,"CampusGlazing");
                    car = RidgeKit.Lift(sill,works,fitShaft:true,field:true,scale:lifts.Scale);
                    travel = stop-CabinFloor;
                    lifts.Fit(shaft,car,stop);
                    // The apron, the two landing steps and the railings are
                    // fixed. Nothing bridges the moving interior of the car.
                    float edge = ApronEdge(lifts.Scale);
                    for (int i=0;i<2;i++)
                        Step(root,works,point.x,StepCentre(point.z,edge,i),CabinFloor*(1-i*.5f),TreadWidth,TreadDepth);
                    var bridge = RidgeKit.Place(root,"BluewayRamp",
                        point+new Vector3(0,stop-.035f,edge),works);
                    // The landing is offset from the centre of an elliptical
                    // room. Seat both corners on the walking surface. The
                    // outer canopy overhangs the deck and cannot carry the lip.
                    float widthScale = .337f * sill.localScale.x;
                    float corner = Mathf.Abs(point.x-room.localPosition.x) + 2*widthScale;
                    float x = corner / (RidgeKit.PublicInradius * room.localScale.x);
                    float reach = RidgeKit.PublicInradius * room.localScale.z * Mathf.Sqrt(Mathf.Max(0,1-x*x));
                    float span = room.localPosition.z - reach - bridge.localPosition.z;
                    float lip = bridge.Find("Lip").localPosition.z;
                    bridge.localScale = new Vector3(widthScale,1,(Mathf.Max(0,span)+.06f*sill.localScale.z)/lip);
                }

                internal void Present(float phase)
                {
                    float fraction = Mathf.SmoothStep(0,1,.5f - .62f * Mathf.Cos(phase));
                    float datum = RidgeKit.LiftDatum(false,car.localScale.y);
                    car.SetLocalPositionAndRotation(Vector3.up * (datum+travel*fraction),
                        Quaternion.Euler(0,180*Mathf.SmoothStep(0,1,(fraction-.1f)/.8f),0));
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
            private LiftCar Room(Material works, RidgeBuildingCabin lifts,
                Vector3 centre, float width, float depth, float height,float liftX)
            {
                // The floor skin begins 11 mm above the datum of the
                // original car. Seat it into the lower cap at both levels.
                centre.y -= .026f;
                height += .03f;
                var room = RidgeKit.Place(fittings,"PublicLift",centre,works);
                room.localScale = new Vector3(width / (2*fit.CabinRadius),height / fit.CabinHeight,depth / (2*fit.CabinRadius));
                RidgeGlass.Place(room,RidgeGlass.PublicCar);
                float floor = height * (CabinFloor / fit.CabinHeight);
                return new LiftCar(fittings,works,lifts,new Vector3(liftX,0,fit.LiftZ),
                    centre.y+floor,room);
            }

            private void Gallery(Transform shell, Material works, RidgeBuildingCabin lifts)
            {
                shell.localScale = WatchLegs(fit);
                float h = fit.Crown - fit.Bearing;
                upper = Room(works,lifts,new Vector3(0,fit.Bearing,fit.RoomZ),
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

            private void CommandArch(Transform shell, Material works, Material foliage, RidgeBuildingCabin lifts)
            {
                float z = fit.RoomZ;
                shell.localPosition = Vector3.forward * z;
                shell.localScale = new Vector3(fit.Size.ScaleX,fit.Deck / Roof,fit.Depth * .177f);
                float offset = fit.UpperX, entry = fit.Width * LiftEntry;
                var portico = RidgeKit.Place(fittings,"CommandPorticoCU",Vector3.zero,works);
                var survey = portico.Find("Survey").localPosition;
                portico.localScale = new Vector3(fit.Width/survey.x,fit.Deck/survey.y,fit.Depth/survey.z);
                // One cutting serves both stone baskets and the outboard terrace
                // troughs. The inner beds stay low beside the lift bridges.
                var vine = portico.Find("Climbers");
                foreach (var part in vine.GetComponentsInChildren<MeshRenderer>(true))
                    part.sharedMaterial = foliage;
                var mate = UnityEngine.Object.Instantiate(vine,portico,false);
                // Keep the tips clear of the beacon faces from elevated views.
                var basket = vine.localPosition + new Vector3(0,.705f,.11f);
                vine.localPosition = basket;
                mate.localPosition = new Vector3(-basket.x,basket.y,basket.z);
                vine.localScale = new Vector3(1,.54f,.54f);
                mate.localScale = new Vector3(.88f,.50f,.51f);

                // The two terraces share one architectural bay. Retain the
                // lift's landing frame so the bridge still seats on both sides.
                LiftCar Terrace(Vector3 centre, float width, float depth, float liftX)
                {
                    centre.y -= .026f;
                    float height = fit.Storey + .03f;
                    var wing = Child(fittings,"Command wing");
                    var turn = GalleryFrame(fit,Mathf.Sign(liftX),out var origin);
                    wing.SetLocalPositionAndRotation(origin,turn);
                    var landing = Child(wing,"Gallery landing");
                    landing.localPosition = centre;
                    landing.localScale = new Vector3(width / (2*fit.CabinRadius),
                        height / fit.CabinHeight,depth / (2*fit.CabinRadius));
                    var gallery = RidgeKit.Place(landing,"CommandGalleryCU",Vector3.zero,works);
                    var panes = gallery.Find("Panes");
                    var span = panes.Find("Survey").localPosition;
                    gallery.localScale = new Vector3(2*fit.CabinRadius/span.x,
                        fit.CabinHeight/span.y,2*fit.CabinRadius/span.z);
                    var clear = RidgeGlass.Clear;
                    foreach (var window in panes.GetComponentsInChildren<MeshRenderer>(true))
                        window.sharedMaterial = clear;
                    RidgeGlass.Finish(panes);
                    float floor = CabinFloor * landing.localScale.y;
                    float terrace = CabinFloor * span.y / fit.CabinHeight;
                    for (int side=-1;side<=1;side+=2)
                    {
                        var seat = new Vector3(side*3.809f,terrace,-3.184f);
                        float yaw = -side*22.5f;
                        Garden(gallery,works,foliage,seat,yaw);
                        if (side*liftX>0)
                        {
                            var hanging = UnityEngine.Object.Instantiate(vine,gallery,false);
                            hanging.SetLocalPositionAndRotation(seat,Quaternion.Euler(0,yaw,0));
                            hanging.localScale = side<0 ? new Vector3(1.07f,1.02f,1) : Vector3.one;
                        }
                        var bed = RidgeKit.Place(gallery,"GardenWell",
                            new Vector3(side*4.925f,terrace,2.435f),works);
                        bed.localScale = new Vector3(.456f,1,.456f);
                        var flowers = RidgeKit.Place(bed,side<0 ? "GardenBedViolet" : "GardenBedGold",
                            Vector3.up*.439f,foliage);
                        flowers.localScale = new Vector3(1,1.27f,1);
                    }
                    return new LiftCar(wing,works,lifts,new Vector3(liftX,0,fit.LiftZ),
                        centre.y+floor,landing);
                }
                lower = Terrace(new Vector3(-offset,fit.Deck,z),
                    fit.Width*.81f,fit.Depth*.665f,-entry);
                upper = Terrace(new Vector3(offset,fit.Deck+fit.Storey,z),
                    fit.Width*.794f,fit.Depth*.61f,entry);
                float sill = .073f * shell.localScale.y;
                for (int sign=-1;sign<=1;sign+=2)
                {
                    var station = RidgeKit.Place(fittings,"EastMarketBay",
                        new Vector3(sign * 2.23f,sill-.006f,-.45f),works);
                    station.localRotation = Quaternion.Euler(0,180,0);
                    RidgeGlass.Place(station,"EastShopGlass");
                    var shoulder = new Vector3(sign * 2.22f * shell.localScale.x,
                        2.48f * shell.localScale.y,z);
                    Garden(fittings,works,foliage,shoulder,90 * sign);
                    // The negative shoulder sits immediately beneath the lower terrace.
                    if (sign>0)
                    {
                        var hanging = UnityEngine.Object.Instantiate(vine,fittings,false);
                        hanging.SetLocalPositionAndRotation(shoulder,Quaternion.Euler(0,-90,0));
                        hanging.localScale = new Vector3(.93f,.85f,.9f);
                    }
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

            private void MachineDeck(Transform shell, Material works)
            {
                shell.localScale = new Vector3(fit.Size.ScaleX,fit.Bearing / Roof,fit.Size.ScaleZ);
                RidgeKit.Place(fittings,"FreightRack",fit.Sample - Vector3.up * RackTop,works);
                RidgeCart.Handcart(fittings,works,new Vector3(-fit.Width * .235f,0,-fit.Depth * .256f),0);
                Partition(works,new Vector3(3.21f,1.7f,-1.57f * shell.localScale.z),1.28f,1.05f);
            }

            private void Dispatch(Transform shell, Material works, Material foliage)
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
                    // Face the glazed counter toward the apron, with the stock wall inside the spring.
                    var bay = RidgeKit.Place(fittings,"EastWeighBay",new Vector3(desk,-.006f,fit.Depth*.05625f),works);
                    bay.localRotation = Quaternion.Euler(0,180,0);
                    RidgeGlass.Place(bay,"EastShopGlass");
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
                        if (change.Target == unit.Id && change.Repaired > 0 && change.Tick > lastRepair &&
                            unit.InSighting(change))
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
                upper.Present(liftSeconds*.34f);
                lower?.Present(liftSeconds*.49f);
            }
        }
    }
}
