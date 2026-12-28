#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Crossing
{
    // Only roots represented in the current viewer selection. No walk of
    // standing or removed trees behind shroud and no raster visibility claim.
    internal struct PlantTreeCounts
    {
        internal long Rows,Pairs,Deadwood,Split,Selected,Direct,Reflected,Both,ShadowOnly,Rejected;
        internal long DirectEligible,ReflectedEligible,DirectShadowOnly,ReflectedShadowOnly;

        internal void Check()
        {
            if (Selected!=Rows+Pairs-Deadwood-Split ||
                Selected!=Direct+Reflected-Both+ShadowOnly+Rejected ||
                Direct+DirectShadowOnly>DirectEligible || Reflected+ReflectedShadowOnly>ReflectedEligible)
                throw new InvalidOperationException("Physical tree selection does not reconcile.");
        }

        internal string Report()
        {
            Check();
            return $"treeScope=selectedInstancedRoots treeRows={Rows} twoRootRows={Pairs} splitTrees={Split} " +
                $"deadwoodComponents={Deadwood} treesSelected={Selected} directTreeCandidates={Direct} reflectedTreeCandidates={Reflected} " +
                $"sharedTreeCandidates={Both} uniqueTreeCandidates={Direct+Reflected-Both} " +
                $"directTreeShadowOnly={DirectShadowOnly} reflectedTreeShadowOnly={ReflectedShadowOnly} " +
                $"directTreeRejected={DirectEligible-Direct-DirectShadowOnly} " +
                $"reflectedTreeRejected={ReflectedEligible-Reflected-ReflectedShadowOnly} " +
                $"directTreeLayerExcluded={Selected-DirectEligible} reflectedTreeLayerExcluded={Selected-ReflectedEligible} " +
                $"treesShadowOnly={ShadowOnly} treesRejectedAfterSelection={Rejected} " +
                "visiblePhysicalTrees=unknown visiblePixels=unknown";
        }
    }

    internal sealed partial class RidgePlanting
    {
        private sealed partial class Level
        {
            // A two-root patch has one draw envelope but two original AABBs.
            internal Bounds RootEnvelope(int local) => boxes[local];
        }

        private sealed class TreeInventory
        {
            // Use the exact shared planting origin and species for split parts.
            // Batches may separate rock wood and leafy wood by material even
            // though their leaves share one stand. Never assume matching local
            // indices or join nearby stems by a tolerance. Single-mesh trees
            // keep their own append-only slot. The owner scopes both identities.
            private const byte Wood=16,Leaf=32,Whole=64,Fallen=128;
            private readonly Dictionary<(int species,Vector3 origin),byte> roots=new();
            internal void Begin() => roots.Clear();

            internal static (int species,byte part) Role(string name) => name switch
            {
                "QuayTierWood" => (1,Wood), "QuayTierLeaf" => (1,Leaf),
                "QuayParasolWood" => (2,Wood), "QuayParasolLeaf" => (2,Leaf),
                "QuayUprightWood" => (3,Wood), "QuayUprightLeaf" => (3,Leaf),
                "Fir" or "FirSlim" or "FirWide" or "Larch" or "LarchSlim" or "LarchWide" => (0,Whole),
                _ => default
            };

            internal static (int species,byte part) Source(RidgePlanting field,Stand stand)
            {
                foreach (var entry in field.stands)
                    if (ReferenceEquals(entry.Value,stand)) return Role(entry.Key.key);
                throw new InvalidOperationException("Plant batch has no source stand.");
            }

            internal void Include(int species,Stand source,int local,byte part,int colour,int shadow) =>
                Include(species,checked(source.First+local),source.Matrices[local],part,colour,shadow);

            private void Include(int species,int index,in Matrix4x4 pose,byte part,int colour,int shadow)
            {
                // FallenFork and Windthrow reuse standing kits. Their stem rises
                // at most .34 per horizontal metre. Use the planting test's
                // windfall distinction on each original stem, even for a pair.
                if (Mathf.Abs(pose.m11)<.4f*pose.GetColumn(1).magnitude) part=Fallen;
                int id=part is Whole or Fallen ? ~index : species;
                Merge((id,pose.GetColumn(3)),part,colour,shadow);
            }

            private void Merge((int,Vector3) slot,byte part,int colour,int shadow)
            {
                roots.TryGetValue(slot,out byte prior);
                if ((prior&part)!=0 || (prior!=0 && ((prior|part)&(Whole|Fallen))!=0))
                    throw new InvalidOperationException("A physical tree component was selected twice.");
                roots[slot]=(byte)(prior|part|colour|(shadow<<2));
            }

            internal void Finish(ref PlantTreeCounts totals,int available)
            {
                foreach (byte mask in roots.Values)
                {
                    if ((mask&Fallen)!=0) { totals.Deadwood++; continue; }
                    if ((available&1)!=0) totals.DirectEligible++;
                    if ((available&2)!=0) totals.ReflectedEligible++;
                    int colour=mask&3, shadow=(mask>>2)&3&~colour;
                    totals.Selected++;
                    if ((mask&(Wood|Leaf))==(Wood|Leaf)) totals.Split++;
                    if ((colour&1)!=0) totals.Direct++;
                    if ((colour&2)!=0) totals.Reflected++;
                    if (colour==3) totals.Both++;
                    if ((shadow&1)!=0) totals.DirectShadowOnly++;
                    if ((shadow&2)!=0) totals.ReflectedShadowOnly++;
                    if (colour!=0) continue;
                    if (shadow!=0) totals.ShadowOnly++;
                    else totals.Rejected++;
                }
            }

            internal static void Check()
            {
                var sample=new TreeInventory();
                var totals=new PlantTreeCounts { Rows=5,Pairs=1 };
                var root=(1,new Vector3(12,3,-7));
                sample.Merge(root,Wood,1,2);
                sample.Merge(root,Leaf,2,0);
                sample.Merge((-1,Vector3.zero),Whole,1,0);
                sample.Merge((-2,Vector3.right),Whole,1,0);
                sample.Merge((1,root.Item2+.001f*Vector3.right),Leaf,0,1);
                sample.Merge((2,root.Item2),Wood,0,0);
                bool refused=false;
                try { sample.Merge(root,Leaf,1,0); }
                catch (InvalidOperationException) { refused=true; }
                sample.Finish(ref totals,3);
                totals.Check();
                if (!refused || totals.Selected!=5 || totals.Direct!=3 || totals.Reflected!=1 ||
                    totals.Both!=1 || totals.Split!=1 || totals.ShadowOnly!=1 || totals.Rejected!=1 ||
                    totals.ReflectedShadowOnly!=0 || totals.DirectShadowOnly!=1 ||
                    Role("NurseryGreen").part!=0 || Role("StrandSedge").part!=0 ||
                    Role("Fir").part!=Whole || Role("QuayTierLeaf").species!=Role("QuayTierWood").species)
                    throw new InvalidOperationException("Tree accounting lost a split crown, pair or rejection.");
                sample.Begin();
                sample.Merge(root,Leaf,1,0);
                totals.Rows++;
                sample.Finish(ref totals,1);
                totals.Check();
                if (totals.Selected!=6 || totals.DirectEligible!=6 || totals.ReflectedEligible!=5)
                    throw new InvalidOperationException("Tree identity crossed owners or camera layers.");

                // A laid fork shares an origin with a standing bare trunk.
                // Two windfalls share a draw. A short, leaning fir still counts.
                sample.Begin();
                totals=new PlantTreeCounts { Rows=4,Pairs=1 };
                var fork=Role("QuayUprightWood");
                var fir=Role("Fir");
                var pose=Matrix4x4.identity;
                sample.Include(fork.species,0,pose,fork.part,1,0);
                pose.SetColumn(1,new Vector4(1,-.31f,0,0));
                sample.Include(fork.species,1,pose,fork.part,2,1);
                pose.SetColumn(1,new Vector4(0,.34f,1,0));
                sample.Include(fir.species,2,pose,fir.part,3,0);
                pose.m03=1;
                sample.Include(fir.species,3,pose,fir.part,0,3);
                pose.SetColumn(1,new Vector4(.03f,.1f,0,0));
                sample.Include(fir.species,4,pose,fir.part,0,2);
                sample.Finish(ref totals,3);
                totals.Check();
                if (totals.Deadwood!=3 || totals.Selected!=2 || totals.DirectEligible!=2 ||
                    totals.ReflectedEligible!=2 || totals.Direct!=1 || totals.Reflected!=0 ||
                    totals.ShadowOnly!=1 || totals.ReflectedShadowOnly!=1 || totals.DirectShadowOnly!=0)
                    throw new InvalidOperationException("Deadwood and standing stems were conflated.");
            }
        }
    }
}
