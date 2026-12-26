#nullable enable
using System;
using static Crossing.RidgeFlightSweep;

namespace Crossing
{
    public sealed partial class Duel
    {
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

        private bool FirstFlightContact(in Segment shot,int sourceId,out Hit hit,out int targetId,double duration=1)
        {
            RequireDuration(duration,nameof(duration));
            if(sourceId<=0) throw new ArgumentOutOfRangeException(nameof(sourceId));
            if(flightContacts==null || RidgePreparation.InRange || !flightContacts.Ready(this))
                throw new InvalidOperationException("Stale physical flight contact query.");
            return flightContacts.First(this,shot,sourceId,out hit,out targetId,duration);
        }

        private struct FlightBody
        {
            internal int Id,X,Y,DX,DY,Z,TZ,Height,Heading,FaceX,FaceY;
            internal Hull Kind;
            internal Side Faction;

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
                int heading=RidgeConvoy.Bearing(FaceX==0 && FaceY==0 ? 1 : FaceX,FaceY);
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

            internal bool First(Duel game,in Segment shot,int sourceId,out Hit hit,out int targetId,double duration)
            {
                if(Terrain(shot,game.CurrentPassages,out hit)==TerrainResult.Unsupported)
                    throw new ArgumentOutOfRangeException(nameof(shot),"Flight outside the authoritative survey.");
                hit=hit.FromSegment(duration);
                // Solid ground wins a simultaneous contact, then frozen
                // roster rank and part. Paired actor IDs need not be ordered.
                int bestRank=-1;
                targetId=hit.Found ? -1 : 0;
                if(hit.Found && hit.Time==0) return true;
                var rows=new CandidateRows(Grid.FlightRows(shot),game.units.Count);
                var poses=bodies.Span;
                for(int i=rows.Next();i>=0;i=rows.Next())
                {
                    ref readonly var pose=ref poses[i];
                    if(pose.Id==sourceId) continue;
                    if(!Actor(shot,pose.Shape(game.Scale),pose.DX,pose.DY,pose.Z,pose.TZ,pose.Height,out var at,duration) ||
                        !at.Before(hit,i,bestRank)) continue;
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
                    if(RidgeStats.Marine(p.Kind)) p.Z=p.TZ=RidgeCoast.Water;
                    else
                    {
                        p.Z=map.Grade(p.X,p.Y);
                        p.TZ=p.DX==0 && p.DY==0 ? p.Z : map.Grade(x,y);
                    }
                    // Same two rounds as RidgeBody.Bound for integer half
                    // extents and rotated endpoints. Include both tick ends.
                    int r=RidgeBody.IsPoint(p.Kind) ? scale.Sweep(p.Kind)+2 : RidgeBody.Bound(p.Kind,scale);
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
