#nullable enable
using System;
using System.Buffers;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class RidgeMap
    {
        // A search borrows one bank's distances. Finish and release that
        // field before considering the other bank or yielding any opening.
        // Only ranked coordinates and millimetre costs leave this method.
        private List<(int Cost,int X,int Y)> CostedApproaches(int bank,int dy)
        {
            int sign=BankSign(bank);
            int columns=(Margin-ApproachOffset)/AccessPitch+1,rows=(Bottom-Top)/AccessPitch+1;
            double[]? cost=null;
            var choices=new List<(int Cost,int X,int Y)>();
            try
            {
                foreach(var p in MainlandSites(bank))
                {
                    int distance=ApproachCost(p.X,p.Y);
                    if(distance!=int.MaxValue) choices.Add((distance,p.X,p.Y-dy));
                }
                return choices;
            }
            finally
            {
                if(cost!=null) ArrayPool<double>.Shared.Return(cost);
            }

            int ApproachCost(int x,int y)
            {
                int depth=(x-OriginX)*sign-ApproachOffset;
                if(depth<0 || !Contains(x,y,Clearance)) return int.MaxValue;
                cost??=BuildApproachCosts(bank,sign,columns,rows);
                int col=depth/AccessPitch,row=(y-Top)/AccessPitch;
                // All cells entered the field by a real incoming sweep.
                // On-grid proposals need only read the settled distance.
                if(depth%AccessPitch==0 && (y-Top)%AccessPitch==0)
                {
                    if(!access.Member(bank,col,row)) return int.MaxValue;
                    double exact=cost[row*columns+col];
                    return exact<int.MaxValue ? (int)Math.Round(exact) : int.MaxValue;
                }
                double best=int.MaxValue;
                for(int j=row;j<=row+1;j++)
                for(int i=col;i<=col+1;i++)
                {
                    if(!access.Member(bank,i,j) || cost[j*columns+i]>=best) continue;
                    int tx=OriginX+sign*(ApproachOffset+i*AccessPitch),ty=Top+j*AccessPitch;
                    double distance=cost[j*columns+i]+Length(x,y,tx,ty);
                    if(distance<best && access.Supports(x,y,tx,ty)) best=distance;
                }
                return (int)Math.Round(best);
            }
        }

        private static double Length(int x,int y,int tx,int ty)
        {
            long dx=tx-x,dy=ty-y;
            return Math.Sqrt(dx*dx+dy*dy);
        }

        private double[] BuildApproachCosts(int bank,int sign,int columns,int rows)
        {
            var starts=new List<(int Id,double Cost)>();
            int X(int col)=>OriginX+sign*(ApproachOffset+col*AccessPitch);
            int Y(int row)=>Top+row*AccessPitch;
            bool Step(int col,int row,int i,int j)=>access.Member(bank,i,j) &&
                access.Supports(X(col),Y(row),X(i),Y(j));

            void Seed(int x,int y,double distance)
            {
                int col=((x-OriginX)*sign-ApproachOffset)/AccessPitch,row=(y-Top)/AccessPitch;
                for(int j=row;j<=row+1;j++)
                for(int i=col;i<=col+1;i++)
                {
                    int tx=X(i),ty=Y(j);
                    if(access.Member(bank,i,j) && access.Supports(x,y,tx,ty))
                        starts.Add((j*columns+i,distance+Length(x,y,tx,ty)));
                }
            }

            Seed(OriginX+sign*Bank,MainY,Bank);
            Seed(OriginX+sign*Bank,BypassY,Bank);
            // Switchbacks are stored tip first. Accumulate each chain
            // from its abutment, including the run along the service link.
            int px=OriginX,py=0;
            double travelled=0;
            for(int i=causeways.Length-1;i>=0;i--)
            {
                var road=causeways[i];
                if(road.Bank!=bank) continue;
                if(road.X!=px || road.Y!=py)
                {
                    int across=Math.Abs(road.X-OriginX);
                    int along=Math.Min(Math.Abs(road.Y-MainY),Math.Abs(road.Y-BypassY));
                    travelled=along==0 ? across : ServiceLine+Math.Abs(across-ServiceLine)+along;
                }
                px=road.TX;py=road.TY;
                travelled+=Length(road.X,road.Y,px,py);
                Seed(px,py,travelled);
            }

            return Battlefield.ApproachField(columns,rows,starts,Step);
        }
    }

    public static partial class Battlefield
    {
        private struct ApproachNode : IFrontierEntry
        {
            public int Heap { get; set; }
            public int Position { get; set; }
        }

        internal static double[] ApproachField(int columns,int rows,List<(int Id,double Cost)> starts,
            Func<int,int,int,int,bool> step)
        {
            int count=checked(columns*rows);
            var nodes=ArrayPool<ApproachNode>.Shared.Rent(count);
            var cost=ArrayPool<double>.Shared.Rent(count);
            try
            {
                Array.Clear(nodes,0,count);
                cost.AsSpan(0,count).Fill(double.PositiveInfinity);
                var front=new Frontier<ApproachNode>(nodes.AsSpan(0,count),cost.AsSpan(0,count));
                foreach(var seed in starts)
                {
                    if(cost[seed.Id]<=seed.Cost) continue;
                    cost[seed.Id]=seed.Cost;
                    front.Decrease(seed.Id);
                }
                const int straight=RidgeMap.AccessPitch;
                double diagonal=Math.Sqrt(2)*straight;
                for(int k=front.Take();k>=0;k=front.Take())
                {
                    int col=k%columns,row=k/columns;
                    for(int j=Math.Max(0,row-1);j<=row+1 && j<rows;j++)
                    for(int i=Math.Max(0,col-1);i<=col+1 && i<columns;i++)
                    {
                        int id=j*columns+i;
                        double next=cost[k]+(i==col || j==row ? straight : diagonal);
                        if(cost[id]<=next || !step(col,row,i,j)) continue;
                        cost[id]=next;
                        front.Decrease(id);
                    }
                }
                return cost;
            }
            catch { ArrayPool<double>.Shared.Return(cost);throw; }
            finally { ArrayPool<ApproachNode>.Shared.Return(nodes); }
        }
    }
}
