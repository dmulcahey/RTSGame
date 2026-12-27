#nullable enable
using System;
using static Crossing.RidgeFlightSweep;

namespace Crossing
{
    // Rigid supports of the neutral patrol chassis, quay and construction
    // racks. The movement envelope and the open working slip do not stop fire.
    // Compile independently of camera, animation, visibility and native LOD.
    internal sealed class RidgeFlightPlate
    {
        internal readonly struct Plate
        {
            internal readonly double Left,Rear,Low,Right,Nose,High;
            internal Plate(double left,double rear,double low,double right,double nose,double high)
            { Left=left; Rear=rear; Low=low; Right=right; Nose=nose; High=high; }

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

        private readonly Plate[] fitted;
        internal ReadOnlySpan<Plate> Sections => fitted;
        internal readonly int Radius;

        internal RidgeFlightPlate(in RidgeSize size,bool building=false)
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
            double radius2=0;
            for(int i=0;i<material.Length;i++)
            {
                var p=fitted[i]=material[i].Fit(size,stock);
                double x=Math.Max(Math.Abs(p.Left),Math.Abs(p.Right));
                double y=Math.Max(Math.Abs(p.Rear),Math.Abs(p.Nose));
                radius2=Math.Max(radius2,x*x+y*y);
            }
            // Same rotation and integer broad-phase allowance as RidgeBody.
            Radius=checked((int)Math.Ceiling(Math.Sqrt(radius2))+2);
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

            internal void Validate(RidgeFlightPlate? expected)
            {
                if(Fit!=expected || Fit!=null && (uint)Ordinal>=(uint)Fit.Sections.Length)
                    throw new InvalidOperationException("Stale or invalid swept flight section.");
            }
        }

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
            internal bool Building;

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

            internal void Begin(Duel game)
            {
                if(revision==game.Revision)
                    throw new InvalidOperationException("Repeated physical flight travel cut.");
                collecting=ready=false;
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
                    var fit=game.Scale.FlightPlate(pose.Faction,pose.Kind,pose.Building);
                    if(!Actor(shot,pose.Shape(game.Scale),pose.DX,pose.DY,pose.Z,pose.TZ,pose.Height,out var at,
                        duration,fit) || !at.Before(hit,i,bestRank)) continue;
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
                    if(p.Kind==Hull.Dock || RidgeStats.Marine(p.Kind)) p.Z=p.TZ=RidgeCoast.Water;
                    else
                    {
                        p.Z=map.Grade(p.X,p.Y);
                        p.TZ=p.DX==0 && p.DY==0 ? p.Z : map.Grade(x,y);
                    }
                    // Same two rounds as RidgeBody.Bound for integer half
                    // extents and rotated endpoints. Include both tick ends.
                    int r=RidgeBody.IsPoint(p.Kind) ? scale.Sweep(p.Kind)+2 : RidgeBody.Bound(p.Kind,scale);
                    if(scale.FlightPlate(p.Faction,p.Kind,p.Building) is { } plate) r=Math.Max(r,plate.Radius);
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
