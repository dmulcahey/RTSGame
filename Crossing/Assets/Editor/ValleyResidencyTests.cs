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

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
        [NUnit.Framework.Explicit("Requires offscreen Metal texture readback.")]
#endif
        public void BankFloorFollowsSurvey()
        {
            // This public strip must reach past the last inland texel.
            // Exercise both widths, a non-coastal return and reconstruction.
            var stone=new Material(Resources.Load<Shader>("Valley/ValleySurface"));
            var owned=new List<Object>();
            Texture2D? strip=null;
            void Bind(RidgeMap map) => ValleyTerrain.BindBankFloor(map,stone,ref strip,owned);
            try
            {
                foreach(bool compact in new[]{false,true})
                {
                    var original=RidgeMap.Generate(compact ? 615 : 68231,compact).WithFrontier(!compact,true)
                        .WithWilds().WithCoast().WithRelief().AtScale().WithSites(Array.Empty<RidgeSite>());
                    var capes=original.WithCapes().WithSites(Array.Empty<RidgeSite>());
                    var map=compact ? capes.WithHeadlands().WithSites(Array.Empty<RidgeSite>()) : capes;
                    Bind(map);
                    var axes=stone.GetVector("_BankAxes");
                    Check(axes.y>0 && Mathf.Abs(axes.x-RidgeCoast.RockStrike*axes.y)<1e-6f &&
                        Mathf.Abs(axes.x*axes.x+axes.y*axes.y-1)<1e-6f &&
                        axes.z==axes.y && axes.w == -axes.x,"Ground grain left the surveyed strike.");
                    var area=stone.GetVector("_BankArea");
                    var coast=map.Coast!;
                    Check(strip!=null && stone.GetTexture("_BankFloor")==strip && owned.Count==1 &&
                        !strip.isReadable && strip.format==TextureFormat.RG16 &&
                        strip.width*2>=area.z-.001f && strip.height*2>=area.w-.001f &&
                        Mathf.Abs(area.x-(coast.Left-RidgeLayout.OriginX)*.001f)<.001f &&
                        Mathf.Abs(area.x+area.z-(coast.Right-RidgeLayout.OriginX)*.001f)<.001f &&
                        Mathf.Abs(area.y-(map.MainY-coast.ShelfTop)*.001f)<.001f,
                        "Missing or misregistered coastal strip.");
                    foreach (var cut in coast.Cuts)
                        if (cut.Region<RidgeMap.Banks)
                            Check(area.y+area.w+.001f>=(map.MainY-Math.Min(cut.Y,cut.EndY))*.001f,
                                "Coastal strip stops before mainland cut.");
                    int width=strip!.width, height=strip.height, middle=width/2;
                    float dx=area.z/width, dz=area.w/height;
                    Check(coast.Left-RidgeLayout.OriginX==RidgeLayout.OriginX-coast.Right &&
                        map.Dress(0)==map.Survey.Dress(0) && map.Dress(1)==map.Survey.Dress(1),
                        "Bank climate left its public survey.");
                    Check(ValleyTerrain.BankColumnX(middle-1,width,dx)<0 &&
                        ValleyTerrain.BankColumnX(middle,width,dx)==((width&1)==1 ? 0 : .5f*dx) &&
                        ValleyTerrain.BankColumnX(middle+1,width,dx)>0,"Bank column missed its meridian.");
                    var chain=Read(strip);
                    var data=chain[0];
                    Check(data.Length==2*strip!.width*strip.height,"Unexpected bank floor format.");
                    // Evaluate the planting field independently from survey
                    // millimetres and the bound Z interval. Compare every
                    // raw linear RG pair, including both outer rows and the
                    // centre, which belongs to the east bank.
                    float Moisture(int bank,float x,float z) => Mathf.Clamp01(
                        default(ValleyTerrain.Habitat).Growth(map.Dress(bank),x,z));
                    bool Matches(byte value,float wet) => Mathf.Abs(value/255f-wet)<.005f;
                    int woods=0, wrongBank=0;
                    for(int j=0;j<height;j++)
                    for(int i=0;i<width;i++)
                    {
                        double mm=coast.Left-RidgeLayout.OriginX+(i+.5)*(coast.Right-coast.Left)/width;
                        float x=(float)(mm/1000), z=area.y+(j+.5f)*dz;
                        int k=2*(j*width+i), bank=mm<0 ? 0 : 1;
                        float wet=Moisture(bank,x,z);
                        if (!Matches(data[k],wet))
                            throw new InvalidOperationException($"Changed planting moisture {map.Code} {strip.graphicsFormat} " +
                                $"{width}x{height} [{i},{j}] ({x:R},{z:R}) bank={bank} dress={map.Dress(bank)} " +
                                $"expected={Mathf.RoundToInt(wet*255)} opposite={Mathf.RoundToInt(255*Moisture(1-bank,x,z))} " +
                                $"RG={data[k]},{data[k+1]}");
                        if (i==middle)
                        {
                            float west=Moisture(0,x,z);
                            if (!Matches(data[k],west)) wrongBank++;
                            if (j==0)
                            {
                                Check(!Matches((byte)(data[k]^128),wet),"Accepted a corrupt moisture sample.");
                                Debug.Log($"Bank meridian {map.Code} [{i},{j}] x={x:R} bank={bank} " +
                                    $"east={Mathf.RoundToInt(255*wet)} west={Mathf.RoundToInt(255*west)} RG={data[k]},{data[k+1]}");
                            }
                        }
                        if (data[k+1]>0) woods++;
                    }
                    Check(wrongBank>0,"Moisture control could not distinguish the two dress fields.");
                    Check(woods>0 && woods<strip.width*strip.height,"Constant woodland coverage.");
                    int centres=0;
                    for (int bank=0;bank<RidgeMap.Banks;bank++)
                    for (int i=0;i<map.GroveCount;i++)
                    {
                        var lot=map.Grove(bank,i);
                        int x=(int)((long)(lot.X-coast.Left)*strip.width/(coast.Right-coast.Left));
                        int y=Mathf.FloorToInt((coast.ShelfTop-lot.Y)*.001f*strip.height/area.w);
                        if (y<0 || y>=strip.height) continue;
                        Check(data[2*(y*strip.width+x)+1]>240,"Grove misplaced on public bank.");
                        centres++;
                    }
                    Check(centres>0,"Missing coastal grove control.");
                    owned.Remove(strip);
                    bool refused=false;
                    try { Bind(original); }
                    catch (InvalidOperationException) { refused=true; }
                    finally { owned.Add(strip!); }
                    Check(refused && stone.GetTexture("_BankFloor")==strip &&
                        stone.GetVector("_BankArea")==area,"Released an unowned bank.");
                    Bind(original);
                    Check(strip==null && owned.Count==0 && stone.GetTexture("_BankFloor")==null &&
                        stone.GetVector("_BankArea")==Vector4.zero,"Stale coastal strip.");
                    int removed=RidgeFeature.Grove(compact ? 1 : 0,map.GroveCount-1);
                    var clear=map.WithClearings(1UL<<removed);
                    Check(clear.Cleared(removed),"Inactive clearing control.");
                    Bind(clear);
                    Same(chain,strip!);
                    Debug.Log($"Bank floor {map.Code} {strip!.width}x{strip.height} mips={chain.Length} woods={woods}");
                }
                Bind(RidgeMap.Reference);
                Check(strip==null && owned.Count==0,"Coastal strip survived return to lobby.");
            }
            finally
            {
                Object.DestroyImmediate(stone);
                foreach(var texture in owned) Object.DestroyImmediate(texture);
            }
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
        [NUnit.Framework.Explicit("Requires offscreen Metal texture readback.")]
#endif
        public void BankHeightsMatchScans()
        {
            // The provider gives a physical repeat, not metres of vertical
            // displacement. Compare independent 128x128 source-block means
            // at mip 7, bottom row first. Re-register only on a source change.
            // Three R8 mip chains, once at the packaged import check.
            Check(SystemInfo.supportsAsyncGPUReadback && SystemInfo.graphicsDeviceType==GraphicsDeviceType.Metal,
                "Offscreen Metal readback required.");
            var stone=new Material(Resources.Load<Shader>("Valley/ValleySurface"));
            try
            {
                ValleyScene.BindBankHeights(stone);
                CheckMap("Stone","rock_face_03",2.7f,147,(14,7,55),(12,3,128),(9,13,212));
                CheckMap("Soil","rocky_terrain_02",90,102,(5,12,48),(6,15,128),(7,14,138));
                CheckMap("Asphalt","worn_asphalt",2,84,(1,3,67),(8,0,98));
                void CheckMap(string role,string scan,float repeat,int mean,params (int x,int y,int expected)[] anchors)
                {
                    string property="_"+role+"Metres";
                    var texture=stone.GetTexture("_"+role+"Height") as Texture2D;
                    if (texture==null || texture.name!=scan+"_Displacement")
                        throw new InvalidOperationException("Missing or exchanged bank height "+role);
                    bool Matches() => Mathf.Abs(stone.GetFloat(property)-repeat)<.0001f;
                    Check(Matches(),"Incorrect bank scale "+role);
                    float saved=stone.GetFloat(property);
                    stone.SetFloat(property,saved*.25f);
                    Check(!Matches(),"Accepted a quarter-scale bank "+role);
                    stone.SetFloat(property,saved);
                    Check(Matches(),"Bank scale did not restore "+role);

                    var importer=(TextureImporter)AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(texture));
                    Check(!importer.sRGBTexture && !texture.isReadable && texture.format==TextureFormat.R8 &&
                        texture.wrapMode==TextureWrapMode.Repeat && texture.filterMode==FilterMode.Trilinear &&
                        texture.width==2048 && texture.height==2048 && texture.mipmapCount==12,
                        "Bank height import changed "+scan);
                    var levels=Read(texture);
                    for (int mip=0;mip<levels.Length;mip++)
                        Check(levels[mip].Length==(texture.width>>mip)*(texture.height>>mip),"R8 size "+scan);
                    foreach (var (x,y,expected) in anchors)
                    {
                        byte actual=levels[7][16*y+x];
                        Check(Math.Abs(actual-expected)<=5,$"{scan} mip 7 at {x},{y} expected {expected}, got {actual}");
                    }
                    Check(Math.Abs(levels[levels.Length-1][0]-mean)<=7,"Bank height mean "+scan);
                    Debug.Log($"Bank height {scan} {texture.format} {texture.width} mips={levels.Length} mean={levels[levels.Length-1][0]} repeat={repeat}");
                }
            }
            finally { Object.DestroyImmediate(stone); }
        }

        public static void Run()
        {
            var tests=new ValleyResidencyTests();
            tests.ImportedChainsAndDeferredBakes();
            tests.RetiredSurveyRecoversEveryLevel();
            tests.BankFloorFollowsSurvey();
            tests.BankHeightsMatchScans();
        }
    }
}
