#nullable enable
using System;
using System.Collections.Generic;
using static Crossing.RidgeFlightSweep;

namespace Crossing
{
    // The deck normal in the Guard's yaw frame. Zero Up means level,
    // with no ankle adjustment. Only the deployed Far Shore chassis also
    // seats the two shoes on separate patches, in mm.
    public readonly struct RidgePatrolPose
    {
        public readonly double Right,Forward,Up;
        private readonly double port,starboard;

        internal RidgePatrolPose(double r,double f,double u,double left,double right)
        { Right=r; Forward=f; Up=u; port=left; starboard=right; }

        public static RidgePatrolPose Measure(RidgeMap map,int x,int y,int bearing,Side faction,bool deployed) =>
            map.Scale.FlightPlate(faction,Hull.Patrol,false,deployed)!.Measure(map,x,y,bearing);

        // Inverse shortest rotation from deck up to the surveyed normal.
        // The two fitting pivots and the projectile use this same frame.
        internal (double R,double F,double U) Local(double r,double f,double u)
        {
            double along=r*Right+f*Forward;
            double shift=along/(1+Up)+u;
            return (r-Right*shift,f-Forward*shift,u*Up+along);
        }

        public (double R,double F,double U) AnkleShift(bool left) => Local(0,0,left ? port : starboard);
    }

    // Rigid supports of the neutral patrol chassis, quay and construction
    // racks. The movement envelope and the open working slip do not stop fire.
    // Compile independently of camera, animation, visibility and native LOD.
    internal sealed class RidgeFlightPlate
    {
        internal readonly struct Plate
        {
            internal readonly double Left,Rear,Low,Right,Nose,High,Slope;
            internal Plate(double left,double rear,double low,double right,double nose,double high,int risePerMetre=0)
            { Left=left; Rear=rear; Low=low; Right=right; Nose=nose; High=high; Slope=risePerMetre*.001; }

            internal Plate Fit(in RidgeSize size,int stock)
            {
                double right=stock*(long)size.Width/(1000.0*size.SourceWidth);
                double forward=stock*(long)size.Depth/(1000.0*size.SourceDepth);
                double up=stock*(long)size.Height/(1000.0*size.SourceHeight);
                return new Plate(Left*right,Rear*forward,Low*up,Right*right,Nose*forward,High*up);
            }
        }

        // Measured sections in the editable neutral assemblies. Coordinates in
        // authored mm: right, forward, up (low corner then high). These
        // measured interiors exclude articulated limbs and the working slip.
        private static readonly Plate[] PatrolFS =
        {
            new Plate(-225,-460,480,225,460,660),
            new Plate(-225,-540,550,225,540,625),
            new Plate(-43,582,545,43,682,595),
            new Plate(-11,693,555,11,703,584),
            new Plate(-31,684,546,31,691,594)
        };
        private static readonly Plate[] PatrolCU =
        {
            new Plate(-155,-488,653,155,375,822),
            new Plate(-100,370,700,100,477,795),
            new Plate(-250,-695,907,250,320,981)
        };
        // PatrolCU's closed lower body. Native R/F/U in mm, measured on the
        // fixed rig before the common scale and deck rotation. The waist and
        // chamfer folds are concave. A convex hull would close real gaps.
        private readonly struct Station
        {
            internal readonly double F;
            internal readonly (double R,double F,double U)[] Ring;

            internal Station(double f,double width,double keel,double bottom,double low,
                double high,double crown,double top)
            {
                F=f;
                Ring=new[] { (-width,f,low),(-keel,f,bottom),(keel,f,bottom),(width,f,low),
                    (width,f,high),(crown,f,top),(-crown,f,top),(-width,f,high) };
            }
        }

        private static readonly Station[] PatrolShellCU =
        {
            new Station(-491,183,158.22,629,659.15,802,141,847),
            new Station(-311,248,216.14,569,601.83,843,194,892),
            new Station(-45,195,167.27,594,628.17,814,148,865),
            new Station(318,237,200.42,586,628.21,825,175,888),
            new Station(478,112,91.94,677,692.41,805,78,828)
        };

        private readonly struct Face
        {
            private readonly double r,f,u,d;
            internal Face((double R,double F,double U) a,(double R,double F,double U) b,
                (double R,double F,double U) c)
            {
                r=(b.F-a.F)*(c.U-a.U)-(b.U-a.U)*(c.F-a.F);
                f=(b.U-a.U)*(c.R-a.R)-(b.R-a.R)*(c.U-a.U);
                u=(b.R-a.R)*(c.F-a.F)-(b.F-a.F)*(c.R-a.R);
                d=a.R*r+a.F*f+a.U*u;
            }

            internal double Inside((double R,double F,double U) p) => p.R*r+p.F*f+p.U*u-d;

            internal bool Clip((double R,double F,double U) a,(double R,double F,double U) b,
                ref double first,ref double last) =>
                Axis(Inside(a),Inside(b),0,double.PositiveInfinity,ref first,ref last);
        }

        // Each band follows the transferred triangles between two adjacent
        // octagons. On a convex bevel both inward half-spaces must hold.
        // A re-entrant bevel admits either, preserving the native diagonal.
        private sealed class Band
        {
            private readonly double rear,nose;
            private readonly Face[] walls;
            private readonly (Face A,Face B)[] folds;

            internal Band(Station a,Station b)
            {
                rear=a.F; nose=b.F;
                var solid=new List<Face>();
                var corners=new List<(Face,Face)>();
                for(int i=0;i<a.Ring.Length;i++)
                {
                    int j=(i+1)%a.Ring.Length;
                    var p=new Face(a.Ring[i],a.Ring[j],b.Ring[j]);
                    if((i&1)!=0) { solid.Add(p); continue; } // planar side, floor or roof
                    var q=new Face(a.Ring[i],b.Ring[j],b.Ring[i]);
                    if(p.Inside(b.Ring[i])<0) corners.Add((p,q));
                    else { solid.Add(p); solid.Add(q); }
                }
                walls=solid.ToArray();
                folds=corners.ToArray();
            }

            internal bool Enter((double R,double F,double U) a,(double R,double F,double U) b,
                double last,out double first)
            {
                first=0;
                if(!Axis(a.F,b.F,rear,nose,ref first,ref last)) return false;
                foreach(ref readonly var wall in walls.AsSpan())
                    if(!wall.Clip(a,b,ref first,ref last)) return false;
                for(int i=0;i<folds.Length;i++)
                {
                    ref readonly var fold=ref folds[i];
                    double x=first,y=first,end=last;
                    bool left=fold.A.Clip(a,b,ref x,ref end);
                    if(left && x==first) continue;
                    end=last;
                    bool right=fold.B.Clip(a,b,ref y,ref end);
                    if(right && y==first) continue;
                    if(!left && !right) return false;
                    // Enter the first permitted half-space. That face stays
                    // inside for the rest of the ray. Recheck earlier folds,
                    // with at most one advance per fold.
                    first=left && right ? Math.Min(x,y) : left ? x : y;
                    i=-1;
                }
                return true;
            }
        }

        private static readonly Band[] Shell=CompileShell();
        private static Band[] CompileShell()
        {
            var bands=new Band[PatrolShellCU.Length-1];
            for(int i=0;i<bands.Length;i++) bands[i]=new Band(PatrolShellCU[i],PatrolShellCU[i+1]);
            return bands;
        }

        private readonly double nativeR,nativeF,nativeU;
        internal bool HasShell => nativeR!=0;
        internal bool EnterShell((double R,double F,double U) a,(double R,double F,double U) b,
            double last,out double first)
        {
            a=(a.R*nativeR,a.F*nativeF,a.U*nativeU);
            b=(b.R*nativeR,b.F*nativeF,b.U*nativeU);
            first=last;
            bool hit=false;
            foreach(var band in Shell)
                if(band.Enter(a,b,first,out double at)) { first=at; hit=true; }
            return hit;
        }

        private static readonly Plate[] DockCU =
        {
            new Plate(-11830,-8300,792,-11190,-1970,850),
            new Plate(-11780,-8300,815,-11140,-1970,1040),
            new Plate(-11600,-8300,1000,-11140,-1970,1850),
            new Plate(10820,-8200,1500,11360,-1775,2000),
            new Plate(6000,270,5,7920,20640,690),
            new Plate(-7920,270,5,-6000,20640,690)
        };
        private static readonly Plate[] DockFS =
        {
            new Plate(10015,1000,1520,10050,1220,1820),
            new Plate(-10050,1000,1520,-10015,1220,1820),
            new Plate(-9850,900,1450,-8450,1320,1890),
            new Plate(8450,900,1450,9850,1320,1890),
            new Plate(6000,270,190,7920,20470,690),
            new Plate(-7920,270,190,-6000,20470,690)
        };
        private static readonly Plate[] DockRacks =
        {
            new Plate(-7030,-4505,1160,-6410,-3495,1910),
            new Plate(-6310,-4505,1160,-5690,-3495,1910),
            new Plate(-5590,-4505,1160,-4970,-3495,1910),
            new Plate(4970,-4505,1160,5590,-3495,1910),
            new Plate(5690,-4505,1160,6310,-3495,1910),
            new Plate(6410,-4505,1160,7030,-3495,1910)
        };

        // Separate deployed parts, in each native mesh's own millimetres.
        // SweepShinFS has two rails and two bearings. Never fill the truss.
        // WardWingCU folds across native R: clip U - slope*R in each strip.
        // The last column is rise in mm per metre. test_flight_plates checks
        // these inner volumes against a single closed receiver at every LOD.
        private static readonly Plate[] SweepShinFS =
        {
            new Plate(-61,1,-67,61,612,-29),
            new Plate(-61,1,29,61,612,67),
            new Plate(-85,-47,-49,85,47,49),
            new Plate(-76,576,-37,76,650,37)
        };
        private static readonly Plate[] WardWingCU =
        {
            new Plate(4,-1350,24,324,1350,98,600),
            new Plate(312,-1350,174,676,1350,226,170),
            new Plate(669,-1350,570,977,1350,602,-420),
            new Plate(968,-1350,922,1162,1350,935,-780),
            new Plate(1153,-1350,1136,1288,1350,1141,-960)
        };

        // Invert the deployed RidgeRoles.Support pose once per scale. Work
        // in the starboard half-frame and restore the native handedness on
        // port. Placement and bearing do not follow the moving weapon deck.
        internal sealed class BraceFit
        {
            internal readonly bool Shin;
            private readonly double anchor,depth,height,cos,sin,radial,axial;
            internal readonly int Radius,GroundRadius;
            internal readonly double Foot,Rim;
            private readonly double heel;
            internal ReadOnlySpan<Plate> Sections => Shin ? SweepShinFS : WardWingCU;

            internal BraceFit(in RidgeSize size)
            {
                const double stock=RidgeScaleData.PatrolStock*.001;
                double right=stock*size.Width/size.SourceWidth,forward=stock*size.Depth/size.SourceDepth;
                double up=stock*size.Height/size.SourceHeight;
                Shin=size.Faction==Side.FarShore;
                double reach;
                if(Shin)
                {
                    // Rotate native +F down from pin to ankle. Stretch only
                    // along that run. Heel, pin and cross section keep gauge.
                    double gauge=Math.Min(right,forward);
                    anchor=322*right; height=440*up;
                    Foot=665*right; heel=70*gauge; Rim=108*gauge;
                    double dr=Foot-anchor,du=heel-height;
                    double run=Math.Sqrt(dr*dr+du*du);
                    cos=dr/run; sin=du/run;
                    radial=1/gauge; axial=613/run;
                    reach=anchor;
                    // Inclining can project either joint horizontally. Only
                    // vertical travel is added at the shoe, so the projected
                    // pin/heel lengths also bound the overhanging bearings.
                    double hip=Math.Sqrt(anchor*anchor+height*height);
                    double ankle=Math.Sqrt(Foot*Foot+heel*heel);
                    double bound=0;
                    foreach(ref readonly var p in Sections)
                    {
                        double excess=Math.Max(0,Math.Max(-p.Rear,p.Nose-613))/613;
                        double x=Math.Max(Math.Abs(p.Left),Math.Abs(p.Right));
                        double y=Math.Max(Math.Abs(p.Low),Math.Abs(p.High));
                        bound=Math.Max(bound,Math.Max(hip,ankle)+excess*(hip+ankle)+gauge*Math.Sqrt(x*x+y*y));
                        double r=anchor+Math.Max(Math.Abs(p.Rear),Math.Abs(p.Nose))*cos/axial+
                            Math.Max(Math.Abs(p.Low),Math.Abs(p.High))*Math.Abs(sin)/radial;
                        double f=Math.Max(Math.Abs(p.Left),Math.Abs(p.Right))/radial;
                        reach=Math.Max(reach,Math.Sqrt(r*r+f*f));
                    }
                    GroundRadius=checked((int)Math.Ceiling(bound)+2);
                }
                else
                {
                    // WardWingCU sits 68 forward and 360 up from the screen
                    // pivot, after its 27 degree turn. It is not a flat wall.
                    double span=stock*(size.Width+320.0)/1176.19;
                    ref readonly var turn=ref RidgeHeading.At(270);
                    cos=turn.Cos; sin=turn.Sin;
                    anchor=380*span;
                    depth=433*forward-(anchor-300*right)*sin/cos;
                    anchor+=68*span*sin; depth+=68*span*cos;
                    height=(875+360)*up;
                    radial=1/(.254*span); axial=1/(.254*up);
                    // Project the anchor onto the wing's horizontal F/U
                    // axes. Extremes of each folded strip occur at corners.
                    double across=Math.Abs(depth*sin-anchor*cos),along=anchor*sin+depth*cos;
                    reach=0;
                    foreach(ref readonly var p in Sections)
                    {
                        double f=across+Math.Max(Math.Abs(p.Rear),Math.Abs(p.Nose))/radial;
                        double low=p.Low+Math.Min(p.Left*p.Slope,p.Right*p.Slope);
                        double high=p.High+Math.Max(p.Left*p.Slope,p.Right*p.Slope);
                        double u=Math.Max(Math.Abs(along+low/radial),Math.Abs(along+high/radial));
                        reach=Math.Max(reach,Math.Sqrt(f*f+u*u));
                    }
                }
                Radius=checked((int)Math.Ceiling(reach)+2);
            }

            // SweepShinFS local +F follows hip to ankle. Its local +U
            // is perpendicular to that line and the deck's forward axis.
            internal readonly struct Stroke
            {
                private readonly double r,f,u,inPlane,inRun,along;
                internal bool Active => inRun!=0;
                internal Stroke(double r,double f,double u)
                {
                    this.r=r; this.f=f; this.u=u;
                    double plane=r*r+u*u,run=plane+f*f;
                    inPlane=1/Math.Sqrt(plane); inRun=1/Math.Sqrt(run); along=613/run;
                }

                internal (double R,double F,double U) Native(double x,double y,double z,double radial)
                {
                    double dot=x*r+y*f+z*u;
                    return ((dot*f*inRun-y/inRun)*inPlane*radial,dot*along,(z*r-x*u)*inPlane*radial);
                }
            }

            internal Stroke Set(int side,in RidgePatrolPose grade)
            {
                var offset=grade.AnkleShift(side<0);
                return new Stroke(side*(Foot-anchor)+offset.R,offset.F,heel-height+offset.U);
            }

            internal (double R,double F,double U) Native(double r,double f,double u,int side,in Stroke stroke)
            {
                if(stroke.Active) return stroke.Native(r-side*anchor,f,u-height,radial);
                r=r*side-anchor; f-=depth; u-=height;
                if(Shin) return (-f*radial,(r*cos+u*sin)*axial,side*(u*cos-r*sin)*radial);
                return (-u*axial,side*(f*sin-r*cos)*radial,(r*sin+f*cos)*radial);
            }
        }

        private readonly Plate[] fitted;
        internal ReadOnlySpan<Plate> Sections => fitted;
        internal readonly int Radius,GroundRadius;
        private readonly int tread;
        internal readonly BraceFit? Braces;
        internal int Count => fitted.Length+2*(Braces?.Sections.Length??0);
        internal GuardBrace BraceAt(int ordinal)
        {
            if((uint)ordinal>=(uint)Count) throw new ArgumentOutOfRangeException(nameof(ordinal));
            if(ordinal<fitted.Length) return GuardBrace.None;
            return ordinal-fitted.Length<Braces!.Sections.Length ? GuardBrace.Port : GuardBrace.Starboard;
        }

        internal RidgeFlightPlate(in RidgeSize size,bool building=false,bool deployed=false)
        {
            bool fs=size.Faction==Side.FarShore;
            var material=size.Kind switch
            {
                Hull.Patrol when !building => fs ? PatrolFS : PatrolCU,
                Hull.Dock => building ? DockRacks : fs ? DockFS : DockCU,
                _ => throw new ArgumentException("Expected a Guard or a dock.",nameof(size))
            };
            int stock=size.Kind==Hull.Patrol ? RidgeScaleData.PatrolStock : 1000;
            fitted=new Plate[material.Length];
            double radius2=0,corner2=0;
            for(int i=0;i<material.Length;i++)
            {
                var p=fitted[i]=material[i].Fit(size,stock);
                double x=Math.Max(Math.Abs(p.Left),Math.Abs(p.Right));
                double y=Math.Max(Math.Abs(p.Rear),Math.Abs(p.Nose));
                radius2=Math.Max(radius2,x*x+y*y);
                // Incline may project a raised corner beyond its yaw radius.
                double z=Math.Max(Math.Abs(p.Low),Math.Abs(p.High));
                corner2=Math.Max(corner2,x*x+y*y+z*z);
            }
            if(size.Kind==Hull.Patrol && !fs)
            {
                nativeR=1000d*size.SourceWidth/(stock*(double)size.Width);
                nativeF=1000d*size.SourceDepth/(stock*(double)size.Depth);
                nativeU=1000d*size.SourceHeight/(stock*(double)size.Height);
                foreach(var station in PatrolShellCU)
                    foreach(var p in station.Ring)
                    {
                        double r=p.R/nativeR,f=p.F/nativeF,u=p.U/nativeU;
                        corner2=Math.Max(corner2,r*r+f*f+u*u);
                    }
            }
            // Same rotation and integer broad-phase allowance as RidgeBody.
            Radius=checked((int)Math.Ceiling(Math.Sqrt(radius2))+2);
            if(deployed)
            {
                if(size.Kind!=Hull.Patrol) throw new ArgumentException("Only Guards have braces.",nameof(size));
                Braces=new BraceFit(size);
                Radius=Math.Max(Radius,Braces.Radius);
            }
            if(size.Kind==Hull.Patrol)
            {
                // WalkerFactory.PlantRadius and RidgeMotion.Grade round the
                // single-precision tread diagonal once to survey millimetres.
                float scale=stock/1000f;
                float track=(fs ? RidgePatrolTread.HeavyTrack : RidgePatrolTread.LightTrack)/1000f;
                float ankle=(fs ? RidgePatrolTread.HeavyAnkle : RidgePatrolTread.LightAnkle)/1000f;
                float x=scale*size.ScaleX*track,y=scale*size.ScaleZ*ankle;
                tread=Math.Max(1,checked((int)Math.Round(1000*(float)Math.Sqrt(x*x+y*y))));
                GroundRadius=Math.Max(checked((int)Math.Ceiling(Math.Sqrt(corner2))+2),
                    Math.Max(Radius,Braces?.GroundRadius??0));
            }
        }

        internal RidgePatrolPose Measure(RidgeMap map,int x,int y,int bearing)
        {
            var axis=RidgeHeading.At(bearing);
            double c=axis.SiteCos,s=axis.SiteSin;
            int centre=map.Grade(x,y);
            int e=map.Grade(x+tread,y),w=map.Grade(x-tread,y);
            int n=map.Grade(x,y-tread),b=map.Grade(x,y+tread);
            // As in RidgeMotion.Grade, an exposed water face is not
            // continuous tread. Never stretch the ankle down to sea level.
            if(centre==RidgeCoast.Water || e==RidgeCoast.Water || w==RidgeCoast.Water ||
                n==RidgeCoast.Water || b==RidgeCoast.Water)
                return default;
            double r=c*(w-e)+s*(n-b),f=s*(w-e)-c*(n-b),u=2*tread;
            double length=Math.Sqrt(r*r+f*f+u*u);
            r/=length; f/=length; u/=length;
            if(Braces is not { Shin:true } brace)
                return r==0 && f==0 ? default : new RidgePatrolPose(r,f,u,0,0);
            double rim=brace.Rim,foot=brace.Foot;
            double Contact(double across,double along)
            {
                double rise=r*across+f*along;
                double a=across-r*rise/(1+u),d=along-f*rise/(1+u);
                int z=map.Grade(x+(int)Math.Round(c*a+s*d),y+(int)Math.Round(s*a-c*d));
                return z==RidgeCoast.Water ? double.NegativeInfinity : z-centre+rise;
            }
            double Pad(double offset)
            {
                double z=Contact(offset,0);
                z=Math.Max(z,Math.Max(Contact(offset-rim,0),Contact(offset+rim,0)));
                z=Math.Max(z,Math.Max(Contact(offset,-rim),Contact(offset,rim)));
                return double.IsNegativeInfinity(z) ? 0 : z;
            }
            double left=Pad(-foot),right=Pad(foot);
            return r==0 && f==0 && left==0 && right==0 ? default : new RidgePatrolPose(r,f,u,left,right);
        }

        // Choose a real target for a point gun. Keep the local nearest point
        // one mm inside each face so rotating and rounding to world mm cannot
        // put it back in the empty slip. Part order breaks a remaining tie.
        internal RidgeShotLine Aim(in RidgeSite.Projection frame,int tx,int ty,int x,int y,out int up)
        {
            var local=frame.Unproject(tx,ty,x,y);
            RidgeShotLine best=default;
            up=0;
            for(int i=0;i<fitted.Length;i++)
            {
                ref readonly var p=ref fitted[i];
                double r=Inside(local.X,p.Left,p.Right);
                double f=Inside(-local.Y,p.Rear,p.Nose);
                var q=frame.Project(tx,ty,r,-f);
                var line=new RidgeShotLine(x,y,q.X,q.Y);
                if(i!=0 && !line.Closer(best)) continue;
                best=line;
                up=(int)Math.Round((p.Low+p.High)*.5);
            }
            return best;
        }

        private static double Inside(double value,double low,double high) =>
            high-low<=2 ? (low+high)*.5 : Math.Clamp(value,low+1,high-1);
    }

    public sealed partial class Duel
    {
        // Movement commits a chassis axis. Never aim its body at a hidden target.
        public static int FlightBearing(int faceX,int faceY) =>
            RidgeConvoy.Bearing(faceX==0 && faceY==0 ? 1 : faceX,faceY);

        // The ordered host borrows this cut only for ticks with travelling
        // rounds. Neither the motion columns nor the grid survive as authority.
        // In particular, do not borrow travel's roster order or combat's
        // point-target masks, visibility filters or parallel selection rows.
        private FlightContacts? flightContacts;

        private void BeginFlightContacts()
        {
            if(Phase!=RidgePhase.Travel || RidgePreparation.InRange ||
                !layout.WorldScale || !CurrentPassages.Relief || !FitsCandidateGrid(units.Count))
                throw new InvalidOperationException("Unsupported physical flight travel cut.");
            (flightContacts??=new FlightContacts()).Begin(this);
        }

        private void EndFlightContacts()
        {
            if(Phase!=RidgePhase.Travel || RidgePreparation.InRange || flightContacts==null)
                throw new InvalidOperationException("No physical flight travel cut.");
            flightContacts.End(this);
        }

        // Host-only, valid for one travel cut. The actual fitted table
        // distinguishes section zero from terrain, a miss or an ordinary
        // firing body. An ordinal has no meaning across different fits.
        private readonly struct FlightSection
        {
            internal readonly RidgeFlightPlate? Fit;
            internal readonly int Ordinal;
            internal FlightSection(RidgeFlightPlate fit,int ordinal)
            { Fit=fit; Ordinal=ordinal; }

            internal GuardBrace Brace => Fit?.BraceAt(Ordinal)??GuardBrace.None;

            internal void Validate(RidgeFlightPlate? expected)
            {
                if(Fit!=expected || Fit!=null && (uint)Ordinal>=(uint)Fit.Count)
                    throw new InvalidOperationException("Stale or invalid swept flight section.");
            }
        }

        // Damage may remove the function, never the occupied receiver.
        private bool BracesExposed(Unit u) => CombatRules.HasBraces() &&
            u.Kind==Hull.Patrol && u.Detail.Deployed;

        private void ValidateFlightSection(Unit victim,in FlightSection section) =>
            section.Validate(Scale.FlightPlate(sides[victim.Seat],victim.Kind,victim.BuildTicks!=0,BracesExposed(victim)));

        private bool FirstFlightContact(in Segment shot,int sourceId,out Hit hit,out int targetId,
            out FlightSection section,double duration=1)
        {
            RequireDuration(duration,nameof(duration));
            if(sourceId<=0) throw new ArgumentOutOfRangeException(nameof(sourceId));
            if(flightContacts==null || RidgePreparation.InRange || !flightContacts.Ready(this))
                throw new InvalidOperationException("Stale physical flight contact query.");
            return flightContacts.First(this,shot,sourceId,out hit,out targetId,out section,duration);
        }

        private struct FlightBody
        {
            internal int Id,X,Y,DX,DY,Z,TZ,Height,Heading,FaceX,FaceY;
            internal Hull Kind;
            internal Side Faction;
            internal bool Building,Braced;

            // CommitTravel accepts one hull axis per tick, including reverse
            // travel. There is no angular velocity or intervening turn pose.
            // Freeze that axis, not the displacement or the gun's target.
            internal readonly RidgeBody Shape(RidgeScaleSnapshot scale)
            {
                if(!RidgeBody.IsPoint(Kind))
                    return RidgeBody.From(Kind,X,Y,Heading,FaceX,FaceY,Faction,scale);

                // A point in instant-fire acquisition still occupies its
                // measured chassis when struck by a physical round.
                var size=scale.For(Faction,Kind);
                int heading=FlightBearing(FaceX,FaceY);
                return new RidgeBody(new RidgeSite(0,0,Kind,X,Y,size.HalfX,size.HalfY,heading,true,scale));
            }
        }

        private sealed class FlightContacts
        {
            private readonly PhaseColumn<FlightBody> bodies=new(ColumnUse.Spatial);
            internal readonly CandidateGrid Grid=new();
            // Travel owns this reusable ordering scratch until Combat
            // consumes it on the following revision. No checkpoint rows.
            internal FlightStep[] steps=Array.Empty<FlightStep>();
            private long revision=-1;
            private ulong membership;
            private bool collecting,ready;
            private SensorStamp stamp;
            // Only narrow-phase candidates pay for a survey. Reuse the pose
            // across projectiles in this cut, never across a changed surface.
            private Dictionary<int,RidgePatrolPose>? stances;

            internal void Begin(Duel game)
            {
                if(revision==game.Revision)
                    throw new InvalidOperationException("Repeated physical flight travel cut.");
                collecting=ready=false;
                stances?.Clear();
                revision=game.Revision;
                membership=game.units.MembershipVersion;
                var rows=bodies.Reserve(game,game.units.Count);
                for(int i=0;i<rows.Length;i++)
                {
                    var u=game.units[i];
                    rows[i]=new FlightBody{Id=u.Id,X=u.MapX,Y=u.MapY};
                }
                collecting=true;
            }

            internal void End(Duel game)
            {
                if(!collecting || revision!=game.Revision || membership!=game.units.MembershipVersion)
                    throw new InvalidOperationException("Flight roster changed during travel.");
                collecting=false;
                Grid.BuildFlights(game,bodies.Span.Slice(0,game.units.Count));
                stamp=new SensorStamp(game);
                ready=true;
            }

            // Phase changes advance Revision once. Reuse the owner, terrain,
            // tick, membership, position and vitality checks, not the eyes.
            internal bool Ready(Duel game) => ready &&
                (game.Phase==RidgePhase.Travel && game.Revision==revision ||
                 game.Phase==RidgePhase.Combat && game.Revision==revision+1) &&
                stamp.SameSensorRows(game,game.units.Hot.PositionVersion);

            internal bool First(Duel game,in Segment shot,int sourceId,out Hit hit,out int targetId,
                out FlightSection section,double duration)
            {
                if(Terrain(shot,game.CurrentPassages,out hit)==TerrainResult.Unsupported)
                    throw new ArgumentOutOfRangeException(nameof(shot),"Flight outside the authoritative survey.");
                hit=hit.FromSegment(duration);
                // Solid ground wins a simultaneous contact, then frozen
                // roster rank and part. Paired actor IDs need not be ordered.
                int bestRank=-1;
                section=default;
                targetId=hit.Found ? -1 : 0;
                if(hit.Found && hit.Time==0) return true;
                var rows=new CandidateRows(Grid.FlightRows(shot),game.units.Count);
                var poses=bodies.Span;
                for(int i=rows.Next();i>=0;i=rows.Next())
                {
                    ref readonly var pose=ref poses[i];
                    if(pose.Id==sourceId) continue;
                    var fit=game.Scale.FlightPlate(pose.Faction,pose.Kind,pose.Building,pose.Braced);
                    var body=pose.Shape(game.Scale);
                    var grade=default(RidgePatrolPose);
                    bool grounded=pose.Kind==Hull.Patrol && game.CombatRules==RidgeCombatRules.Grounded;
                    if(grounded)
                    {
                        stances??=new Dictionary<int,RidgePatrolPose>();
                        if(!stances.TryGetValue(i,out grade))
                            stances.Add(i,grade=fit!.Measure(game.CurrentPassages,pose.X,pose.Y,body.Core.Heading));
                    }
                    if(!Actor(shot,body,pose.DX,pose.DY,pose.Z,pose.TZ,pose.Height,out var at,
                        duration,fit,grade,grounded) || !at.Before(hit,i,bestRank)) continue;
                    section=fit==null ? default : new FlightSection(fit,at.Part);
                    hit=at;
                    targetId=pose.Id;
                    bestRank=i;
                }
                return hit.Found;
            }
        }

        private sealed partial class CandidateGrid
        {
            internal void BuildFlights(Duel game,Span<FlightBody> rows)
            {
                Reset(game,travel:true);
                var map=game.CurrentPassages;
                var scale=game.Scale;
                var entries=links.Span;
                var fine=new CellHeads.Writer(heads);
                for(int i=0;i<rows.Length;i++)
                {
                    ref var p=ref rows[i];
                    var u=game.units[i];
                    if(u.Id!=p.Id) throw new InvalidOperationException("Flight roster rank changed during travel.");
                    // Guests left the field roster on boarding. Ramp passengers
                    // are movement blockers only. All live ranks, allies and
                    // hidden actors included, block a round irrespective of aim.
                    if(u.Health<=0) continue;
                    int x=u.MapX,y=u.MapY;
                    p.Kind=u.Kind; p.Faction=game.sides[u.Seat];
                    p.Heading=u.Heading; p.FaceX=u.FaceX; p.FaceY=u.FaceY;
                    p.DX=x-p.X; p.DY=y-p.Y;
                    p.Height=scale.For(p.Faction,p.Kind).Height;
                    p.Building=p.Kind==Hull.Dock && u.BuildTicks!=0;
                    p.Braced=game.BracesExposed(u);
                    if(p.Kind==Hull.Dock || RidgeStats.Marine(p.Kind)) p.Z=p.TZ=RidgeCoast.Water;
                    else
                    {
                        p.Z=map.Grade(p.X,p.Y);
                        p.TZ=p.DX==0 && p.DY==0 ? p.Z : map.Grade(x,y);
                    }
                    // Same two rounds as RidgeBody.Bound for integer half
                    // extents and rotated endpoints. Include both tick ends.
                    int r=RidgeBody.IsPoint(p.Kind) ? scale.Sweep(p.Kind)+2 : RidgeBody.Bound(p.Kind,scale);
                    if(scale.FlightPlate(p.Faction,p.Kind,p.Building,p.Braced) is { } plate)
                    {
                        bool inclined=p.Kind==Hull.Patrol && game.CombatRules==RidgeCombatRules.Grounded;
                        r=Math.Max(r,inclined ? plate.GroundRadius : plate.Radius);
                    }
                    Mark(i,Column(Math.Min(x,p.X)-r),Row(Math.Min(y,p.Y)-r),
                        Column(Math.Max(x,p.X)+r),Row(Math.Max(y,p.Y)+r),ref entries,ref fine);
                }
                SealRanges();
            }

            internal ReadOnlySpan<uint> FlightRows(in Segment shot)
            {
                var rows=Selection();
                Query(rows,Math.Min(shot.X,shot.TX),Math.Min(shot.Y,shot.TY),
                    Math.Max(shot.X,shot.TX),Math.Max(shot.Y,shot.TY));
                return rows;
            }
        }
    }
}
