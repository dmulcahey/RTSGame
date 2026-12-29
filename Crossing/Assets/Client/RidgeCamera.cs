#nullable enable
using UnityEngine;

namespace Crossing
{
    // The view has no reference to the command link. Following a rival never
    // changes the player's machine or the order already in progress.
    internal sealed partial class RidgeCamera
    {
        // Depression from horizontal. Keep inspection and river looks independent
        // while using the same projection for command, overview fitting and dolly.
        private const float DefaultPitch = 41;
        private const float SpecialistPitch = 43;
        // Distance-relative keyboard speed in lens ranges per real second.
        // Keep precision at inspection scale. Shift raises the cruise limit too.
        private const float CommandPan = 1.6f, PanLimit = 170f, FastPan = 1.65f;
        private float CommandPitch = DefaultPitch;
        private readonly Camera lens;
        private readonly ViewRig rig;
        private readonly Transform lintel,walker;
        private readonly System.Collections.Generic.List<(Transform Root,bool Small)> leads=new();
        internal void RegisterLead(Transform root,bool small) => leads.Add((root,small));
        private readonly RidgeMotion motion;
        private RidgeCampusScene? campuses;
        internal void BindCampuses(RidgeCampusScene value)=>campuses=value;

        private RidgeIndustry.PickKit? VisibleKit(DuelView report,Contact target) =>
            industry!=null && ReferenceEquals(report,view) && motion.Visible(report,target) &&
            industry.TryPickKit(report,target,out var kit) ? kit : null;

        internal RidgeIndustry.PickKit.LastSurface? LastSurface(DuelView report,Contact target) =>
            VisibleKit(report,target)?.Freeze(lens,presentation);

        // Resolve a reported hit only against this seat's mounted, current
        // kit. A missing renderer must not turn into a hit on an empty pad.
        internal bool ImpactPoint(DuelView report,Contact target,Vector3 start,Vector3 aim,out Vector3 point,
            bool upperWorks=false)
        {
            point=aim;
            var kit=VisibleKit(report,target);
            if(kit==null || (aim-start).sqrMagnitude<1e-8f) return false;
            if(upperWorks) aim=kit.UpperAim(lens,presentation,aim);
            var ray=new Ray(start,aim-start);
            if(!kit.Hit(lens,presentation,ray,out var depth,solidOnly:true)) return false;
            point=ValleyScene.RayPoint(ray, depth);
            return true;
        }

        private Vector3 Span => view!=null ?
            RidgeField.World(RidgeLayout.OriginX,(view.Layout.Top+view.Layout.Bottom)/2,view.Layout.Station) :
            RidgeField.World(RidgeLayout.OriginX,(RidgeLayout.MinY+RidgeLayout.MaxY)/2);
        private Vector3 centre, origin, offset, commandAim;
        private float distance, pitch, yaw, startDistance, startPitch, startYaw;
        private float targetDistance, targetPitch, targetYaw, progress = 1, duration;
        private float lift,obstructionLift;
        private bool active, followSmall, panorama;
        private Hull focusedKind;
        private RidgeActorKey? focusedActor;
        private Vector2 cursor, pan, panVelocity;
        private float wheel;
        public int Seat { get; private set; }
        private DuelView? view;
        private int? highGround;
        public void Observe(DuelView? current)
        {
            // Observe precedes motion.Advance. Retire a lost sighting before
            // a same-ID replacement can lend it a pose or a foliage window.
            if(FocusId!=0 && (current==null || view==null ||
                !RidgeSelection.SameSession(view,current) || !Reported(current,focusedActor)))
                Detach();
            int? top=current?.Layout.HighGround;
            if (current?.Layout.Scale!=view?.Layout.Scale || top!=highGround)
                boardHeight=RidgeLensFit.PublicHeight(RidgeIndustry.PadHeight,current?.Layout.Scale,top);
            highGround=top;
            view=current;
        }
        public int FocusId { get; private set; }
        public int Mode { get; private set; }
        public float Distance => distance;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
        // An offscreen replay can pin the command lens after normal camera motion.
        internal (Vector3 centre, float distance, float pitch, float yaw)? DiagnosticPose;
#endif
        // Fit the complete home-to-home road at 16:10 including the near corners.
        // Keep both approaches in view on narrower windows too.
        public float MaximumDistance
        {
            get
            {
                if(view!=null)
                {
                    var map=view.Layout;
                    // The long diagonal is the limiting axis after an orbit.
                    // Use public terrain and catalogue heights only. A hidden
                    // tower appearing at a corner must never move the lens.
                    float diagonal=new Vector2(.001f*map.Margin,.0005f*(map.Bottom-map.Top)).magnitude;
                    float larger=Mathf.Max(diagonal/lens.aspect,diagonal+boardHeight);
                    return diagonal+boardHeight+1.18f*larger/Mathf.Tan(.5f*Mathf.Deg2Rad*lens.fieldOfView);
                }
                return Mathf.Max(240, .0022f*RidgeLayout.FieldHalfWidth) * AspectScale;
            }
        }

        public RidgeCamera(ViewRig rig, Transform lintel, Transform walker, RidgeMotion motion)
        {
            this.rig = rig;
            lens = rig.Tactical;
            this.lintel=lintel;
            this.walker=walker;
            RegisterLead(lintel,true);
            RegisterLead(walker,false);
            this.motion = motion;
        }

        private float AspectScale => Mathf.Max(1, 1.6f / lens.aspect);
        // At Home, fit the near corners of the command rectangle inside
        // the horizontal field of view as well as the far end of both spans.
        private float Overview
        {
            get
            {
                float x = .001f * (view?.Layout.Margin??RidgeLayout.FieldHalfWidth);
                float z = .0005f * ((view?.Layout.Bottom??RidgeLayout.MaxY) - (view?.Layout.Top??RidgeLayout.MinY));
                if(view!=null) return RidgeLensFit.Board(x,z,boardHeight,CommandPitch,lens.fieldOfView,lens.aspect);
                float angle = CommandPitch * Mathf.Deg2Rad;
                float half = Mathf.Max(x / lens.aspect,z * Mathf.Sin(angle));
                return Mathf.Min(MaximumDistance,z * Mathf.Cos(angle) +
                    1.18f * half / Mathf.Tan(.5f * Mathf.Deg2Rad * lens.fieldOfView));
            }
        }

        private float RotatedOverview
        {
            get
            {
                if(view==null) return Overview;
                float x=view.Layout.Margin*.001f,z=.0005f*(view.Layout.Bottom-view.Layout.Top);
                return RidgeLensFit.Board(x,z,boardHeight,CommandPitch,lens.fieldOfView,lens.aspect,yaw);
            }
        }

        // Following vertical relief changes offset.y even at the exact
        // board centre. Only a real pan should cancel its orbit framing.
        private bool FitBoard => commandAim==Span &&
            (view!=null ? offset.x*offset.x+offset.z*offset.z : offset.sqrMagnitude)<.001f &&
            Mathf.Abs(distance-RotatedOverview)<.1f;
        private float boardHeight=RidgeLensFit.PublicHeight(RidgeIndustry.PadHeight);

        internal static float BoardFit(float x,float z,float tilt,float fov,float aspect,float bearing=0) =>
            RidgeLensFit.Board(x,z,RidgeLensFit.PublicHeight(RidgeIndustry.PadHeight),tilt,fov,aspect,bearing);
        internal static bool Reported(DuelView report,RidgeActorKey? key) =>
            key is { Host:0 } actor && RidgeSelection.Find(report,actor.Id) is { } current &&
            actor.Equals(new RidgeActorKey(report,current));

        private bool TrackingBody => FocusId!=0 && RidgeStats.Mobile(focusedKind) && !RidgeStats.Marine(focusedKind);
        private bool Support => FocusId != 0 && focusedKind != Hull.Lead;
        private bool Structure => Support && !RidgeStats.Mobile(focusedKind);
        private Vector3 Aim => FocusId == 0 ? commandAim :
            motion[FocusId].Position + Vector3.up * motion[FocusId].Height;

        public void Select(int mode)
        {
            if (!active || mode < 0 || mode > 2) return;
            if (mode == 0) { Focus(0); return; }
            int id = mode == 1 ? motion.Lead(Seat) : motion.NextLead(Seat,false);
            if (id != 0) Focus(id);
        }

        // A long vehicle can turn while followed. Fit its swept corners
        // and the taller plant roofs between both HUD bars, accounting for
        // the nearer bottom edge of a tilted view.
        internal static float SpecialistRange(in RidgeMotion.Pose pose,float fieldOfView,float aspect,float runout=0,RidgeScaleSnapshot? scale=null)
        {
            var d = (scale ?? RidgeScale.Default).Site(pose.Kind);
            float reach = Mathf.Max(runout,new Vector2(d.Width,d.Depth).magnitude * .0005f);
            if (pose.Kind == Hull.Parasol) reach = Mathf.Max(reach,pose.Radius * Mathf.Sqrt(2));
            float sine = Mathf.Sin(SpecialistPitch*Mathf.Deg2Rad), cosine = Mathf.Cos(SpecialistPitch*Mathf.Deg2Rad);
            float tangent = Mathf.Tan(fieldOfView*.5f*Mathf.Deg2Rad);
            float vertical = (sine*reach+cosine*pose.Height)/(.58f*tangent)
                + Mathf.Abs(cosine*reach-sine*pose.Height);
            float horizontal = reach/(.74f*tangent*aspect) + cosine*reach + sine*pose.Height;
            return Mathf.Max(vertical,horizontal);
        }

        private float BayReach(int id)
        {
            if (view==null) return 0;
            var host=RidgeSelection.Find(view,id);
            if (host==null || host.Bay==0) return 0;
            var p=RidgeFabrication.Location(host);
            float travel=new Vector2(host.X-p.X,host.Y-p.Y).magnitude;
            return (travel+view.Layout.Scale.Radius(RidgeFabrication.Product(host.Kind)))*.001f;
        }

        // At release a small vehicle can be almost underneath the edge of
        // its producer. Prefer an open approach over a stand on the same
        // public survey. Only choose a bearing on explicit inspection, never
        // in response to a moving contact, a private clearing or an orbit.
        private float InspectionYaw(float preferred,float angle,float range)
        {
            if(view==null) return preferred;
            Vector3 aim=Aim;
            float best=preferred,leastPitch=float.PositiveInfinity;
            bool open=false;
            for(int i=0;i<8;i++)
            {
                float heading=preferred+(i%2==0 ? -1 : 1)*((i+1)/2)*45;
                float tilt=TerrainPitch(view.Layout,aim,range,angle,heading,boardHeight,lens.fieldOfView,lens.aspect);
                if(tilt>leastPitch || tilt==leastPitch && open) continue;
                var ray=new Ray(aim,Quaternion.Euler(tilt,heading,0)*Vector3.back);
                bool opening=Structure || OpenApproach(view.Layout,ray,range);
                if(tilt==leastPitch && !opening) continue;
                bool clear=true;
                foreach(var c in view.Contacts)
                {
                    if (!RidgeDesigns.Building(c.Kind) || c.Kind==Hull.Dock || c.Id==FocusId ||
                        c.BuildTicks>0 || !motion.Visible(c.Id)) continue;
                    ref readonly var roof=ref motion[c.Id];
                    if(RidgeDesigns.Qualifies(c.Kind))
                    {
                        if(!StructureHit(view,c,roof.Position,ray,out var obstruction) || obstruction>=range) continue;
                        clear=false;
                        break;
                    }
                    var site=new RidgeSite(c,bank:view.BankOf(c.Seat));
                    var inverse=Quaternion.Euler(0,-c.Heading*.1f,0);
                    var test=new Ray(roof.Position+inverse*(ray.origin-roof.Position),inverse*ray.direction);
                    var box=new Bounds(roof.Position+Vector3.up*roof.Height,
                        new Vector3(site.LocalHalfX*.002f,2*roof.Height,site.LocalHalfY*.002f));
                    if (!box.IntersectRay(test,out float distance) || distance>=range) continue;
                    clear=false;
                    break;
                }
                if(!clear) continue;
                if(tilt==angle && opening) return heading;
                best=heading;
                leastPitch=tilt;
                open=opening;
            }
            return best;
        }

        // Canopy is a preference, not a collision shape. The direct-lens
        // foreground and selected-actor apertures still handle actual limbs.
        internal static bool OpenApproach(RidgeMap map,Ray ray,float range)
        {
            // Only used when choosing an initial inspection bearing. Retain
            // midpoint and lens, but check the incoming quarter too and split
            // longer approaches at half the public woodland lattice pitch.
            float run=range*Mathf.Sqrt(ray.direction.x*ray.direction.x+ray.direction.z*ray.direction.z);
            const float pitch=RidgeMap.ReliefPitch*.001f;
            int quarters=Mathf.Max(1,Mathf.CeilToInt(Mathf.Min(run,map.Width+map.Height)/(4*pitch)));
            int samples=4*quarters;
            for(int i=1;i<=samples;i++)
            {
                var point=ray.GetPoint(range*((float)i/samples));
                int x=RidgeLayout.OriginX+Mathf.RoundToInt(point.x*1000);
                int y=map.MainY-Mathf.RoundToInt(point.z*1000);
                if(map.WoodlandDensity(x,y)>map.MeadowLight(x,y)) return false;
            }
            return true;
        }

        // RidgeMotion already samples the rendered pose. Do not add a second
        // network buffer or follow a predicted order destination.
        public void Focus(int id,bool keepRange=false)
        {
            var sample=view;
            if (!active || sample==null || id!=0 && (!motion.Visible(id) || !Reported(sample,motion.Actor(id)))) return;
            commandAim = Span;
            FocusId = id;
            focusedActor = id==0 ? null : motion.Actor(id);
            if (id == 0)
            {
                Mode = 0;
                followSmall = false;
                FlyTo(Overview,CommandPitch,0);
                return;
            }
            ref readonly var pose = ref motion[id];
            focusedKind = pose.Kind;
            Mode = pose.Seat == Seat ? 1 : 2;
            followSmall = !Support && pose.Faction == Side.FarShore;
            // Follow starts at the player's elevation and bearing. Only
            // an explicit zoom or tilt takes the lens under the canopy.
            if(keepRange && TrackingBody)
            {
                FlyTo(distance,pitch,yaw);
                return;
            }
            float bearing=Structure && pose.Kind!=Hull.Dock
                ? (RidgeSelection.Find(sample,id)?.Heading??0)*.1f : 0;
            if (RidgeDesigns.Added(pose.Kind))
            {
                float runout=Structure ? BayReach(id) : 0;
                float extent=SpecialistRange(pose,lens.fieldOfView,lens.aspect,runout,sample.Layout.Scale);
                FlyTo(extent,SpecialistPitch,Structure ? bearing+(sample.BankOf(pose.Seat) == 0 ? -22 : 22)
                    : InspectionYaw(pose.Heading+148,SpecialistPitch,extent));
                return;
            }
            if (RidgeStats.Marine(pose.Kind))
            {
                FlyTo(4.7f*pose.Radius*AspectScale,43,pose.Heading+148);
                return;
            }
            if (Support && pose.Kind!=Hull.Dock)
            {
                var size=view!.Layout.Scale.For(pose.Faction,pose.Kind);
                float angle=Structure ? SpecialistPitch : 48;
                float framing=RidgeLensFit.Body(size,pose.Height,angle,lens.fieldOfView,lens.aspect);
                float preferred=Structure ? bearing+(sample.BankOf(pose.Seat)==0 ? -22 : 22) : pose.Heading+148;
                FlyTo(framing,angle,InspectionYaw(preferred,angle,framing));
                return;
            }
            if (Structure)
            {
                FlyTo((pose.Kind==Hull.Depot ? 6.7f : 4.7f) * Mathf.Max(pose.Radius,pose.Height) * AspectScale,43,sample.BankOf(pose.Seat) == 0 ? -22 : 22);
                return;
            }
            // A rolling unit can leave a building as close to its walls as a
            // specialist. Keep the same initial line of sight when zooming out.
            if (Support)
            {
                const float supportRange=3.1f;
                FlyTo(supportRange,48,InspectionYaw(pose.Heading+148,48,supportRange));
                return;
            }
            // Leave room for the forward foot and tool at full extension.
            // Translate the shot in the lens plane so the aim follows the
            // moving chassis without mirroring the gait or changing FOV.
            float range = followSmall ? .37f * RidgeFilm.LintelGameScale : 3.84f;
            float depression=followSmall ? 52 : 14;
            float leadYaw=pose.Heading+(followSmall ? 139 : 148);
            FlyTo(range,depression,InspectionYaw(leadYaw,depression,range));
            var frame = lens.pixelRect;
            float scale = FieldHud.LayoutScale(frame.width, frame.height);
            float height = 2 * range * Mathf.Tan(.5f * Mathf.Deg2Rad * lens.fieldOfView);
            // At full extension the small rig's probe projects lower than April's foot.
            float inset = (followSmall ? 95 : 55) * scale / Mathf.Max(1,frame.height);
            offset = Quaternion.Euler(targetPitch,targetYaw,0) * Vector3.down * (height * inset);
        }

        // K uses only this seat's survey and its reported work alignment.
        public void InspectSpan(int slot,int? proposal=null,int? farY=null)
        {
            if (!active || view == null || (uint)slot >= view.Layout.SpanCount) return;
            Mode = FocusId = 0;
            followSmall = false;
            int y = view.Layout.SpanY(slot);
            int slope=0;
            bool custom = RidgeBridgePermit.IsField(slot);
            if (custom && slot < view.Passages.Length)
            {
                var work = view.Passages[slot];
                if(view.Layout.FreePlacement)
                {
                    // A legal skew may have an impassable straight midpoint.
                    // Centre a draft supplied by this seat even when invalid.
                    var bank=view.Layout.BridgeShores[0];
                    bool InBounds(int n)=>n>=bank.Min && n<=bank.Max;
                    if(!work.Built && work.Builder>0 && (work.Side==view.Seat || work.Seen) &&
                        !farY.HasValue && (!proposal.HasValue || proposal.Value==work.Y+(work.FarY-work.Y)/2))
                    {
                        slope=work.FarY-work.Y;
                        y=work.Y+slope/2;
                    }
                    else if(!work.Built && proposal.HasValue && InBounds(proposal.Value) &&
                        (!farY.HasValue || InBounds(farY.Value)))
                    {
                        slope=farY.GetValueOrDefault(proposal.Value)-proposal.Value;
                        y=proposal.Value+slope/2;
                    }
                    else if(work.Built) slope=view.Layout.SpanFarY(slot)-view.Layout.SpanNearY(slot);
                }
                else if (!work.Built && proposal.HasValue && view.Layout.CanBridge(slot,proposal.Value)) y = proposal.Value;
                else if (work.Builder > 0 && (work.Side == view.Seat || work.Seen)) y = work.Y;
            }
            var map=view.Layout;
            int centreX=map.SpanX(slot);
            commandAim = RidgeField.SpanPoint(map,slot,centreX,y);
            if (custom || slot==RidgeMap.Upstream)
            {
                // Both approaches occupy 34% of the HUD's design width.
                // Centre them at 60%, between the orders and planning cards.
                int half=Mathf.Max(map.SpanHalfLength(slot),map.Approach(slot,1).X-centreX);
                float width=2*half*.001f/.34f;
                float aspect = Mathf.Min(16f / 9, lens.aspect);
                if(slope!=0)
                {
                    float height=Mathf.Abs(slope)*.0005f+half*.001f;
                    float tilt=54*Mathf.Deg2Rad;
                    float reach=height*Mathf.Cos(tilt)+height*Mathf.Sin(tilt)/
                        (.58f*Mathf.Tan(.5f*Mathf.Deg2Rad*lens.fieldOfView));
                    width=Mathf.Max(width,2*reach*aspect*Mathf.Tan(.5f*Mathf.Deg2Rad*lens.fieldOfView));
                }
                float scale=2*aspect*Mathf.Tan(.5f*Mathf.Deg2Rad*lens.fieldOfView);
                if (slot==RidgeMap.Upstream)
                {
                    // Fit both elevated landings, even when the middle is
                    // gone. The public deck survives in the survey.
                    var deck=map.UpstreamDeck;
                    float rise=Mathf.Abs(deck.StartHeight-deck.EndHeight)*.0005f;
                    float fit=RidgeLensFit.Volume(half*.001f,deck.HalfWidth*.001f,rise,54,lens.fieldOfView,aspect);
                    width=Mathf.Max(width,scale*fit);
                }
                commandAim.x -= .10f * width;
                FlyTo(width/scale,54,0);
                return;
            }
            const float heading = -16;
            commandAim -= Quaternion.Euler(0,heading,0)*Vector3.right*7.3f;
            FlyTo(38f*AspectScale,41,heading);
        }

        // Brackets inspect the two banks. Until an opposing HQ has been
        // identified, use the public crossing rather than an inferred start.
        public void RiverView(bool east)
        {
            if (!active || view==null) return;
            Mode = FocusId = 0;
            followSmall = false;
            int bank = east ? 1 : 0;
            Contact? home=null;
            for(int seat=0;seat<view.SeatCount;seat++)
            {
                if(view.BankOf(seat)!=bank) continue;
                home=RidgeHomestead.FoundingHQ(view,seat);
                if(home!=null) break;
            }
            if (home==null)
            {
                commandAim=RidgeField.SpanPoint(view.Layout,0,view.Layout.SpanX(0),view.Layout.SpanY(0));
                FlyTo(65,CommandPitch,east?75:-75);
                return;
            }
            float sign=east ? 1 : -1;
            var size=view.Layout.Scale.For(view.FactionOf(home.Seat),home.Kind);
            commandAim=RidgeField.World(home.X,home.Y,view.Layout.Station);
            commandAim.y=view.Layout.Grade(home.X,home.Y)*.001f+.5f*size.HeightM;
            sign=home.X==RidgeLayout.OriginX ? sign : Mathf.Sign(home.X-RidgeLayout.OriginX);
            FlyTo(RidgeLensFit.Body(size,.5f*size.HeightM,12,lens.fieldOfView,lens.aspect),12,sign*77);
            panorama=true;
        }

        // Fit the entire opening choice on both banks, including the
        // near edge and the protected alloy. Reuse the command lens.
        internal void InspectHome()
        {
            if(!active || view==null) return;
            var ore=view.Layout.Site(RidgeLayout.HomeNode(view.HomePad));
            Mode=FocusId=0;
            followSmall=false;
            var bounds=new Bounds(RidgeField.World(ore.X,ore.Y,view.Layout.Station),Vector3.zero);
            bounds.center+=Vector3.up*(view.Layout.Grade(ore.X,ore.Y)*.001f);
            foreach(var unit in view.Contacts)
            {
                if(unit.Seat!=Seat || unit.Health<=0) continue;
                var size=view.Layout.Scale.For(view.Own,unit.Kind);
                var body=new RidgeSite(unit,bank:view.BankOf(unit.Seat));
                var ground=RidgeField.World(unit.X,unit.Y,view.Layout.Station);
                ground.y=view.Layout.SupportGrade(unit.X,unit.Y)*.001f;
                bounds.Encapsulate(new Bounds(ground+Vector3.up*(.5f*size.HeightM),
                    new Vector3(body.HalfX*.002f,size.HeightM,body.HalfY*.002f)));
            }
            commandAim=bounds.center;
            var halfSize=bounds.extents;
            float framing=RidgeLensFit.Volume(halfSize.x,halfSize.z,halfSize.y,55,lens.fieldOfView,lens.aspect);
            FlyTo(Mathf.Min(MaximumDistance,Mathf.Max(38*AspectScale,framing)),55,0);
        }

        internal Vector3 SurveyCentre => centre;

        // Save lens geometry, never a contact or a historical report. Restore
        // a follow only for the very same currently observed sighting.
        internal readonly struct ReturnView
        {
            internal readonly Vector3 Centre, Offset;
            internal readonly float Range, Pitch, Yaw;
            internal readonly int Id;
            internal readonly RidgeActorKey? Actor;
            internal readonly bool Panorama;
            internal ReturnView(RidgeCamera camera)
            {
                Centre=camera.centre;
                Offset=camera.offset;
                Range=camera.distance;
                Pitch=camera.pitch;
                Yaw=camera.yaw;
                Id=camera.FocusId;
                Actor=Id!=0 ? camera.focusedActor : null;
                Panorama=camera.panorama;
            }
        }

        internal void InspectIncident(int x,int y,bool direct)
        {
            SurveyFocus(x,y,direct:direct);
        }

        private void FinishMove()
        {
            progress=1;
            centre=Aim+offset;
            distance=targetDistance;
            pitch=targetPitch;
            yaw=targetYaw;
        }

        internal bool Restore(in ReturnView saved,bool direct)
        {
            if(!active || view==null || saved.Range<=0) return false;
            if(saved.Id!=0 && Reported(view,saved.Actor) && motion.Visible(saved.Id) &&
                System.Nullable.Equals(saved.Actor,motion.Actor(saved.Id)))
                Focus(saved.Id);
            else
            {
                Mode=FocusId=0;
                focusedActor=null;
                followSmall=false;
                commandAim=saved.Centre;
            }
            FlyTo(Mathf.Min(saved.Range,MaximumDistance),saved.Pitch,saved.Yaw);
            if(FocusId!=0) offset=saved.Offset;
            panorama=saved.Panorama;
            if(direct) FinishMove();
            return true;
        }

        internal void SurveyFocus(int x,int y,bool works=false,bool direct=false)
        {
            if (!active || view==null) return;
            Mode = FocusId = 0;
            followSmall = false;
            commandAim = RidgeField.World(x,y,view.Layout.Station);
            commandAim.y = view.Layout.SupportGrade(x,y)*.001f;
            if(works) FlyTo(82*AspectScale,36,0);
            else FlyTo(Mathf.Clamp(distance,26f*AspectScale,65f*AspectScale),CommandPitch,yaw);
            if(direct) FinishMove();
        }

        // An explicit Base request can follow a cut from the opposite yard.
        // A seat switch, free pan or ordinary survey jump never reframes it.
        internal void SurveyHome(int seat,int x,int y)
        {
            if(!active || view==null || !view.Player(seat) || !(view.PublicAudience || view.Seat==seat)) return;
            SurveyFocus(x,y);
            var home=RidgeHomestead.FoundingHQ(view,seat);
            if(home==null || home.X!=x || home.Y!=y) return;
            targetYaw=YardPose(view,home,commandAim,targetDistance,yaw).Yaw;
        }

        private void FlyTo(float range, float angle, float heading)
        {
            obstructionLift=0;
            origin = centre;
            startDistance = distance;
            startPitch = pitch;
            startYaw = yaw;
            targetDistance = range;
            targetPitch = angle;
            targetYaw = startYaw + Mathf.DeltaAngle(startYaw,heading);
            float route = Vector3.Distance(origin, Aim);
            lift = Mathf.Max(0, route - Mathf.Max(startDistance, targetDistance));
            duration = .50f + .16f * Mathf.Abs(Mathf.Log(targetDistance / startDistance));
            duration = Mathf.Max(duration, Mathf.Lerp(.50f, 1.25f, Mathf.InverseLerp(6, 80, route)));
            if (FocusId == 0 && commandAim == Span && startDistance > Overview) duration = Mathf.Min(duration, .7f);
            offset = Vector3.zero;
            pan = panVelocity = Vector2.zero;
            wheel = 0;
            panorama=false;
            progress = 0;
        }

        // Keep the lens stationary when the player takes control, an actor
        // dies, or the server removes it from this seat's observations.
        private void Detach()
        {
            Mode = FocusId = 0;
            focusedActor=null;
            obstructionLift=0;
            commandAim = Span;
            progress = 1;
            targetDistance = distance;
            targetPitch = pitch;
            targetYaw = yaw;
            offset = centre - commandAim;
            followSmall = false;
        }

        // Reuse ViewRig's screen-relative movement at the current range. Its
        // rescue view has no tether to an individual Ridge support to release.
        public void Pan(Vector2 motion, float dt) => Pan(motion, dt, motion != Vector2.zero &&
            RidgeBindings.Shift);

        internal void Pan(Vector2 motion, float dt, bool boost)
        {
            if (!active || dt <= 0) return;
            if (motion == Vector2.zero && pan.sqrMagnitude < .000001f)
            {
                pan = panVelocity = Vector2.zero;
                return;
            }
            if (FocusId != 0 || progress < 1 || commandAim != Span) Detach();
            dt = Mathf.Min(dt, .1f);
            Vector2 input = Vector2.ClampMagnitude(motion, 1) * (boost ? FastPan : 1);
            pan = Vector2.SmoothDamp(pan, input, ref panVelocity, .045f, Mathf.Infinity, dt);
            Vector3 direction = Quaternion.Euler(0, yaw, 0) * new Vector3(pan.x, 0, pan.y);
            float rate = Mathf.Lerp(.85f, CommandPan, Mathf.InverseLerp(4, 18, distance));
            Vector3 next = centre + direction * (Mathf.Clamp(distance * rate, .35f, PanLimit) * dt);
            // Leave room on each approach. An off-centre wheel move can put
            // the pivot farther out, so let it travel back without a snap.
            var layout=view?.Layout ?? RidgeMap.Reference;
            float bank = layout.Margin * .001f + 5;
            next.x = Mathf.Clamp(next.x, Mathf.Min(-bank, centre.x), Mathf.Max(bank, centre.x));
            next.z = Mathf.Clamp(next.z, Mathf.Min((layout.MainY-layout.Bottom)*.001f-7, centre.z), Mathf.Max((layout.MainY-layout.Top)*.001f+7, centre.z));
            offset = next - Aim;
        }

        // Unity provides window pixels in the same space as ScreenPointToRay.
        // Preserve the deck point or the inspection plane on every dolly step.
        public void Zoom(float ticks, Vector2 pixel)
        {
            if (!active || ticks == 0 || !lens.pixelRect.Contains(pixel)) return;
            cursor = pixel;
            wheel += ticks;
        }

        // Tilt around the point under the reticle. Camera settings are
        // presentation state. Actor inspection has its own framing.
        public void Tilt(float degrees)
        {
            if(!active || degrees==0) return;
            if(TrackingBody)
            {
                // The command pitch is independent of a low unit orbit.
                // Move both ends during a flight, just as for yaw.
                float requested=progress<1 ? targetPitch : pitch;
                float delta=Mathf.Clamp(requested+degrees,8,65)-requested;
                targetPitch=requested+delta;
                startPitch=Mathf.Clamp(startPitch+delta,8,65);
                pitch=Mathf.Clamp(pitch+delta,8,65);
                return;
            }
            if(FocusId!=0 || distance<4) return;
            bool overview=FitBoard;
            if(progress<1) Detach();
            CommandPitch=Mathf.Clamp(pitch+degrees,28,65);
            pitch=targetPitch=CommandPitch;
            if(overview) distance=targetDistance=RotatedOverview;
        }

        public void Orbit(float degrees)
        {
            if (degrees == 0) return;
            bool overview=active && progress>=1 && view!=null &&
                FocusId==0 && FitBoard;
            // The channel narrows under the lift and the train shed. Pan the
            // panorama from the lookout instead of pushing the eye into a roof.
            if (commandAim != Span && (panorama || view==null))
            {
                Vector3 oldRay = Quaternion.Euler(targetPitch,targetYaw,0) * Vector3.forward;
                Vector3 newRay = Quaternion.Euler(targetPitch,targetYaw + degrees,0) * Vector3.forward;
                commandAim += (newRay - oldRay) * targetDistance;
            }
            // Apply the turn equally to both ends so crossing 180 degrees
            // cannot flip the direction of an active zoom transition.
            if (Mode != 0)
                offset = Quaternion.AngleAxis(degrees, Vector3.up) * offset;
            startYaw += degrees;
            targetYaw += degrees;
            yaw += degrees;
            if(overview) distance=targetDistance=RotatedOverview;
        }

        internal void SwitchObserver(DuelView entry)
        {
            Observe(entry);
            Seat = entry.Seat;
            if (FocusId!=0 || progress<1) Detach();
        }

        // Choose once, before input. Keep the requested view if clear, then
        // try the opposite receiving face and the ordinary inspection bearings.
        // Only the requested home's own reported crew, HQ and works participate.
        private static readonly float[] YardOffsets={0,180,45,-45,90,-90,135,-135};
        private (Vector3 Centre,float Range,float Yaw) YardPose(DuelView entry,Contact home,
            Vector3 pivot,float range,float preferred,float window=0)
        {
            // The initial fit is asymmetric. Test the eye we will actually
            // use at each bearing. Explicit jumps keep their range and aim.
            (Vector3 Centre,float Range,float Yaw) Candidate(float bearing) => window>0
                ? FrameYard(entry,home,window,range,bearing) : (pivot,range,bearing);
            var best=Candidate(preferred);
            if(!ReferenceEquals(motion.Frame.Report,entry) || !entry.Reports(home) ||
               !motion.Visible(entry,home) || home.BuildTicks!=0) return best;
            var subjects=new System.Collections.Generic.List<Vector3>(RidgeLayout.SlotCount+1);
            bool Nearby(int x,int y)=>Mathf.Abs(x-home.X)<=RidgeHomestead.Radius &&
                Mathf.Abs(y-home.Y)<=RidgeHomestead.Radius;
            foreach(var unit in motion.Groups.Company)
            {
                if(unit.Seat!=home.Seat || unit.Kind!=Hull.Worker || !motion.Visible(entry,unit) ||
                   !Nearby(unit.X,unit.Y)) continue;
                ref readonly var pose=ref motion[unit.Id];
                subjects.Add(pose.Position+Vector3.up*pose.Height);
            }
            if(subjects.Count==0) return best;
            int pad=entry.HomeFor(home.Seat);
            if(pad>=0 && entry.KnownSeam(RidgeLayout.HomeNode(pad)))
            {
                int node=RidgeLayout.HomeNode(pad);
                var seam=entry.Layout.Site(node);
                if(Nearby(seam.X,seam.Y))
                    subjects.Add(RidgeIndustry.AssayBounds(RidgeIndustry.AssayBed(entry.Layout,node).Floor,
                        entry.Layout.Scale.DryOre(seam.Type)).center);
            }
            var hq=VisibleKit(entry,home);
            var basePoint=motion[home.Id].Position;
            var size=entry.Layout.Scale.For(entry.FactionOf(home.Seat),home.Kind);
            var roof=new Bounds(Vector3.up*(.5f*size.HeightM),new Vector3(size.WidthM,size.HeightM,size.DepthM));
            var local=Quaternion.Euler(0,-home.Heading*.1f,0);
            float focal=QualitySettings.lodBias*.5f*Mathf.Abs(lens.projectionMatrix.m11);
            int misses=int.MaxValue;
            foreach(float turn in YardOffsets)
            {
                var trial=turn==0 ? best : Candidate(preferred+turn);
                float tilt=TerrainPitch(entry.Layout,trial.Centre,trial.Range,CommandPitch,trial.Yaw,
                    boardHeight,lens.fieldOfView,lens.aspect);
                var eye=trial.Centre+Quaternion.Euler(tilt,trial.Yaw,0)*Vector3.back*trial.Range;
                int blocked=0;
                foreach(var subject in subjects)
                {
                    var delta=subject-eye;
                    var ray=new Ray(eye,delta);
                    float length=delta.magnitude;
                    // The first HQ frame precedes its renderers. Retain the
                    // oriented foundation test until the live kit is available.
                    bool behind=hq!=null ? hq.Obstructs(ray,length,focal) :
                        roof.IntersectRay(new Ray(local*(eye-basePoint),local*delta),out float at) && at<length;
                    if(behind || campuses!=null && campuses.Obstructs(entry,home.Seat,ray,length,focal)) blocked++;
                    if(blocked>=misses) break;
                }
                if(blocked>=misses) continue;
                best=trial;
                misses=blocked;
                if(misses==0) break;
            }
            return best;
        }

        private (Vector3 Centre,float Range,float Yaw) FrameYard(DuelView entry,Contact home,
            float window,float opening,float bearing)
        {
            var map=entry.Layout;
            float hudHeight=1/FieldHud.LayoutScale(lens.aspect,1f);
            var frame=new RidgeLensFit.Yard(CommandPitch,lens.fieldOfView,lens.aspect,(float)(1d-2d*166/hudHeight));
            var yard=RidgeField.World(home.X,home.Y,map.Station);
            var turn=Quaternion.Euler(0,bearing,0);
            var inverse=Quaternion.Inverse(turn);
            var axis=turn*Vector3.right;
            float c=Mathf.Abs(axis.x),s=Mathf.Abs(axis.z);
            void Include(int x,int y,RidgeSize size,int halfX,int halfY)
            {
                var point=RidgeField.World(x,y,map.Station);
                // A player can leave crew or the first deposit across the map.
                // Keep the camera on the HQ when that happens.
                if((point-yard).sqrMagnitude>window*window) return;
                // Solve the same asymmetric HUD fit in the chosen bearing.
                var local=inverse*point;
                frame.Include(local.x,.001f*map.SupportGrade(x,y),local.z,.001f*(c*halfX+s*halfY),
                    size.HeightM,.001f*(c*halfY+s*halfX));
            }
            int last=entry.SeatCount==RidgeCapacity.PairedSeats ?
                RidgeHomestead.OpeningId(Seat,RidgeLayout.SlotCount+RidgeMap.GuardStartCount) : int.MaxValue;
            foreach(var unit in entry.Contacts)
            {
                if(unit.Seat!=Seat || unit.Id>last || unit.Health<=0) continue;
                var size=entry.Layout.Scale.For(entry.Own,unit.Kind);
                var body=new RidgeSite(unit.Id,unit.Seat,unit.Kind,unit.X,unit.Y,size.HalfX,size.HalfY,unit.Heading,map.Scale,bank:entry.BankOf(unit.Seat));
                Include(unit.X,unit.Y,size,body.HalfX,body.HalfY);
            }
            var seam=map.Site(RidgeLayout.HomeNode(entry.HomePad));
            var ore=entry.Layout.Scale.DryOre(seam.Type);
            Include(seam.X,seam.Y,ore,ore.HalfX,ore.HalfY);
            float floor=.001f*map.Grade(home.X,home.Y);
            var pose=frame.Fit(floor);
            floor=LocalGrade(turn*new Vector3(pose.X,floor,pose.Z),floor);
            pose=frame.Fit(floor);
            return (turn*new Vector3(pose.X,floor,pose.Z),Mathf.Clamp(pose.Distance,opening,MaximumDistance),bearing);
        }

        public void Start(DuelView entry,bool whole=false,(int X,int Y)? watchYard=null)
        {
            active = true;
            obstructionLift=0;
            focusedActor=null;
            panorama=false;
            CommandPitch=DefaultPitch;
            Seat = entry.Seat;
            Observe(entry);
            commandAim = Span;
            Mode = FocusId = 0;
            pan = panVelocity = Vector2.zero;
            // Start with the allied yard, workers and supply route.
            // Home remains a single action to see the entire map.
            var home=RidgeHomestead.FoundingHQ(entry,Seat);
            var seam=entry.Layout.Site(RidgeLayout.HomeNode(entry.HomePad));
            // Arrival after a loss must never reveal an old location.
            int x=home?.X??seam.X, y=home?.Y??seam.Y;
            int lead=motion.Lead(Seat);
            centre=RidgeField.World(x,y,entry.Layout.Station);
            float opening=38f*AspectScale;
            float window=opening*Mathf.Tan(.5f*lens.fieldOfView*Mathf.Deg2Rad)*lens.aspect;
            float bearing=0;
            if(!whole && home!=null)
                (centre,opening,bearing)=entry.PublicAudience ? FrameYard(entry,home,window,opening,0) :
                    YardPose(entry,home,centre,opening,0,window);
            else
            {
                if(lead!=0 && ((motion[lead].Position-centre).sqrMagnitude<window*window))
                    centre=Vector3.Lerp(centre,motion[lead].Position,.35f);
                centre.y=entry.Layout.SupportGrade(RidgeLayout.OriginX+Mathf.RoundToInt(centre.x*1000),
                    entry.Layout.MainY-Mathf.RoundToInt(centre.z*1000))*.001f;
            }
            offset = centre - Span;
            if (whole) { centre=Span; offset=Vector3.zero; }
            targetDistance = distance = whole ? Overview : opening;
            targetYaw = yaw = bearing;
            targetPitch = pitch = CommandPitch;
            progress = 1;
            wheel = 0;
            if(!whole || watchYard is not { } yard) return;
            SurveyFocus(yard.X,yard.Y,direct:true);
            if(!entry.PublicAudience || home==null || home.X!=yard.X || home.Y!=yard.Y) return;
            targetYaw=yaw=YardPose(entry,home,centre,distance,yaw).Yaw;
        }

        public void Present(bool playing, Side own, float dt, float time)
        {
            presentation++;
            if (!playing)
            {
                active = false;
                focusedActor=null;
                obstructionLift=0;
                commandAim = Span;
                Mode = FocusId = 0;
                bool small = own == Side.FarShore;
                float heading = (small ? 65 : -24) + 10 * Mathf.Sin(time * .24f);
                float range = small ? .39f : 3.91f;
                var focus = (small ? lintel.position : walker.position) + Vector3.up * (small ? .05f : .73f);
                Place(focus + Quaternion.Euler(0,heading,0) * Vector3.right * (range*.14f),
                    range, small ? 52 : 14, heading);
                return;
            }
            Advance(dt);
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            // Pinned replay and review cameras are witnesses, even when
            // the subject is obstructed. Never rescue them with a live orbit.
            if (DiagnosticPose.HasValue)
            {
                (centre,distance,pitch,yaw) = DiagnosticPose.Value;
                Place(centre,distance,pitch,yaw);
                return;
            }
#endif
            // Leave the stored command pose and return view alone. A flyover
            // can interpolate its aim through a ridge on the way to a unit.
            var pivot=centre;
            if(progress<1) pivot.y=Mathf.Max(pivot.y,LocalGrade(pivot,pivot.y));
            float live=LivePitch(pivot,distance,pitch);
            bool tracking=TrackingBody;
            if(tracking && progress>=1 && view!=null)
            {
                float required=ClearWorks(view,pivot,distance,live);
                obstructionLift=EaseClearance(obstructionLift,required-pitch,dt);
                live=Mathf.Min(90,pitch+obstructionLift);
            }
            Place(pivot,distance,live,yaw,tracking);
        }

        // Consume controls once, independently of render callbacks.
        internal void Advance(float dt)
        {
            // A dropped absence must release the old tether too. An explicit
            // refocus above has already bound the newly observed contact.
            if (FocusId != 0 && (!motion.Visible(FocusId) || !System.Nullable.Equals(motion.Actor(FocusId),focusedActor))) Detach();
            if (wheel != 0)
            {
                if (commandAim != Span)
                {
                    commandAim = Span;
                    offset = centre - Aim;
                }
                // A free dolly keeps the pointer anchor. A moving subject
                // remains the anchor even if zoom starts during acquisition.
                if (progress < 1 && !TrackingBody)
                {
                    progress = 1;
                    targetDistance = distance;
                    targetPitch = pitch;
                    targetYaw = yaw;
                    offset = centre - Aim;
                }
                // Reverse immediately even while a long trackpad flick is easing out.
                if ((targetDistance - distance) * wheel > 0) targetDistance = distance;
                targetDistance = Mathf.Clamp(targetDistance * Mathf.Exp(-wheel * .115f),
                    Mode == 0 ? .19f : (Structure || RidgeStats.Marine(focusedKind) || RidgeConvoy.Large(focusedKind))
                    ? (view!=null && RidgeDesigns.Qualifies(focusedKind) ?
                        .19f : 2.4f * motion[FocusId].Radius) :
                    Support ? 1.04f : followSmall ? .136f * RidgeFilm.LintelGameScale : .64f, MaximumDistance);
                wheel = 0;
            }
            if (progress < 1)
            {
                progress = Mathf.Min(1, progress + dt / duration);
                float blend = Mathf.SmoothStep(0, 1, progress);
                // Route an inspection-to-inspection switch over both bodies.
                float span = Mathf.Exp(Mathf.Lerp(Mathf.Log(startDistance), Mathf.Log(targetDistance), blend));
                float arc = 4 * blend * (1 - blend);
                float crossing = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(5, 25, lift));
                distance = Mathf.Min(MaximumDistance, span + lift * Mathf.Lerp(arc, arc * arc, crossing));
                float travel = Mathf.Abs(targetDistance - startDistance) < .001f
                    ? blend : (span - startDistance) / (targetDistance - startDistance);
                // On a bank-to-bank switch, rise before leaving the first
                // machine and finish horizontal travel before descending.
                centre = Vector3.Lerp(origin, Aim + offset, Mathf.Lerp(travel, Mathf.SmoothStep(0, 1, blend), crossing));
                pitch = Mathf.Lerp(Mathf.Lerp(startPitch, targetPitch, blend), CommandPitch, crossing * arc);
                yaw = Mathf.Lerp(startYaw, targetYaw, blend);
            }
            else
            {
                centre = Aim + offset;
                if (distance != targetDistance && dt > 0) Dolly(dt);
            }
            if(FocusId==0 && commandAim==Span && progress>=1)
            {
                centre.y=LocalGrade(centre,view!=null ?
                    view.Layout.Terrace(centre.x,centre.z):RidgeLayout.Level(centre.x));
                offset.y=centre.y;
            }
        }

        // A blocked arm lifts immediately. When the obstacle leaves the
        // orbit ease back only to the player's requested angle, even on a
        // steep downslope. Camera relief never changes a command or target.
        internal static float EaseClearance(float prior,float required,float dt)
        {
            float floor=Mathf.Max(0,required);
            float extra=Mathf.Max(0,prior-floor)*Mathf.Exp(-Mathf.Max(0,dt)*8);
            return extra<.01f ? floor : floor+extra;
        }

        // A horizontal ray through the rotated site supplies the nearest
        // possible roof edge. Preserve bearing, radius and target. Either
        // rise above the roof or shorten the horizontal arm inside the edge.
        internal static float RoofPitch(Vector3 pivot,Vector3 back,float range,float angle,
            Vector3 foot,float heading,float halfWidth,float halfDepth,float height)
        {
            float pad=Mathf.Max(EyeClearance,NearPlane(range));
            float rise=foot.y+height+pad-pivot.y;
            if(rise<=0 || range<=pad || angle>=90) return angle;
            float radians=heading*Mathf.Deg2Rad,c=Mathf.Cos(radians),s=Mathf.Sin(radians);
            var delta=pivot-foot;
            float near=0,far=range;
            if(!Slab(c*delta.x-s*delta.z,c*back.x-s*back.z,halfWidth+pad,ref near,ref far) ||
               !Slab(s*delta.x+c*delta.z,s*back.x+c*back.z,halfDepth+pad,ref near,ref far) || near<=0)
                return angle;
            float tilt=Mathf.Atan2(rise,near);
            float inside=Mathf.Acos(Mathf.Clamp01(near/range));
            return Mathf.Max(angle,Mathf.Min(tilt,inside)*Mathf.Rad2Deg);

            static bool Slab(float at,float along,float extent,ref float first,ref float last)
            {
                if(along==0) return Mathf.Abs(at)<=extent;
                float a=(-extent-at)/along,b=(extent-at)/along;
                first=Mathf.Max(first,Mathf.Min(a,b));
                last=Mathf.Min(last,Mathf.Max(a,b));
                return last>=first;
            }
        }

        private float ClearWorks(DuelView report,Vector3 pivot,float range,float angle)
        {
            if(!ReferenceEquals(report,motion.Frame.Report)) return angle;
            var back=Quaternion.Euler(0,yaw,0)*Vector3.back;
            float required=angle;
            // Only the viewer's live building groups are eligible. A hidden
            // factory, remembered pin or camera-invisible actor cannot steer.
            Check(motion.Groups.Industry);
            Check(motion.Groups.Specialists);
            Check(motion.Groups.Fleet);
            return required;

            void Check(System.Collections.Generic.List<Contact> group)
            {
                foreach(var c in group)
                {
                    if(!RidgeDesigns.Building(c.Kind) || c.BuildTicks>0 || !motion.Visible(report,c)) continue;
                    ref readonly var pose=ref motion[c.Id];
                    float reach=range+pose.Radius;
                    float x=pose.Position.x-pivot.x,z=pose.Position.z-pivot.z;
                    if(x*x+z*z>reach*reach) continue;
                    var site=new RidgeSite(c);
                    float tilt=RoofPitch(pivot,back,range,angle,pose.Position,c.Heading*.1f,
                        site.LocalHalfX*.001f,site.LocalHalfY*.001f,2*pose.Height);
                    if(tilt<=required) continue;
                    // A real aperture between struts is clear. A missing
                    // mounted pick kit cannot establish an obstruction.
                    if(c.Kind!=Hull.Dock)
                    {
                        var kit=VisibleKit(report,c);
                        var toward=Quaternion.Euler(angle,yaw,0)*Vector3.back;
                        if(kit==null || !kit.Hit(lens,presentation,new Ray(pivot,toward),out float hit,
                            solidOnly:true) || hit>=range) continue;
                    }
                    required=tilt;
                }
            }
        }

        private float LivePitch(Vector3 pivot,float range,float angle) =>
            view==null || panorama || FitBoard ? angle :
                TerrainPitch(view.Layout,pivot,range,angle,yaw,boardHeight,lens.fieldOfView,lens.aspect);

        private const float EyeClearance=.012f;
        private static float NearPlane(float range) => Mathf.Max(.004f,range*.014f);

        // A clear eye alone misses a crest between the lens and its pivot.
        // Sweep the public support along the orbit's horizontal radius. Each
        // obstruction can be cleared by looking over it or by shortening the
        // horizontal arm as we tilt. Neither changes bearing, radius or aim.
        internal static float TerrainPitch(RidgeMap map,Vector3 pivot,float range,float angle,float bearing,
            float ceiling,float fieldOfView,float aspect)
        {
            if(range<=0 || angle<=0 || angle>=90 || pivot.y>=ceiling) return angle;
            float radians=angle*Mathf.Deg2Rad;
            float near=Mathf.Max(EyeClearance,NearPlane(range));
            // An angular clearance survives the shortening arm on a steep
            // slope. A fixed vertical offset at the old eye does not.
            float margin=Mathf.Asin(Mathf.Clamp01(near/range));
            float slope=Mathf.Tan(radians-margin);
            float arm=range*Mathf.Cos(radians);
            float reach=slope>0 ? Mathf.Min(arm,(ceiling-pivot.y)/slope) : arm;
            var back=Quaternion.Euler(0,bearing,0)*Vector3.back;
            // Same three sets of crossings as RidgeMap.ReliefClear. Between
            // adjacent edges of the inland survey the grade and the sight
            // line are both linear. A regular stride can miss a sharp fold
            // between two clear samples, even on a short inspection arm.
            const float pitch=RidgeMap.ReliefPitch*.001f;
            float step=Mathf.Min(pitch,arm)*.25f;
            if(step<=0) return angle;
            float tilt=angle;
            float shore=(map.MainY-map.ShelfTop)/1000f;
            float side=map.LandMargin/1000f;
            float rear=(map.MainY-map.Bottom)/1000f;
            var end=pivot+back*reach;
            bool Inland(Vector3 point) =>
                Mathf.Abs(point.x)<side && point.z<shore && point.z>rear;
            if(Inland(pivot) && Inland(end))
            {
                // Retreat behind the preceding edge if the lens cannot
                // climb over a fold. The tightest family of parallel edges
                // bounds that interval, including the terminal partial cell.
                step=pitch/Mathf.Max(Mathf.Max(Mathf.Abs(back.x),Mathf.Abs(back.z)),Mathf.Abs(back.x+back.z));
            }
            else
            {
                // CoastalRelief starts at the chart's corner. Its knots
                // lie between the ghost rows of the inland survey. A short
                // arm can cross a dry crest between two equal-step probes.
                Grid(map.Margin/1000f,(map.MainY-map.Top)/1000f);
                // Keep the short probes for wet edges and clipped coast
                // polygons, whose boundaries need not fall on a grid line.
                int samples=Mathf.CeilToInt(reach/step);
                for(int i=1;i<samples;i++) Probe(i*step);
            }
            // The support grid extends a half cell past the land limits.
            // Work in metres relative to its west and north edges, with
            // positive wire Y pointing south. NW-SE edges have constant X-Y.
            Grid(side+pitch*.5f,shore+pitch*.5f);
            Probe(reach);
            return ForegroundPitch(map,pivot,back,range,tilt,bearing,ceiling,fieldOfView,aspect);

            void Grid(float west,float north)
            {
                float x=pivot.x+west%pitch,y=north%pitch-pivot.z;
                Edges(x,back.x);
                Edges(y,-back.z);
                Edges(x-y,back.x+back.z);
            }

            void Edges(float start,float direction)
            {
                if(direction==0) return;
                if(direction<0) { start=-start; direction=-direction; }
                float first=(Mathf.FloorToInt(start/pitch)+1)*pitch-start;
                float span=reach*direction;
                for(float delta=first;delta<span;delta+=pitch)
                    Probe(delta/direction);
            }

            void Probe(float along)
            {
                float rise=PublicGrade(map,pivot+back*along)-pivot.y;
                if(rise<=along*slope) return;
                float over=Mathf.Atan2(rise,along)+margin;
                float inside=Mathf.Acos(Mathf.Clamp01((along-step-near)/range));
                tilt=Mathf.Max(tilt,Mathf.Min(over,inside)*Mathf.Rad2Deg);
            }
        }

        // A ridge can graze a clear centre ray and still fill the foreground.
        // Keep the inner half of the command lens open halfway to the pivot.
        // The ground around the target itself belongs in the picture. As with
        // the centre sweep, never react to actors, props or private clearings.
        private static float ForegroundPitch(RidgeMap map,Vector3 pivot,Vector3 back,float range,
            float angle,float bearing,float ceiling,float fieldOfView,float aspect)
        {
            // Bisect the projected height. Halving the field angle leaves
            // a strip of the protected rectangle untested on wide screens.
            float slope=.5f*Mathf.Tan(.5f*fieldOfView*Mathf.Deg2Rad);
            float lateral=aspect*slope;
            float depth=range*.5f;
            const float step=RidgeMap.ReliefPitch*.001f*.25f;
            int count=Mathf.Max(1,Mathf.CeilToInt(depth/step));
            // The 60 sectors span 6 degrees each. On the matched bank
            // orbits, finer intervals followed individual terrain facets
            // too abruptly. Clear views need only the direct probes.
            const float sector=360f/60;
            const float bracket=5;
            float reserve=depth*slope;
            float gap=Clearance(back,angle,true);
            // Once even the upper edge looks down more than 45 degrees,
            // the lens spans more height than horizontal run. Fade out
            // anticipation over the two adjacent heading sectors. Keep
            // the direct obstruction check at every angle.
            float shallow=Mathf.Clamp01((45+.5f*fieldOfView-angle)/(2*sector));
            reserve=Mathf.Max(depth*slope,reserve*shallow);
            if(gap>=reserve) return angle;

            // Only near a grazing shoulder, interpolate across adjacent
            // bearings to anticipate a narrow ridge entering the lens.
            // These samples can raise the temporary pitch but never turn
            // the camera, change the range or select another actor.
            float index=bearing/sector;
            int first=Mathf.FloorToInt(index);
            float core=Mathf.Max(Sweep(first),Sweep(first+1));
            float left=Mathf.Max(core,Sweep(first-1));
            float right=Mathf.Max(core,Sweep(first+2));
            float guard=Mathf.Lerp(left,right,index-first);
            if(gap>0) guard*=Mathf.SmoothStep(1,0,gap/reserve);
            if(guard>angle && Clearance(back,guard)>0) return guard;
            return gap>0 ? angle : Raise(back,angle);

            float Sweep(int edge)
            {
                var direction=Quaternion.Euler(0,edge*sector,0)*Vector3.back;
                return Clearance(direction,0)>0 ? 0 : Raise(direction,0);
            }

            float Clearance(Vector3 direction,float tilt,bool observe=false)
            {
                var rightward=new Vector3(-direction.z,0,direction.x);
                float sin=Mathf.Sin(tilt*Mathf.Deg2Rad),cos=Mathf.Cos(tilt*Mathf.Deg2Rad);
                float delta=depth/count,minimum=float.PositiveInfinity;
                for(int i=count;i>0;i--)
                {
                    float along=i*delta,halfHeight=along*slope;
                    float height=pivot.y+(range-along)*sin;
                    float bottom=height-halfHeight*cos;
                    if(bottom>ceiling) break;
                    var axis=pivot+direction*((range-along)*cos);
                    var lower=direction*(halfHeight*sin);
                    var side=rightward*(along*lateral);
                    float top=height+halfHeight*cos;
                    float front=PublicGrade(map,axis+lower);
                    float fl=PublicGrade(map,axis+lower-side),fr=PublicGrade(map,axis+lower+side);
                    float nearest=Mathf.Max(front,Mathf.Max(fl,fr));
                    minimum=Mathf.Min(minimum,bottom-nearest);
                    if(minimum<=0) return minimum;
                    float ml=PublicGrade(map,axis-side),mr=PublicGrade(map,axis+side);
                    minimum=Mathf.Min(minimum,height-Mathf.Max(ml,mr));
                    float rear=PublicGrade(map,axis-lower);
                    float rl=PublicGrade(map,axis-lower-side),rr=PublicGrade(map,axis-lower+side);
                    float farthest=Mathf.Max(rear,Mathf.Max(rl,rr));
                    minimum=Mathf.Min(minimum,top-farthest);
                    if(observe)
                    {
                        float highest=Mathf.Max(nearest,Mathf.Max(farthest,Mathf.Max(ml,mr)));
                        float lowest=Mathf.Min(Mathf.Min(front,rear),Mathf.Min(Mathf.Min(fl,fr),Mathf.Min(rl,rr)));
                        lowest=Mathf.Min(lowest,Mathf.Min(ml,mr));
                        // Allow one relief span for each side of this
                        // section plus the central ray. Fade the reserve
                        // before a shoulder reaches the rectangle.
                        reserve=Mathf.Max(reserve,3*(highest-lowest));
                    }
                    if(minimum<=0) return minimum;
                }
                return minimum;
            }

            float Raise(Vector3 direction,float low)
            {
                float start=low;
                while(low<90)
                {
                    float high=Mathf.Min(90,low+bracket);
                    if(Clearance(direction,high)>0)
                    {
                        for(int i=0;i<7;i++)
                        {
                            float middle=.5f*(low+high);
                            if(Clearance(direction,middle)>0) high=middle;
                            else low=middle;
                        }
                        return high;
                    }
                    low=high;
                }
                // A deep slot can have no open perspective. Keep the
                // original centre-safe orbit in this case.
                return start;
            }
        }

        private float LocalGrade(Vector3 point,float fallback) =>
            view==null ? fallback : PublicGrade(view.Layout,point);

        private static float PublicGrade(RidgeMap map,Vector3 point)
        {
            int y=map.MainY-Mathf.RoundToInt(point.z*1000);
            int x=RidgeLayout.OriginX+Mathf.RoundToInt(point.x*1000);
            return map.SupportGrade(Mathf.Clamp(x,RidgeLayout.OriginX-map.Margin,RidgeLayout.OriginX+map.Margin),
                             Mathf.Clamp(y,map.Top,map.Bottom))*.001f;
        }

        private void Dolly(float dt)
        {
            // Limit change in magnification, not metres. A single trackpad event
            // can otherwise take the lens from a hinge to mid-valley in one frame.
            float change = Mathf.Log(targetDistance / distance) * (1 - Mathf.Exp(-dt * 19));
            float next = distance * Mathf.Exp(Mathf.Clamp(change, -5 * dt, 5 * dt));
            if (Mathf.Abs(next - targetDistance) < targetDistance * .00005f) next = targetDistance;

            // Rise out of April's low inspection angle before reaching the
            // ridges. Keep the lens stationary in pitch at inspection scale.
            float survey = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(Mathf.Log(4), Mathf.Log(52), Mathf.Log(next)));
            float desired = Mathf.Lerp(targetPitch, CommandPitch, survey);
            float angle = Mathf.MoveTowards(pitch, desired, 25 * Mathf.Abs(Mathf.Log(next / distance)));

            var ray = lens.transform.InverseTransformDirection(lens.ScreenPointToRay(cursor).direction);
            // Use the raised eye for the pointer and collision sweep too.
            // Sweeping from the nominal eye can strand the zoom below a crest.
            float oldTilt=LivePitch(centre,distance,pitch),newTilt=LivePitch(centre,next,angle);
            var before = Quaternion.Euler(oldTilt, yaw, 0);
            var after = Quaternion.Euler(newTilt, yaw, 0);
            // A close-up may aim above the horizon. Moving along the exact
            // pixel ray preserves even a raised grille through the dolly.
            // During tilt the deck supplies a fixed horizontal reference.
            // Supports keep this plane above the toes throughout the orbit.
            Vector3 shift = TrackingBody ? Vector3.zero :
                Mode != 0 && (!Support || Structure && view!=null) && newTilt == oldTilt
                ? before * (ray / ray.z - Vector3.forward) * (distance - next)
                : PointerOffset(before, ray, distance) - PointerOffset(after, ray, next);
            Vector3 eye = centre - before * Vector3.forward * distance;
            Vector3 step = centre + shift - after * Vector3.forward * next - eye;
            if (eye.y + step.y < LocalGrade(eye+step,0)+EyeClearance || IntersectsLead(eye,step) ||
                (Support && IntersectsSupport(eye, step)))
            {
                targetDistance = distance;
                return;
            }
            distance = next;
            pitch = angle;
            centre += shift;
            offset += shift;
        }

        private static Vector3 PointerOffset(Quaternion rotation, Vector3 localRay, float range)
        {
            // Intersect the pixel ray with the horizontal plane through the
            // focus. Subtracting the two offsets also preserves depth through
            // a pitch change. Near the skyline there is no usable ground hit,
            // so bound the reach rather than flipping across the horizon.
            Vector3 forward = rotation * Vector3.forward;
            Vector3 ray = rotation * localRay;
            float along = forward.y / Mathf.Min(ray.y, forward.y * .5f);
            Vector3 point = (ray * along - forward) * range;
            point.y = 0;
            return point;
        }

        private bool IntersectsSupport(Vector3 eye, Vector3 step)
        {
            // Instanced walkers have no Transform. Use the same local-space
            // sweep as the leads around the 0.75-scale WalkerGeometry bounds.
            ref readonly var pose = ref motion[FocusId];
            if(view!=null && RidgeDesigns.Qualifies(pose.Kind))
            {
                var current=RidgeSelection.Find(view,FocusId);
                return current!=null && StructureHit(view,current,pose.Position,new Ray(eye,step),out var depth)
                    && depth<=step.magnitude+.04f;
            }
            if(view!=null && !RidgeDesigns.Added(pose.Kind) && !RidgeFleetView.Afloat(pose.Kind))
            {
                var size=view!.Layout.Scale.For(pose.Faction,pose.Kind);
                var local=Quaternion.Inverse(pose.Rotation);
                return Intersects(local*(eye-pose.Position),local*step,
                    new Vector3(size.WidthM,Mathf.Max(size.HeightM,2*pose.Height),size.DepthM)*.5f+Vector3.one*.06f);
            }
            if (Structure || RidgeStats.Marine(pose.Kind) || RidgeConvoy.Large(pose.Kind))
                return Intersects(eye - pose.Position, step, new Vector3(
                    pose.Radius + .22f, pose.Height * 1.15f, pose.Radius + .22f));
            Quaternion inverse = Quaternion.Inverse(pose.Rotation);
            return Intersects(inverse * (eye - pose.Position), inverse * step, new Vector3(.45f,.62f,.75f));
        }

        private bool IntersectsLead(Vector3 eye,Vector3 step)
        {
            for(int i=0;i<leads.Count;i++)
            {
                var actor=leads[i];
                if(Intersects(eye,step,actor.Root,actor.Small ?
                    new Vector3(.112f,.055f,.112f) : new Vector3(.66f,.79f,.75f))) return true;
            }
            return false;
        }

        private static bool Intersects(Vector3 eye, Vector3 step, Transform actor, Vector3 half) =>
            actor.gameObject.activeInHierarchy &&
            Intersects(actor.InverseTransformPoint(eye), actor.InverseTransformVector(step), half);

        private static bool Intersects(Vector3 start, Vector3 step, Vector3 half)
        {
            // Test the entire dolly segment, including a high-resolution wheel
            // flick that could otherwise tunnel through the carrier in a frame.
            var box = new Bounds(Vector3.up * half.y,half * 2);
            var ray = new Ray(start,step);
            return !box.Contains(start) && box.IntersectRay(ray,out float hit) && hit <= step.magnitude;
        }

        private void Place(Vector3 focus, float range, float angle, float heading,bool tracking=false)
        {
            if (UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline is UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset pipeline)
                pipeline.shadowDistance = Mathf.Clamp(range * 5, 6, Mathf.Max(185, range * 1.5f));
            rig.FrameDeck(range,focus,view?.Layout,boardHeight,tracking);
            lens.nearClipPlane = NearPlane(range);
            Quaternion rotation = Quaternion.Euler(angle, heading, 0);
            lens.transform.SetPositionAndRotation(focus - rotation * Vector3.forward * range, rotation);
        }
    }
}
