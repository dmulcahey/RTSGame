#nullable enable
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;
using Mode = Crossing.ValleyComposite.Mode;
using Stage = Crossing.RidgeWorkload.Stage;

namespace Crossing.Editor
{
    public sealed class ValleyResidencyTests
    {
        private static void Check(bool pass,string issue)
        {
            if (!pass) throw new InvalidOperationException(issue);
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void ImportedChainsAndDeferredBakes()
        {
            // Inventory actual imports separately from generated public maps.
            // World gradients, explicit sky levels and indirect foliage need
            // independent coverage before relying on camera UV estimates.
            const string folder="Assets/Valley/Resources/Valley";
            int planar=0,cubes=0,enrolled=0;
            foreach (string guid in AssetDatabase.FindAssets("t:Texture",new[]{folder}))
            {
                string path=AssetDatabase.GUIDToAssetPath(guid);
                if (!(AssetImporter.GetAtPath(path) is TextureImporter importer)) continue;
                var texture=AssetDatabase.LoadAssetAtPath<Texture>(path);
                Check(importer.mipmapEnabled && !importer.isReadable && texture.mipmapCount>1,
                    "Scene scan lost its mip chain or retained a CPU copy "+path);
                if (texture is Texture2D scan)
                {
                    planar++;
                    var mips=new ValleyResidency.Mips(scan);
                    Check(mips.Enrolled==importer.streamingMipmaps,"Mipmap import differs from asset "+path);
                    if (mips.Enrolled) enrolled++;
                    if (!mips.Enabled || !mips.Enrolled)
                        Check(!mips.Exact(0) && mips.Loaded<0,"Disabled streaming reported a loaded level.");
                }
                else if (texture is Cubemap) cubes++;
                else throw new InvalidOperationException("Unclassified Valley texture "+path);
            }
            Check(planar>0 && cubes>0,"Missing scene texture inventory.");
            Debug.Log($"Ridge texture imports 2d={planar} cubes={cubes} enrolled2d={enrolled} " +
                $"quality={QualitySettings.streamingMipmapsActive} globalLimit={QualitySettings.globalTextureMipmapLimit}");

            var residency=new ValleyResidency();
            foreach (var wanted in new[]{Mode.Reference,Mode.Mip1})
            {
                Check(residency.Select(wanted,true,false)==Mode.Detail && residency.Deferred,
                    "A new survey allocated a distant pair under pressure.");
                Check(residency.Select(wanted,true,true)==wanted && !residency.Deferred,
                    "A stable survey did not recover its requested quality.");
                residency.Select(wanted,true,false);
                residency.Select(wanted,false,false);
                Check(!residency.Deferred,"A legacy map inherited a deferred distant pair.");
            }
            Check(residency.Select(Mode.Detail,true,false)==Mode.Detail && !residency.Deferred,
                "Recovery would override the reference control.");
        }

        private static byte[][] Read(Texture2D texture)
        {
            var chain=new byte[texture.mipmapCount][];
            for (int mip=0;mip<chain.Length;mip++)
            {
                var request=AsyncGPUReadback.Request(texture,mip);
                request.WaitForCompletion();
                Check(!request.hasError && request.width==Math.Max(1,texture.width>>mip) &&
                    request.height==Math.Max(1,texture.height>>mip),"Missing GPU mip "+mip);
                chain[mip]=request.GetData<byte>().ToArray();
            }
            return chain;
        }

        private static void Same(byte[][] expected,Texture2D texture)
        {
            var read=Read(texture);
            Check(read.Length==expected.Length,"Recovery changed the number of GPU levels.");
            for (int i=0;i<expected.Length;i++)
                Check(read[i].AsSpan().SequenceEqual(expected[i]),"Changed GPU survey mip "+i);
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
        [NUnit.Framework.Explicit("Requires offscreen Metal texture readback.")]
#endif
        public void RetiredSurveyRecoversEveryLevel()
        {
            Check(SystemInfo.supportsAsyncGPUReadback && SystemInfo.graphicsDeviceType==GraphicsDeviceType.Metal,
                "Offscreen Metal readback required.");
            var wild=RidgeMap.Generate(68231,true).WithFrontier(true,true).WithCoast().WithBights()
                .AtScale().WithSites(Array.Empty<RidgeSite>());
            // An unpaved subregion crossing both banks, including odd mip heights.
            const int width=256,height=82;
            var roads=new byte[width*height];
            Array.Fill(roads,byte.MaxValue);
            var stone=new Material(Resources.Load<Shader>("Valley/ValleySurface"));
            var owned=new List<Object>();
            var canopy=Resources.Load<Texture2D>("Valley/Canopy");
            Texture2D? parcels=null,soil=null;
            void Bind(RidgeMap map)
            {
                ValleyTerrain.BindParcels(map,roads,width,height,height/2,stone,ref parcels,ref soil,owned);
                if (map.Wilds) stone.SetTexture("_Canopy",canopy);
                stone.SetFloat("_CanopyMix",map.Wilds ? 1 : 0);
            }
            bool Trim(Stage stage,RidgeMap map,bool trim=true) =>
                ValleyResidency.Retire(stage,trim,map,stone,ref parcels,ref soil,owned);
            try
            {
                Bind(wild);
                var fields=Read(parcels!);
                var roots=Read(soil!);
                Check(Array.Exists(fields[0],v=>v!=0) && Array.Exists(roots[0],v=>v!=0),
                    "Empty survey cannot prove recovery.");
                parcels!.Apply(false,true);
                soil!.Apply(false,true);
                Check(!Trim(Stage.Uploads,wild) && !parcels.isReadable && !soil.isReadable,
                    "Retired a live survey or retained its CPU copy.");
                Same(fields,parcels);
                Same(roots,soil);

                var inactive=RidgeMap.Reference;
                Bind(inactive);
                Check(!Trim(Stage.Distant,inactive) && !Trim(Stage.Uploads,inactive,false),
                    "Inactive pair released early or between trim intervals.");
                owned.Remove(soil!);
                bool rejected=false;
                try { Trim(Stage.Inactive,inactive); }
                catch (InvalidOperationException) { rejected=true; }
                finally { owned.Add(soil!); }
                Check(rejected && owned.Contains(parcels!) && stone.GetTexture("_Parcels")==parcels &&
                    stone.GetTexture("_Habitat")==soil,"Partial retirement of a foreign survey.");
                Check(Trim(Stage.Inactive,inactive) && !Trim(Stage.Uploads,inactive) && parcels==null &&
                    soil==null && owned.Count==0 && stone.GetTexture("_Parcels")==null &&
                    stone.GetTexture("_Habitat")==null && stone.GetTexture("_Canopy")==null && canopy,
                    "Stale binding, duplicate release or destroyed shared scan.");
                Bind(wild);
                Check(owned.Count==2 && stone.GetTexture("_Canopy")==canopy &&
                    stone.GetTexture("_Parcels")==parcels && stone.GetTexture("_Habitat")==soil,
                    "Survey pair was not rebound on demand.");
                Same(fields,parcels!);
                Same(roots,soil!);
                Debug.Log($"Ridge texture recovery exact fields={fields.Length} soil={roots.Length} GPU mip levels");
            }
            finally
            {
                Object.DestroyImmediate(stone);
                foreach (var asset in owned) Object.DestroyImmediate(asset);
            }
        }

        public static void Run()
        {
            var tests=new ValleyResidencyTests();
            tests.ImportedChainsAndDeferredBakes();
            tests.RetiredSurveyRecoversEveryLevel();
        }
    }
}
