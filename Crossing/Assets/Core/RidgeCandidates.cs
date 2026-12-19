#nullable enable
using System;

namespace Crossing
{
    public sealed partial class Duel
    {
        // This is physical broad-phase scratch for a single pass. No actor,
        // target, visibility, damage or selection survives in the buckets.
        private CandidateGrid? candidates;
        internal void UseCandidateScans(bool blockers, bool shooters)
        {
            candidates = new CandidateGrid { Blockers = !blockers, Shooters = !shooters };
        }

        private sealed partial class CandidateGrid
        {
            internal bool Blockers = true, Shooters = true;
            internal readonly int Pitch;
            private uint[] fixedCells = Array.Empty<uint>(), moving = Array.Empty<uint>();
            private int width, height, left, top, words;
            private long revision = -1;
            private RidgePhase pass;

            internal CandidateGrid(int pitch=16000) { Pitch=pitch; }
            internal int Words => words;
            internal bool Ready(Duel game,RidgePhase phase) =>
                pass==phase && game.Phase==phase && revision==game.Revision;

            // Wall includes the large-chassis turning radius. Include a
            // resized Lead's actual sweep too, plus rounded endpoint slack.
            private static int Pad(RidgeScaleSnapshot scale,Hull kind) =>
                RidgeStats.Marine(kind) ? scale.Marine.Separation/2+1 :
                    Math.Max(scale.Wall(kind),scale.Sweep(kind))+1;

            private int Column(double x) => Math.Clamp((int)((x-left)/Pitch),0,width-1);
            private int Row(double y) => Math.Clamp((int)((y-top)/Pitch),0,height-1);

            internal void Build(Duel game,RidgePhase phase)
            {
                revision = -1;
                var map = game.layout;
                left = RidgeLayout.OriginX-map.Margin;
                top = map.Top;
                width = 2*map.Margin/Pitch+1;
                height = (map.Bottom-top)/Pitch+1;
                words = (game.units.Count+31)/32;
                int length = width*height*words;
                static void Prepare(ref uint[] cells,int length)
                {
                    if (cells.Length < length) cells = new uint[length];
                    else Array.Clear(cells,0,length);
                }
                Prepare(ref moving,length);
                bool travel = phase == RidgePhase.Travel;
                if (!travel) Prepare(ref fixedCells,length);
                for (int i=0; i<game.units.Count; ++i)
                {
                    var actor = game.units[i];
                    if (travel && actor.Speed<=0) continue;
                    int r = travel ? Pad(game.Scale,actor.Kind) : RidgeBody.Bound(actor.Kind,game.Scale)+1;
                    Mark(actor.Speed>0 ? moving : fixedCells,i,actor.X-r,actor.Y-r,actor.X+r,actor.Y+r);
                }
                pass = phase;
                revision = game.Revision;
            }

            private void Mark(uint[] cells,int index,double x0,double y0,double x1,double y1)
            {
                int a=Column(x0), b=Column(x1), last=Row(y1);
                uint bit=1u<<(index&31);
                for (int y=Row(y0);y<=last;++y)
                {
                    int p=(width*y+a)*words+(index>>5);
                    for (int x=a;x<=b;++x,p+=words) cells[p] |= bit;
                }
            }

            // Later movers test the entire relative segment. Keep the old
            // cells through the pass and add the swept rectangle immediately.
            internal void Moved(Duel game,int index,Unit u,double x,double y)
            {
                int r=Pad(game.Scale,u.Kind);
                Mark(moving,index,Math.Min(x,u.X)-r,Math.Min(y,u.Y)-r,
                    Math.Max(x,u.X)+r,Math.Max(y,u.Y)+r);
            }

            internal void Obstructions(Span<uint> rows,Duel game,Unit u,double x,double y,bool sweep)
            {
                int r=Pad(game.Scale,u.Kind);
                Query(rows,sweep ? Math.Min(x,u.X)-r : x-r,sweep ? Math.Min(y,u.Y)-r : y-r,
                    sweep ? Math.Max(x,u.X)+r : x+r,sweep ? Math.Max(y,u.Y)+r : y+r,false);
            }

            internal void Targets(Span<uint> rows,int x,int y,int search) =>
                Query(rows,(double)x-search,(double)y-search,(double)x+search,(double)y+search,true);

            private void Query(Span<uint> rows,double x0,double y0,double x1,double y1,bool all)
            {
                rows.Clear();
                int a=Column(x0), b=Column(x1), last=Row(y1);
                for (int y=Row(y0);y<=last;++y)
                    for (int x=a;x<=b;++x)
                    {
                        int p=(width*y+x)*words;
                        for (int i=0;i<words;++i)
                            rows[i] |= all ? moving[p+i]|fixedCells[p+i] : moving[p+i];
                    }
            }
        }

        // One bit per roster position. Overlapping cells collapse to one
        // candidate. The next low bit always selects the earliest actor.
        private ref struct CandidateRows
        {
            private readonly ReadOnlySpan<uint> rows;
            private readonly int count;
            private int offset;
            private uint bits;
            internal CandidateRows(ReadOnlySpan<uint> rows,int count)
            {
                this.rows=rows; this.count=count; bits=0; offset=-1;
            }
            internal int Next() => rows.IsEmpty ? (++offset<count ? offset : -1) : Selected();

            private int Selected()
            {
                while (bits==0)
                {
                    if (++offset>=rows.Length) return -1;
                    bits=rows[offset];
                }
                uint value=bits;
                bits&=bits-1;
                int n=offset<<5;
                if ((value&65535)==0) { n+=16; value>>=16; }
                if ((value&255)==0) { n+=8; value>>=8; }
                if ((value&15)==0) { n+=4; value>>=4; }
                if ((value&3)==0) { n+=2; value>>=2; }
                return (value&1)==0 ? n+1 : n;
            }
        }

        private void PrepareCandidates(RidgePhase phase,int moving=0)
        {
            // The ordered scan wins for short lists, particularly for
            // aiming. Avoid filling even an eligible grid for idle fields.
            const int minMoves=64, minTargets=128, minActive=12;
            bool travel=phase==RidgePhase.Travel;
            if (!layout.WorldScale || units.Count < (travel ? minMoves : minTargets) ||
                units.Count > RidgeCapacity.Contacts) return;
            if (travel)
            {
                if (moving<minActive || candidates?.Blockers==false) return;
            }
            else
            {
                if (candidates?.Shooters==false) return;
                int guns=0;
                foreach (var actor in units)
                    if (actor.Damage>0 && actor.BuildTicks==0 && ++guns>=minActive) break;
                if (guns<minActive) return;
            }
            (candidates ??= new CandidateGrid()).Build(this,phase);
        }
    }
}
