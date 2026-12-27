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
            var coast=RidgeMap.Generate(68231,true).WithFrontier(true,true).WithCoast().AtScale();
            var wild=coast.WithBights().WithSites(Array.Empty<RidgeSite>());
            // An unpaved subregion crossing both banks, including odd mip heights.
            const int width=512,height=82;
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
                // Reuse the unpaved patch across both river banks. On the
                // estuary a steep face cannot be drilled, even if it was
                // farmland on the old flat survey. Check the actual parcel
                // texels against grades in public survey millimetres.
                var estuary=coast.WithEstuary().WithSites(Array.Empty<RidgeSite>());
                Bind(estuary);
                Check(stone.GetFloat("_EstuarySoil")==1,"Estuary material was inactive.");
                // The common 15% watershed flank used to saturate like a
                // cliff. A uniform incline must retain topsoil and leave
                // headroom for a convex break. Reject the old blanket case.
                ValleyTerrain.SlopeRunoff(.15f,0,out float flank);
                ValleyTerrain.SlopeRunoff(.15f,-.6f,out float crest);
                ValleyTerrain.SlopeRunoff(.15f,.6f,out float foot);
                bool Separated(float uniform) => foot<uniform && uniform<.5f && crest>uniform;
                Check(Separated(flank) && !Separated(1),
                    $"Uniform mineral slope or inverted runoff {foot}/{flank}/{crest}.");
                var contour=Read(parcels!)[0];
                var faces=new List<int>();
                for(int row=1;row<height;row+=4)
                for(int col=1;col<width;col+=4)
                {
                    int x=RidgeLayout.OriginX+500*(col-width/2)+250;
                    int y=estuary.MainY-500*(row-height/2)-250;
                    if (Math.Abs(x-RidgeLayout.OriginX)<RidgeMap.ReliefShoe) continue;
                    const int reach=6000;
                    int dx=estuary.Grade(x+reach,y)-estuary.Grade(x-reach,y);
                    int dz=estuary.Grade(x,y+reach)-estuary.Grade(x,y-reach);
                    if(dx*dx+dz*dz<(reach/5)*(reach/5)) continue; // At least 10% grade.
                    int depth=4*(row*width+col)+1;
                    faces.Add(depth);
                }
                bool Unworked() => faces.TrueForAll(k=>contour[k]==0);
                Check(faces.Count>0 && Unworked(),"Estuary steep terrain was missing or drilled.");
                contour[faces[0]]=255;
                Check(!Unworked(),"Accepted a worked strip cutting across the steep face.");
                Debug.Log($"Ground contours {estuary.Code} steep faces clear={faces.Count}");
                // Signed 212999A1 at 35 m showed the dry inland road.
                // Match the two banks and the GPU binding, with the
                // untapered north street as a deliberately wrong control.
                Vector4 ribbon=stone.GetVector("_ServiceWidths");
                float taper=stone.GetFloat("_ServiceTaper");
                float Half(float x,float z) => ValleyTerrain.ServiceRoadHalfWidth(estuary,x,z);
                bool Fits(float widthMetres) => Mathf.Approximately(widthMetres,1.63f);
                Check(ribbon.z>0 && ribbon.w>ribbon.z && Half(ribbon.z,0)==ribbon.x &&
                    Half(-ribbon.z,estuary.BypassZ)==ribbon.y &&
                    Mathf.Approximately(Half(0,estuary.MiddleZ),(ribbon.x+ribbon.y)*.5f) &&
                    Mathf.Approximately(Half(-ribbon.w,0),ribbon.x-taper) &&
                    Fits(Half(-203.908f,290.3f)) && Fits(Half(203.908f,290.3f)) &&
                    Fits(ribbon.y-taper) && !Fits(ribbon.y),"Service ribbon taper disagrees with its terrain.");
                // Stage a straight public R8 road in the unpaved control.
                // Read the GPU's soil moisture, including the no-road case.
                var unpaved=Read(soil!)[0];
                const int roadX=112;
                for(int k=0;k<roads.Length;k++)
                {
                    float distance=Mathf.Abs((k%width+.5f-width*.5f)*.5f-roadX);
                    roads[k]=(byte)Mathf.RoundToInt(byte.MaxValue*Mathf.Clamp01(distance/8));
                }
                Bind(estuary);
                bool DampShoulder(byte[] result)
                {
                    for(int i=0;i<result.Length;i+=4)
                    {
                        float x=((i/4)%soil!.width+.5f)*2-width*.25f;
                        float offset=Mathf.Abs(x-roadX);
                        if (offset>2 && offset<5 && result[i]>unpaved[i]) return true;
                    }
                    return false;
                }
                Check(DampShoulder(Read(soil!)[0]) && !DampShoulder(unpaved),
                    "Missing or spurious road runoff at the planted verge.");
                Array.Fill(roads,byte.MaxValue);
                // The pre-Bights survey has the same inland holdings. Its
                // full-depth rows give a control independent of the new soil
                // response. Check G on the GPU, excluding cut edges, loading
                // traces and old woodland. Check for both worked ground and
                // thinner patches away from the boundaries.
                Bind(coast.WithFlanks().WithSites(Array.Empty<RidgeSite>()));
                Check(stone.GetFloat("_EstuarySoil")==0,"Estuary material survived a return to the old survey.");
                var control=parcels!.GetPixelData<byte>(0).ToArray();
                bool BrokenSwath(byte[] candidate)
                {
                    bool worked=false, thinner=false;
                    for (int i=0;i<control.Length;i+=4)
                    {
                        if (control[i+1]!=255 || control[i+2]!=128 || control[i+3]!=255 ||
                            candidate[i]!=control[i] || candidate[i+2]!=128 || candidate[i+3]!=255) continue;
                        worked |= candidate[i+1]==255;
                        thinner |= candidate[i+1]>0 && candidate[i+1]<255;
                    }
                    return worked && thinner;
                }
                Bind(wild);
                var fields=Read(parcels!);
                var roots=Read(soil!);
                Check(BrokenSwath(fields[0]) && !BrokenSwath(control),
                    "Field interiors lost their soil response or the uniform control passed.");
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

        // An inclined plane must not cast a fictitious hill on itself.
        // The inverse features below separate blocked sky from deposition.
        private static void CheckBankProfile()
        {
            const int n=17, c=n/2, mid=c*n+c, lift=2000;
            var grade=new int[n*n];
            (byte Occlusion,byte Fines) Centre() => ValleyTerrain.BankRelief(grade,n,n,c,c,2,2);
            for (int j=0;j<n;j++)
            for (int i=0;i<n;i++) grade[j*n+i]=(i-c)*250;
            Check(Centre()==(0,128),"The local plane occluded its own sky.");
            Array.Clear(grade,0,grade.Length);
            grade[mid]=lift;
            Check(Centre()==(0,0),"Exposed crest collected a deposit.");
            grade[mid]=-lift;
            var basin=Centre();
            // Four neighbours at 45 degrees. Corner neighbours are at
            // atan(1/sqrt(2)). The equal-weight sine average is analytic.
            double hidden=.5*(1/Math.Sqrt(2)+1/Math.Sqrt(3));
            Check(Math.Abs(basin.Occlusion/255.0-hidden)<.003 && basin.Fines==255,
                "Concave survey lost its horizon.");
            grade[mid]=RidgeCoast.Water;
            Check(Centre()==(0,128),"Submerged receiver inherited terrestrial shade.");
        }

        // Exercise the ordinary generator and an explicit earlier choice.
        // Neither a default regression nor a silently upgraded old survey
        // should be able to hide an unbound soil layer.
        private static RidgeMap RollBank(bool compact,bool historical=false)
        {
            int cover=RidgeConfig.Standard.CoverCount;
            var template=historical ? RidgeMap.Generate(68231,compact,cover).WithFrontier(true,true)
                .WithCoast().WithBights() : null;
            int expected=historical ? RidgeMap.BightVersion : RidgeMap.EstuaryVersion;
            Check(RidgeMap.TryRollBoard(68231,compact,cover,template,out var map) &&
                map.BoardVersion==expected && map.Relief!=historical && map.Estuary!=historical &&
                map.Width==RidgeMap.WidthMetres(compact,true),$"Expected coastal survey v{expected}.");
            return map.AtScale();
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
        [NUnit.Framework.Explicit("Requires offscreen Metal texture readback.")]
#endif
        public void BankFloorFollowsSurvey()
        {
            CheckBankProfile();
            // This public strip must reach past the last inland texel.
            // Exercise both widths, a non-coastal return and reconstruction.
            var stone=new Material(Resources.Load<Shader>("Valley/ValleySurface"));
            var owned=new List<Object>();
            Texture2D? strip=null;
            void Bind(RidgeMap map) => ValleyTerrain.BindBankFloor(map,stone,ref strip,owned);
            try
            {
                (Vector4 Area,int Width,int[] Level,byte[] Raw)? apron=null;
                foreach(var (version,compact) in new[]{(RidgeMap.BightVersion,false),(RidgeMap.BightVersion,true),
                    (RidgeMap.ReliefVersion,false),(RidgeMap.CapeVersion,false),(RidgeMap.HeadlandVersion,true),
                    (RidgeMap.OutcropVersion,false),(RidgeMap.ForelandVersion,false),
                    (RidgeMap.EstuaryVersion,false),(RidgeMap.EstuaryVersion,true)})
                {
                    var legacy=RidgeMap.Generate(compact ? 615 : 68231,compact).WithFrontier(!compact,true)
                        .WithWilds().WithCoast().WithFlanks().AtScale();
                    var capes=legacy.WithCapes();
                    var map=(version switch
                    {
                        RidgeMap.BightVersion=>RollBank(compact,true),
                        RidgeMap.EstuaryVersion=>RollBank(compact),
                        RidgeMap.ReliefVersion=>legacy.WithRelief(),
                        RidgeMap.HeadlandVersion=>capes.WithHeadlands(),
                        RidgeMap.OutcropVersion=>capes.WithOutcrops(),
                        RidgeMap.ForelandVersion=>capes.WithForeland(),
                        _=>capes
                    }).WithSites(Array.Empty<RidgeSite>());
                    Check(map.BoardVersion==version,"Wrong coastal profile in bank readback.");
                    Bind(map);
                    var axes=stone.GetVector("_BankAxes");
                    Check(axes.y>0 && Mathf.Abs(axes.x-RidgeCoast.RockStrike*axes.y)<1e-6f &&
                        Mathf.Abs(axes.x*axes.x+axes.y*axes.y-1)<1e-6f &&
                        axes.z==axes.y && axes.w == -axes.x,"Ground grain left the surveyed strike.");
                    var area=stone.GetVector("_BankArea");
                    var coast=map.Coast!;
                    int south=map.Estuary ? map.Bottom : map.ShelfTop;
                    Check(strip!=null && stone.GetTexture("_BankFloor")==strip && owned.Count==1 &&
                        !strip.isReadable && strip.format==TextureFormat.RGBA32 && !strip.isDataSRGB &&
                        strip.width*2>=area.z-.001f && strip.height*2>=area.w-.001f &&
                        Mathf.Abs(area.x-(coast.Left-RidgeLayout.OriginX)*.001f)<.001f &&
                        Mathf.Abs(area.x+area.z-(coast.Right-RidgeLayout.OriginX)*.001f)<.001f &&
                        Mathf.Abs(area.y-(map.MainY-south)*.001f)<.001f,
                        "Missing or misregistered coastal strip.");
                    if (map.Estuary)
                    {
                        // A north-only texture used to pass every northern
                        // check while dropping both mainland returns.
                        bool CoversReturns(float start) =>
                            start<=(map.MainY-map.Bottom)*.001f+.001f &&
                            start+area.w>=(map.MainY-map.ShelfTop)*.001f &&
                            area.x < -map.LandMargin*.001f && area.x+area.z > map.LandMargin*.001f;
                        Check(CoversReturns(area.y) && !CoversReturns((map.MainY-map.ShelfTop)*.001f),
                            "Bank floor accepted a missing estuary return.");
                    }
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
                    Check(data.Length==4*strip!.width*strip.height,"Unexpected bank floor format.");
                    // Evaluate the planting field independently from survey
                    // millimetres and the bound Z interval. Compare every
                    // raw linear RG pair, including both outer rows and the
                    // centre, which belongs to the east bank.
                    float Moisture(int bank,float x,float z) => Mathf.Clamp01(
                        default(ValleyTerrain.Habitat).Growth(map.Dress(bank),x,z));
                    bool Matches(byte value,float wet) => Mathf.Abs(value/255f-wet)<.005f;
                    int woods=0, wrongBank=0, shaded=0, deposits=0, water=0;
                    int skyPeak=0;
                    var grades=new int[width*height];
                    for(int j=0;j<height;j++)
                    for(int i=0;i<width;i++)
                    {
                        double mm=coast.Left-RidgeLayout.OriginX+(i+.5)*(coast.Right-coast.Left)/width;
                        float x=(float)(mm/1000), z=area.y+(j+.5f)*dz;
                        int k=4*(j*width+i), bank=mm<0 ? 0 : 1;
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
                        int value=map.Grade(RidgeLayout.OriginX+(int)Math.Round(mm),
                            map.MainY-Mathf.RoundToInt(1000*z));
                        grades[k/4]=value;
                        if (value==RidgeCoast.Water)
                        {
                            Check(data[k+2]==0 && data[k+3]==128,"Horizon crossed the waterline.");
                            water++;
                        }
                        if (data[k+2]>0) shaded++;
                        if (data[k+2]>data[4*skyPeak+2]) skyPeak=k/4;
                        if (data[k+3]>128) deposits++;
                    }
                    Check(wrongBank>0,"Moisture control could not distinguish the two dress fields.");
                    Check(woods>0 && woods<strip.width*strip.height,"Constant woodland coverage.");
                    Check(water>0 && shaded>0 && deposits>0,"Unexercised bank relief.");
                    // Independently reconstruct the most occluded texel and
                    // regular samples with angular rays from survey heights.
                    bool Registered(int at,byte shadow,byte fine)
                    {
                        int col=at%width, row=at/width, level=grades[at];
                        if (level<=RidgeCoast.Water) return shadow==0 && fine==128;
                        double loss=0, bowl=0;
                        for (int u=-1;u<=1;u++)
                        for (int v=-1;v<=1;v++)
                        {
                            if (u==0 && v==0) continue;
                            double reach=1000*Math.Sqrt(u*u*dx*dx+v*v*dz*dz);
                            double high=0,baseLine=0;
                            bool In(int radius) => col+u*radius>=0 && col+u*radius<width &&
                                row+v*radius>=0 && row+v*radius<height;
                            int Height(int radius) => grades[(row+v*radius)*width+col+u*radius];
                            if (In(1) && In(-1))
                                baseLine=Math.Max(0,Math.Atan2(Height(1)-Height(-1),2*reach));
                            for (int ring=0;ring<4;ring++)
                            {
                                int radius=1<<ring;
                                if (!In(radius)) break;
                                int rise=Height(radius)-level;
                                high=Math.Max(high,Math.Atan2(rise,reach*radius));
                                bowl+=rise/(reach*radius);
                            }
                            loss+=Math.Max(0,Math.Sin(high)-Math.Sin(baseLine));
                        }
                        return Math.Abs(shadow/255.0-loss/8)<.003 &&
                            Math.Abs(fine/255.0-Math.Clamp(.5+bowl/8,0,1))<.003;
                    }
                    for (int n=0;n<grades.Length;n+=31)
                        if (!Registered(n,data[4*n+2],data[4*n+3]))
                            throw new InvalidOperationException($"Changed bank relief {map.Code} [{n%width},{n/width}] BA={data[4*n+2]},{data[4*n+3]}");
                    // The V18 and V19 districts share weather, historic
                    // grove footprints and texture registration. Only the
                    // two raised shoulders across the relay are sampled
                    // here. A correct peak elsewhere can hide a stale bake.
                    if (version==RidgeMap.OutcropVersion) apron=(area,width,grades,data);
                    if (version==RidgeMap.ForelandVersion)
                    {
                        var old=apron ?? throw new InvalidOperationException("Missing V18 relief control.");
                        Check(old.Area==area && old.Width==width && old.Level.Length==grades.Length,
                            "The foreland moved the public bank texture.");
                        const int relayX=-215000, relayY=-400000;
                        int left=0,right=0,deposited=0;
                        for (int i=0;i<grades.Length;i++)
                        {
                            int k=4*i;
                            if (old.Raw[k]!=data[k] || old.Raw[k+1]!=data[k+1])
                                throw new InvalidOperationException($"Foreland changed moisture or copse at {i%width},{i/width}.");
                            if (grades[i]<=old.Level[i]) continue;
                            int x=coast.Left+(int)Math.Round((i%width+.5)*(coast.Right-coast.Left)/width);
                            int y=map.MainY-Mathf.RoundToInt(1000*(area.y+(i/width+.5f)*dz));
                            if (Math.Abs(x-relayX)>RidgeCoast.DockHalf || Math.Abs(y-relayY)>RidgeCoast.DryLength) continue;
                            byte shadow=data[k+2],fine=data[k+3];
                            if (!Registered(i,shadow,fine))
                                throw new InvalidOperationException($"Foreland shade or fines at {x},{y} BA={shadow},{fine}.");
                            if (!Registered(i,old.Raw[k+2],fine))
                            {
                                if (x<relayX) left++;
                                if (x>relayX) right++;
                            }
                            if (!Registered(i,shadow,old.Raw[k+3])) deposited++;
                        }
                        Check(left>0 && right>0 && deposited>0,"Stale outcrop shade or fines passed the relay.");
                        Debug.Log($"Foreland relief {map.Code} stale shadow rejected={left}/{right} fines={deposited}");
                    }
                    byte peak=data[4*skyPeak+2], deposit=data[4*skyPeak+3];
                    Check(Registered(skyPeak,peak,deposit) && !Registered(skyPeak,0,deposit) &&
                        !Registered(skyPeak,peak,(byte)(deposit^128)),"Invalid sky or sediment accepted.");
                    Debug.Log($"Bank relief {map.Code} peak={peak} shaded={shaded} deposits={deposits} water={water}");
                    int centres=0;
                    for (int bank=0;bank<RidgeMap.Banks;bank++)
                    for (int i=0;i<map.GroveCount;i++)
                    foreach (var lot in map.GroveBodies(bank,i))
                    {
                        int x=(int)((long)(lot.X-coast.Left)*strip.width/(coast.Right-coast.Left));
                        int y=Mathf.FloorToInt((south-lot.Y)*.001f*strip.height/area.w);
                        if (y<0 || y>=strip.height) continue;
                        Check(data[4*(y*strip.width+x)+1]>240,"Grove misplaced on public bank.");
                        centres++;
                    }
                    Check(centres>0,"Missing coastal grove control.");
                    owned.Remove(strip);
                    bool refused=false;
                    try { Bind(legacy); }
                    catch (InvalidOperationException) { refused=true; }
                    finally { owned.Add(strip!); }
                    Check(refused && stone.GetTexture("_BankFloor")==strip &&
                        stone.GetVector("_BankArea")==area,"Released an unowned bank.");
                    Bind(legacy);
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
            var wood=new Material(stone);
            var trees=new Material(stone);
            try
            {
                ValleyScene.BindBankHeights(stone);
                CheckMap("Stone","rock_face_03",2.7f,147,(14,7,55),(12,3,128),(9,13,212));
                CheckMap("Soil","rocky_terrain_02",90,102,(5,12,48),(6,15,128),(7,14,138));
                CheckMap("Asphalt","worn_asphalt",2,84,(1,3,67),(8,0,98));
                // A switch must clear both scan pairs, even on a bank of
                // identical dimensions. A missing or exchanged channel
                // must fail independently of the shader's default values.
                var inland=RidgeMap.Generate(68231,false).WithFrontier(true,true).WithWilds().AtScale();
                var coast=inland.WithCoast();
                bool Registered(Material m)=>Mathf.Abs(m.GetFloat("_LitterMetres")-3.001f)<.0001f &&
                    m.GetTexture("_LitterResponse")==Resources.Load<Texture2D>("Valley/BankLitterResponse");
                bool AggregateBound()=>Mathf.Abs(stone.GetFloat("_BallastMetres")-1.300f)<.0001f &&
                    stone.GetTexture("_Ballast")==Resources.Load<Texture2D>("Valley/BankBallast") &&
                    stone.GetTexture("_BallastResponse")==Resources.Load<Texture2D>("Valley/BankBallastResponse");
                bool ForestBound()=>Registered(stone) && Registered(wood) && Registered(trees) &&
                    stone.GetTexture("_Litter")==Resources.Load<Texture2D>("Valley/BankLitter");
                void Bind(RidgeMap map)
                {
                    ValleyScene.BindBankLitter(map,stone,wood,trees);
                    Check(ForestBound() && AggregateBound(),$"Missing forest floor or service bed on {map.Code}.");
                }
                void Clear(RidgeMap map)
                {
                    ValleyScene.BindBankLitter(map,stone,wood,trees);
                    foreach(var material in new[]{stone,wood,trees})
                        Check(material.GetFloat("_LitterMetres")==0 && material.GetTexture("_LitterResponse")==null,
                            "A previous survey retained the forest response.");
                    Check(stone.GetTexture("_Litter")==null,"A previous survey retained forest colour.");
                    Check(stone.GetFloat("_BallastMetres")==0 && stone.GetTexture("_BallastResponse")==null &&
                        stone.GetTexture("_Ballast")==null,"A previous survey retained gravel.");
                }
                var ordinary=RollBank(false);
                Bind(ordinary);
                foreach(string slot in new[]{"_Litter","_LitterResponse","_Ballast","_BallastResponse"})
                {
                    var image=stone.GetTexture(slot) as Texture2D ??
                        throw new InvalidOperationException("Missing scan "+slot);
                    var profile=(TextureImporter)AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(image));
                    bool ballast=slot=="_Ballast" || slot=="_BallastResponse";
                    int extent=ballast ? 1024 : 2048;
                    Check(profile.sRGBTexture==(slot=="_Litter" || slot=="_Ballast") && !profile.alphaIsTransparency &&
                        image.width==extent && image.height==extent && image.mipmapCount==(ballast ? 11 : 12) &&
                        !image.isReadable && image.filterMode==FilterMode.Trilinear &&
                        image.wrapMode==TextureWrapMode.Repeat,"Invalid texture import "+slot);
                    // Read through the actual compressed texture. Sample
                    // at 16x16 to select mip 6 (1K) or 7 (2K), leaving the
                    // production texture compressed and CPU-inaccessible.
                    const int side=16;
                    var prior=RenderTexture.active;
                    var sampled=RenderTexture.GetTemporary(side,side,0,RenderTextureFormat.ARGB32,
                        RenderTextureReadWrite.Linear);
                    try
                    {
                        Graphics.Blit(image,sampled);
                        var request=AsyncGPUReadback.Request(sampled,0,
                            UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8A8_UNorm);
                        request.WaitForCompletion();
                        Check(!request.hasError,"Bank scan readback failed "+slot);
                        var block=request.GetData<Color32>();
                        if(slot=="_BallastResponse" || slot=="_LitterResponse")
                        {
                            // BedPatch rotates a scan's mean tilt into a visible lattice.
                            // Reuse this mip readback. Allow three byte levels for mip
                            // quantization and compression, below the old eight-level lean.
                            bool Level(float x,float y)=>Math.Abs(x-127.5f)<=3 && Math.Abs(y-127.5f)<=3;
                            int sumX=0,sumY=0;
                            for(int i=0;i<block.Length;i++)
                            {
                                sumX+=block[i].a;
                                sumY+=block[i].g;
                            }
                            float meanX=(float)sumX/block.Length,meanY=(float)sumY/block.Length;
                            Debug.Log($"Bank normals {slot} {image.format} X/Y={meanX:F2}/{meanY:F2}");
                            Check(Level(meanX,meanY),$"{slot} mean normal expected 127.5±3, got {meanX}/{meanY}.");
                            Check(!Level(meanX-8,meanY) && !Level(meanX,meanY-8),
                                "Rotating a tilted bank scan would produce bands.");
                        }
                        // Independent source-block means, bottom row first. Alpha
                        // is registered height or normal X, never transparency.
                        int high=block[13*side+12].a,low=block[5*side+8].a,rough=block[4*side+1].b;
                        if(slot=="_Ballast")
                        {
                            int peak=block[15*side+7].a, dip=block[2*side+13].a;
                            Check(Math.Abs(peak-169)<16 && Math.Abs(dip-43)<16,
                                $"Aggregate height expected 169/43, got {peak}/{dip}.");
                        }
                        else if(slot=="_BallastResponse")
                        {
                            var sample=block[4*side+1];
                            Check(Math.Abs(sample.a-128)<16 && Math.Abs(sample.g-124)<16 &&
                                Math.Abs(rough-142)<16 && Math.Abs(sample.r-227)<16,
                                $"Aggregate X/Y/roughness/cavity expected 128/124/142/227, got {sample.a}/{sample.g}/{rough}/{sample.r}.");
                        }
                        else if(slot=="_Litter")
                            Check(Math.Abs(high-135)<16 && Math.Abs(low-58)<16,
                                $"Litter height expected 135/58, got {high}/{low}.");
                        else
                            Check(Math.Abs(high-130)<16 && Math.Abs(low-114)<16 && rough>200,
                                $"Forest X/roughness expected 130/114/>200, got {high}/{low}/{rough}.");
                    }
                    finally
                    {
                        RenderTexture.active=prior;
                        RenderTexture.ReleaseTemporary(sampled);
                    }
                }
                stone.SetTexture("_Ballast",stone.GetTexture("_BallastResponse"));
                Check(!AggregateBound(),"Exchanged gravel maps were accepted.");
                stone.SetTexture("_Litter",stone.GetTexture("_LitterResponse"));
                Check(!ForestBound(),"The forest controls accepted exchanged surface maps.");
                Clear(coast.WithFlanks());
                Bind(RollBank(false,true));
                Bind(RollBank(true,true));
                Bind(RollBank(true));
                Clear(inland.WithRelief());
                Bind(coast.WithRelief());
                Bind(coast.WithOutcrops());
                Bind(coast.WithForeland());
                stone.SetTexture("_BallastResponse",null);
                Check(!AggregateBound(),"Missing gravel response was accepted.");
                trees.SetTexture("_LitterResponse",null);
                Check(!ForestBound(),"Missing conifer response was accepted.");
                Bind(ordinary);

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
            finally
            {
                Object.DestroyImmediate(trees);
                Object.DestroyImmediate(wood);
                Object.DestroyImmediate(stone);
            }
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
