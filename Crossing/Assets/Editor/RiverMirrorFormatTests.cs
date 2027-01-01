#nullable enable
using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace Crossing.Editor
{
    // Verify exercises the ordinary format and the packed comparison when the target admits it.
    // Readback waits are confined to this isolated correctness check.
    public static class RiverMirrorFormatTests
    {
        private static void Require(bool valid, string reason)
        {
            if (!valid) throw new InvalidOperationException(reason);
        }

        // Test lights, binding and optics against a known wet triangle at
        // the aim point, independent of changing production geography.
        internal static RiverMirror.Footprint WaterAt(Vector3 centre)
        {
            var water = new RiverMirror.Footprint();
            water.Add(centre - Vector3.right,centre + Vector3.right,centre + Vector3.forward,Vector3.up);
            return water;
        }

        // Bounding water displacement is independent of a pending apron.
        // No renderer or depth reads needed. Reject a generic footprint
        // matching the channel's dimensions and any unknown mixed patch.
        private static void VerifyChannelBounds()
        {
            const float pitch=8;
            float top=ValleyFall.Water;
            var patch=new RiverMirror.Footprint();
            Vector3 a=new Vector3(0,top,RidgeMap.DrainageStart*.001f+pitch), b=a+Vector3.right, c=a+Vector3.forward;
            var pad=new Vector3(1,4,0);
            // A horizontal clipping plane separating the real surface from
            // the extra two metres reserved for the open lower channel.
            var above=new[]{new Plane(Vector3.up,-(top+1))};
            var swell=new[]{new Plane(Vector3.up,-(top+.06f))};
            bool Visible(Plane[] planes,bool projected=true)
            {
                Require(patch.Intersects(planes,projected,out bool visible),"Lost direct-depth coverage.");
                return visible;
            }
            patch.AddChannel(a,b,c,pad);
            Require(patch.PendingCuts && !Visible(above) && Visible(swell) && Visible(above,false),
                "Upper-channel displacement changed direct depth or dropped supported waves.");
            patch.PendingCuts=false;
            Require(!Visible(above),"Stable upper-channel receiver depended on footing state.");
            patch.Add(a,b,c,pad);
            Require(Visible(above),"Coincident unknown water borrowed a channel proof.");
            patch.Clear();
            patch.AddChannel(a,b,c+Vector3.up,pad);
            Require(Visible(above),"Non-level water was treated as a flat wave.");
            patch.Clear();
            patch.AddChannel(a,b,c,pad+Vector3.up);
            Require(Visible(above),"Unexpected displacement borrowed the channel proof.");
            patch.Clear();
            var lower=Vector3.back*(pitch+1);
            patch.AddChannel(a+lower,b+lower,c+lower,pad);
            Require(Visible(above),"The handoff clipped a possible lower-channel wake.");
            patch.Clear();
            Require(!patch.Intersects(above,true,out bool exposed) && !exposed,"Retired channel retained a receiver.");
        }

        // CPU geometry only. A wet frustum and centre hit may coexist with
        // an exposed edge, small interior aperture or new survey. All must
        // fall back to rendering. No target, draw, readback or prior frame.
#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void VerifyDryBank()
        {
            VerifyChannelBounds();
            var owner=new GameObject("Receiver coverage control");
            var view=new GameObject("Receiver control lens");
            var stone=new Material(Resources.Load<Shader>("Valley/ValleySurface"));
            var ground=new Mesh { indexFormat=IndexFormat.UInt32 };
            var slit=new Mesh { indexFormat=IndexFormat.UInt32 };
            var narrow=new Mesh { indexFormat=IndexFormat.UInt32 };
            var gap=new Mesh { indexFormat=IndexFormat.UInt32 };
            try
            {
                var points=new Vector3[16];
                var faces=new int[54];
                int at=0;
                for(int z=0;z<4;z++)
                for(int x=0;x<4;x++)
                {
                    int i=z*4+x;
                    points[i]=new Vector3(4*x-6,0,4*z-6);
                    if (x==3 || z==3) continue;
                    faces[at++]=i; faces[at++]=i+4; faces[at++]=i+5;
                    faces[at++]=i; faces[at++]=i+5; faces[at++]=i+1;
                }
                ground.vertices=points; ground.triangles=faces;
                // Remove an off-axis triangle next to the centre quad. The
                // central ray still lands on the bank.
                slit.vertices=points;
                slit.SetTriangles(faces,3,faces.Length-3,0);
                var picker=owner.AddComponent<MeshCollider>();
                var filter=owner.AddComponent<MeshFilter>();
                var draw=owner.AddComponent<MeshRenderer>();
                stone.SetFloat("_Surface",1);
                stone.SetFloat("_FlushDeck",1);
                draw.sharedMaterial=stone;
                var camera=view.AddComponent<Camera>();
                camera.enabled=false;
                camera.fieldOfView=60; camera.aspect=1;
                camera.nearClipPlane=.15f; camera.farClipPlane=50;
                var start=new Vector3(.17f,5,.31f);
                view.transform.SetPositionAndRotation(start,Quaternion.Euler(90,0,0));
                var wet=WaterAt(Vector3.down*2);
                // Keep real water behind the slit, the narrow gap and the
                // exposed side of a shifted lens in the full-window controls.
                var floor=Vector3.down*2;
                wet.Add(floor+new Vector3(-12,0,-12),floor+new Vector3(12,0,-12),
                    floor+new Vector3(0,0,12),Vector3.up);
                var other=new RiverMirror.Footprint();
                void Bind(Mesh mesh)
                {
                    picker.sharedMesh=filter.sharedMesh=mesh;
                    wet.BindBank(filter,mesh,picker,stone);
                }
                bool Blocked()
                {
                    var planes=GeometryUtility.CalculateFrustumPlanes(camera);
                    return wet.Screened(camera,planes,other);
                }
                Bind(ground);
                Require(!Blocked(),"An unconfirmed report certified a bank.");
                wet.PendingCuts=false;
                Require(wet.Intersects(GeometryUtility.CalculateFrustumPlanes(camera)) && Blocked(),
                    "Closed bank failed to cover a wet frustum.");
                Bind(slit);
                Require(picker.Raycast(camera.ViewportPointToRay(new Vector3(.5f,.5f)),out _,50) && !Blocked(),
                    "A ray hit concealed the open seam.");
                Bind(ground);
                view.transform.position=start+Vector3.right*4;
                Require(!Blocked(),"An exposed edge retained coverage across a camera cut.");
                view.transform.position=start;
                filter.sharedMesh=slit;
                Require(!Blocked(),"An apron cut retained coverage from its picker.");
                filter.sharedMesh=ground;
                stone.SetVector("_FootingGrid",Vector4.one);
                Require(!Blocked(),"A shader aperture retained coverage.");
                stone.SetVector("_FootingGrid",Vector4.zero);
                wet.PendingCuts=true;
                Require(!Blocked(),"The next report borrowed an earlier clean grid.");
                wet.PendingCuts=false;
                camera.cullingMask=1<<4;
                Require(!Blocked(),"The other camera borrowed an invisible terrain layer.");
                camera.cullingMask=-1;
                draw.forceRenderingOff=true;
                Require(!Blocked(),"A disabled renderer occluded a receiver.");
                draw.forceRenderingOff=false;
                other.Add(Vector3.down,Vector3.down+Vector3.right,Vector3.down+Vector3.forward,Vector3.up*4);
                Require(!Blocked(),"Fixed-channel waves escaped the combined height bound.");
                other.Clear();
                Require(Blocked(),"Restored terrain failed a fresh coverage check.");

                // A 2 cm chart strip crosses the lower part of the image.
                // The old 1/32 edge hint jumps 12.5 cm over it. Removing
                // that strip leaves the centre and both outer banks intact.
                var rows=new[]{-6f,-2.02f,-2f,2f,6f};
                var grid=new Vector3[4*rows.Length];
                var closed=new int[(rows.Length-1)*18];
                at=0;
                for(int z=0;z<rows.Length;z++)
                for(int x=0;x<4;x++)
                {
                    int i=z*4+x;
                    grid[i]=new Vector3(4*x-6,0,rows[z]);
                    if(x==3 || z==rows.Length-1) continue;
                    closed[at++]=i; closed[at++]=i+4; closed[at++]=i+5;
                    closed[at++]=i; closed[at++]=i+5; closed[at++]=i+1;
                }
                narrow.vertices=grid; narrow.triangles=closed;
                var broken=new int[closed.Length-18];
                Array.Copy(closed,broken,18);
                Array.Copy(closed,36,broken,18,closed.Length-36);
                gap.vertices=grid; gap.triangles=broken;
                Bind(narrow);
                Require(Blocked(),"A connected narrow row lost its exact neighbour.");
                Bind(gap);
                Require(picker.Raycast(camera.ViewportPointToRay(new Vector3(.5f,.5f)),out _,50) && !Blocked(),
                    "A nearby bank concealed a genuine strip gap.");
                Bind(narrow);
                Require(Blocked(),"Restored narrow strip failed a fresh coverage check.");
                wet.Clear();
                Require(!Blocked(),"A replaced survey retained its old bank.");

                // Keep the camera over an exposed edge but move all possible
                // reflections behind the intact part of this same bank.
                view.transform.position=start+Vector3.right*4;
                wet=WaterAt(floor);
                wet.PendingCuts=false;
                Bind(ground);
                Require(Blocked(),"Dry ground outside the receiver window forced a mirror.");
                var side=floor+Vector3.right*7;
                other.Add(side,side+Vector3.right,side+Vector3.forward,Vector3.up);
                Require(!Blocked(),"An exposed fixed receiver was hidden beside a screened channel.");
                other.Clear();
                wet.PendingCuts=true;
                Require(!Blocked(),"A partial receiver proof crossed a pending footing change.");

                // The gap in this picker lies strictly between two
                // receivers. It must matter as soon as a wet patch or
                // its displacement reaches it, including after a cut.
                view.transform.position=start;
                wet=new RiverMirror.Footprint { PendingCuts=false };
                void Pool(RiverMirror.Footprint footprint,float z,float lift)
                {
                    var p=new Vector3(start.x,floor.y,z);
                    footprint.Add(p-Vector3.right*.1f,p+Vector3.right*.1f,p+Vector3.forward*.05f,Vector3.up*lift);
                }
                Pool(wet,2,.1f);
                Pool(other,-3.4f,.1f);
                Bind(gap);
                Require(Blocked(),"A dry gap between separated receivers forced a mirror.");
                view.transform.SetPositionAndRotation(start+Vector3.forward*1.16f,Quaternion.Euler(105,0,0));
                Require(!Blocked(),"A camera cut reused separated receiver coverage.");
                view.transform.SetPositionAndRotation(start,Quaternion.Euler(90,0,0));
                Require(Blocked(),"A camera return failed to restore separated receiver coverage.");
                Pool(other,-2.94f,.1f);
                Require(!Blocked(),"An exposed lower receiver was lost between banks.");
                view.transform.rotation=Quaternion.Euler(90,180,0);
                Require(!Blocked(),"An exposed upper receiver was lost between banks.");
                view.transform.rotation=Quaternion.Euler(90,0,0);
                other.Clear();
                Pool(other,-3.4f,2);
                Require(!Blocked(),"Displaced water escaped a separated receiver window.");
                other.Clear();

                // A diagonal shore clips an empty box corner. A second
                // triangle may fill it without changing the box at all.
                var corner=new RiverMirror.Footprint();
                var a=floor+new Vector3(1,0,7); var b=floor+new Vector3(7,0,1);
                corner.Add(a,b,floor+new Vector3(7,0,7),Vector3.up);
                var cut=new Plane(new Vector3(-1,0,-1).normalized,floor+new Vector3(2,0,2));
                var clip=new[]{cut,new Plane(Vector3.right,20),new Plane(Vector3.forward,20),
                    new Plane(Vector3.back,20)};
                bool Empty()
                {
                    int budget=1;
                    var lower=Vector4.one; var upper=Vector4.one;
                    return corner.Window(clip,ref lower,ref upper,ref budget) &&
                        lower.Equals(Vector4.one) && upper.Equals(Vector4.one);
                }
                Require(corner.Intersects(clip) && Empty(),"The unfilled shore corner contributed.");
                // X <= 3 and Z <= 3 each admit one end of the shore,
                // but the sloping edge X + Z = 8 misses their corner.
                var diagonal=clip;
                clip=new[]{new Plane(Vector3.left,3),new Plane(Vector3.right,20),
                    new Plane(Vector3.back,3),new Plane(Vector3.forward,20)};
                Require(corner.Intersects(clip) && Empty(),"Separate shore tips opened a dry lens corner.");
                // Tilt the second side. Equal weights admit the western
                // tip, but x+z still excludes every displaced receiver.
                clip[2]=new Plane(new Vector3(0,Mathf.Sqrt(.75f),-.5f),floor+Vector3.forward*3);
                Require(corner.Intersects(clip) && Empty(),"Oblique shore tips opened a dry corner.");
                corner.Add(a,b,floor+new Vector3(1,0,1),Vector3.up);
                Require(!Empty(),"A later receiver in the same box lost the wet corner.");
                clip=diagonal;
                Require(!Empty(),"A later receiver in the same box lost its diagonal support.");
            }
            finally
            {
                Object.DestroyImmediate(owner); Object.DestroyImmediate(view);
                Object.DestroyImmediate(slit); Object.DestroyImmediate(ground);
                Object.DestroyImmediate(narrow); Object.DestroyImmediate(gap);
                Object.DestroyImmediate(stone);
            }
        }

        private static void RequireMetal()
        {
            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Metal || !SystemInfo.supportsAsyncGPUReadback)
                throw new NotSupportedException("River comparison requires Metal graphics and readback.");
        }

        private static Color[] Row(RenderTexture target, int level = 0)
        {
            int width = Math.Max(1, target.width >> level);
            var request = AsyncGPUReadback.Request(target, level, 0, width, 0, 1, 0, 1,
                GraphicsFormat.R32G32B32A32_SFloat);
            request.WaitForCompletion();
            Require(!request.hasError, $"River readback failed at level {level}.");
            return request.GetData<Color>().ToArray();
        }

        private static void Fill(RenderTexture target, Func<int, Color> value)
        {
            var source = new Texture2D(target.width, 1, TextureFormat.RGBAFloat, false, true)
                { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            var previous = RenderTexture.active;
            try
            {
                var pixels = new Color[target.width];
                for (int i = 0; i < pixels.Length; i++) pixels[i] = value(i);
                source.SetPixels(pixels);
                source.Apply(false);
                Graphics.Blit(source, target);
            }
            finally { RenderTexture.active = previous; Object.DestroyImmediate(source); }
        }

        private static void CheckRange(RenderTexture target, bool packed)
        {
            const int count = 512;
            Fill(target, x => x < count ? Color.white * (x / 16384f)
                : x == count ? new Color(-2, -1, -.5f) : new Color(5, 64, 1024));
            var pixels = Row(target);
            var maxError = Vector3.zero;
            var steps = Vector3Int.one;
            for (int x = 0; x < count; x++)
            for (int c = 0; c < 3; c++)
            {
                float v = pixels[x][c], expected = x / 16384f;
                Require(v >= (x == 0 ? 0 : pixels[x-1][c]), "Dark ramp reversed.");
                if (x > 0 && v != pixels[x-1][c]) steps[c]++;
                maxError[c] = Math.Max(maxError[c], Math.Abs(v - expected));
                // Allow one representable step in the coarsest interval below 1/32.
                Require(maxError[c] <= (packed ? (c == 2 ? 1/2048f : 1/4096f) : 1/65536f),
                    $"Dark ramp changed at {x}, channel {c}, observed {v}.");
            }
            var negative = pixels[count];
            var bright = pixels[count+1];
            Require(negative.r == (packed ? 0 : -2) && negative.g == (packed ? 0 : -1)
                && negative.b == (packed ? 0 : -.5f), "Unexpected signed range.");
            Require(bright.r == 5 && bright.g == 64 && bright.b == 1024, "Lost HDR highlight.");
            Debug.Log($"RIVER RANGE packed={packed} steps={steps} maxError={maxError.ToString("G9")} " +
                $"negative={negative} bright={bright}");
        }

        private static void CheckMips(RenderTexture target, int gain)
        {
            // A solid fill would also pass with point sampling. Every level after
            // level zero must average alternating columns and lose the previous fill.
            Fill(target, x => (x & 1) == 0 ? Color.black : new Color(2, 4, 8) * gain);
            var baseRow = Row(target);
            Require(baseRow[0].r == 0 && baseRow[1].r == 2 * gain, "Source stripe changed.");
            for (int level = 1; level < target.mipmapCount; level++)
            foreach (var pixel in Row(target, level))
                Require(pixel.r == gain && pixel.g == 2 * gain && pixel.b == 4 * gain,
                    $"Stale or missing mip {level} at gain {gain}, saw {pixel}.");

            // First pixel over the dark stripe at LOD 0.5. A nearest-level
            // sampler returns either 0 or 1 instead of mixing both levels.
            var previous = RenderTexture.active;
            var sample = RenderTexture.GetTemporary(2, 2, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            try
            {
                float step = Mathf.Sqrt(2);
                Graphics.Blit(target, sample, new Vector2(2*step/target.width, 2*step/target.height),
                    new Vector2((.5f-.5f*step)/target.width, 0));
                var value = Row(sample)[0].r / gain;
                Require(value > .25f && value < .75f, $"Fractional mip filtering failed at {value}.");
                Debug.Log($"RIVER FILTER level=0.5 fraction={value}");
            }
            finally { RenderTexture.active = previous; RenderTexture.ReleaseTemporary(sample); }
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void VerifyProjectedView()
        {
            // Basin reflection, oblique row 2 and view column 1. The products
            // rounded separately yield the adjacent lower float on ARM64.
            var projection = Matrix4x4.identity;
            projection.SetRow(2, new Vector4(0, -1.94651389f, -.692078829f, -1906.66797f));
            var view = Matrix4x4.identity;
            view.SetColumn(1, new Vector4(0, -.754709601f, -.656059086f, 0));
            static float Round(double n) => BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits((float)n));
            float early = Round((double)projection.m21 * view.m11) + Round((double)projection.m22 * view.m21);
            Require(BitConverter.SingleToInt32Bits(early) == 0x3ff6280d, "Lost projection rounding control.");
            Matrix4x4 result = RiverMirror.ProjectedView(projection, view);
            Require(BitConverter.SingleToInt32Bits(result.m21) == 0x3ff6280e &&
                result.m11 == view.m11 && result.m22 == projection.m22 && result.m23 == projection.m23 &&
                result.m33 == 1, "Reflected view lost precision or changed composition order.");
        }

        // One isolated -batchmode -force-metal -executeMethod for the joined
        // revision. Leave packed HDR and the live Rescue collapse to their controls.
        public static void VerifyTargetLifetimes()
        {
            VerifyProjectedView();
            VerifyDeferredTargets();
            VerifyPrecreatedTarget();
            ValleyCompositeTests.VerifyGraphics();
            Debug.Log("PASS river and public survey target lifetimes.");
        }

        // The mirror must not attenuate a second eye-to-river segment. Exercise
        // both prepared lenses and the production HLSL on Metal. A captured
        // player still has to verify the material, visibility and final blend.
        private static void VerifyReflectedAir(Camera command,Camera close,RiverMirror companion)
        {
            var probe = UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/Editor/RiverAirTest.compute");
            if (!probe || !probe.HasKernel("Probe")) throw new InvalidOperationException("Missing reflected air probe.");
            int kernel = probe.FindKernel("Probe");
            using var sample = new ComputeBuffer(1,2*sizeof(float));
            var result = new Vector2[1];
            probe.SetBuffer(kernel,"_AirSample",sample);
            int id = RiverMirror.AirBinding.Id;
            var previous = Shader.GetGlobalVector(id);
            var eye = Shader.GetGlobalVector("_RiverEyeA");
            var texture = Shader.GetGlobalTexture("_RiverViewA");
            var projection = Shader.GetGlobalMatrix("_RiverProjectionA");
            var survey = new GameObject("Survey camera at reflected eye").AddComponent<Camera>();
            survey.enabled = false;
            using var primary = new RiverMirror(command,"A",wideRiver:true);
            var air = new RiverMirror.AirBinding(primary,companion);
            // Independently convert the surveyed millimetres. A stale Unity
            // constant would otherwise change the mirror and its own oracle.
            const float plane = RidgeCoast.Water / 1000f;
            void Bound(Camera? camera)
            {
                Vector4 expected = Vector4.zero;
                if (camera != null)
                {
                    Vector3 p = camera.transform.position;
                    expected = new Vector4(p.x,p.y,p.z,plane);
                }
                Require(Shader.GetGlobalVector(id).Equals(expected),"Wrong mirror camera or water plane.");
            }
            float Column(Camera camera,Vector3 hit,bool reflected)
            {
                Vector3 p = camera.transform.position;
                probe.SetVector(id,Shader.GetGlobalVector(id));
                probe.SetVector("_AirEye",p);
                probe.SetVector("_AirHit",hit);
                probe.Dispatch(kernel,1,1,1);
                sample.GetData(result);
                // Intersect a ray from the hit toward the virtual lens, then
                // measure to the intersection independently of the shader.
                Vector3 first = p;
                if (reflected)
                {
                    var ray = new Ray(hit,p-hit);
                    if (hit.y <= plane) first = hit;
                    else if (new Plane(Vector3.up,-plane).Raycast(ray,out float t)) first = ray.GetPoint(t);
                    else throw new InvalidOperationException("Expected a reflected ray crossing.");
                }
                float expected = Vector3.Distance(hit,first);
                Require(Mathf.Abs(result[0].x-expected) <= .0001f + expected*2e-6f &&
                    Mathf.Abs(result[0].y-Mathf.Max(0,first.y)) < .0001f,
                    $"Wrong air segment. Expected {expected} m from {first.y}, got {result[0]}.");
                return result[0].x;
            }
            try
            {
                Shader.SetGlobalVector(id,Vector4.zero);
                command.transform.position = new Vector3(1,plane+18,-45);
                command.transform.LookAt(Vector3.up*plane);
                command.cullingMask &= ViewRig.ViewerMask(true);
                command.enabled = true;
                primary.Prepare(WaterAt(Vector3.up * ValleyFall.Water));
                Camera a = primary.Lens, b = companion.Lens;
                survey.transform.position = a.transform.position;
                Vector3 shore = new Vector3(0,plane,80), summit = new Vector3(4,plane+12,120);
                air.Begin(command);
                Bound(null);
                Column(command,shore,false);
                air.End(command);
                air.Begin(a);
                Bound(a);
                Require(Column(a,shore,true) == 0,"A contact reflected through air twice.");
                Column(a,shore-Vector3.up*.01f,true);
                Column(a,summit,true);
                Column(a,new Vector3(0,plane+1f/1024,3500),true);
                Column(a,new Vector3(0,a.transform.position.y,100),true);
                Column(b,summit,false); // A stale origin must not clip B.
                air.Begin(b);
                Bound(b);
                Column(b,summit,true);
                air.End(b);
                Bound(a);
                try
                {
                    air.Begin(survey);
                    try
                    {
                        Bound(null);
                        Require(Column(survey,shore,false) > 100,"Missing full-distance omission control.");
                        throw new OperationCanceledException("Injected survey failure.");
                    }
                    finally { air.End(survey); }
                }
                catch (OperationCanceledException) { Bound(a); }
                air.Begin(survey);
                command.transform.position += Vector3.right;
                air.End(survey);
                Bound(null); // Stale viewer after a nested capture.
                air.End(a);
                primary.Prepare(WaterAt(Vector3.up * ValleyFall.Water));
                air.Begin(a);
                Bound(a);
                air.Clear(); // Aborted callback sequence or scene retirement.
                Bound(null);
                close.enabled = false;
                air.Begin(b);
                Bound(null);
                air.End(b);
                close.enabled = true;
                using (var replacement = new RiverMirror(close,"B",wideRiver:true))
                {
                    replacement.Prepare(WaterAt(Vector3.up * ValleyFall.Water));
                    air.Begin(b);
                    Bound(null); // Same eye, different owner of the published return.
                    air.End(b);
                }
                companion.Prepare(WaterAt(Vector3.up * ValleyFall.Water));
                air.Begin(b);
                Bound(b);
                air.End(b);
                Bound(null);
                Debug.Log("PASS mirrored air paths, stale ownership, nested survey and restoration.");
            }
            finally
            {
                air.Clear();
                command.enabled = false;
                close.enabled = true;
                Object.DestroyImmediate(survey.gameObject);
                Shader.SetGlobalVector(id,previous);
                Shader.SetGlobalVector("_RiverEyeA",eye);
                Shader.SetGlobalTexture("_RiverViewA",texture);
                Shader.SetGlobalMatrix("_RiverProjectionA",projection);
            }
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test, NUnit.Framework.Explicit("Requires offscreen Metal")]
#endif
        public static void VerifyDeferredTargets()
        {
            RequireMetal();
            var inset = ViewRig.CreateInset();
            var root = new GameObject("Inactive river lens");
            var lens = root.AddComponent<Camera>();
            var command = new GameObject("Command lens").AddComponent<Camera>();
            command.enabled = false;
            int eye = Shader.PropertyToID("_RiverEyeB"), view = Shader.PropertyToID("_RiverViewB");
            int projection = Shader.PropertyToID("_RiverProjectionB");
            int wake = Shader.PropertyToID("_ValleyWake"), active = Shader.PropertyToID("_ValleyWakeOn");
            var oldEye = Shader.GetGlobalVector(eye);
            var oldView = Shader.GetGlobalTexture(view);
            var oldProjection = Shader.GetGlobalMatrix(projection);
            var oldWake = Shader.GetGlobalTexture(wake);
            float oldActive = Shader.GetGlobalFloat(active);
            int Live(string prefix) => Array.FindAll(Resources.FindObjectsOfTypeAll<RenderTexture>(),
                t => t.name.StartsWith(prefix, StringComparison.Ordinal) && t.IsCreated()).Length;
            try
            {
                ViewRig.PrepareInset(command, lens, inset, true, false, false);
                Require(!lens.enabled && lens.targetTexture == null && !inset.IsCreated(),
                    "An inactive Ridge feed was allocated.");
                ViewRig.PrepareInset(command, lens, inset, true, true, false);
                Require(lens.targetTexture == inset && command.targetTexture == null && inset.IsCreated(),
                    "First follow failed to prepare its feed.");
                ViewRig.PrepareInset(command, lens, inset, true, true, true);
                Require(command.targetTexture == inset && lens.targetTexture == null,
                    "Swapping views retained a second feed writer.");
                ViewRig.PrepareInset(command, lens, inset, true, false, false);
                Require(command.targetTexture == null && lens.targetTexture == null,
                    "The retired feed retained a writer.");
                inset.Release();
                ViewRig.PrepareInset(command, lens, inset, false, false, false);
                Require(lens.targetTexture == inset && inset.IsCreated(),
                    "Rescue no longer primes its feed.");
                lens.targetTexture = null;

                using (var rescue = new RiverMirror(lens, "B"))
                    Require(rescue.Lens.targetTexture != null, "Rescue lost its companion mirror.");
                using (var primary = new RiverMirror(command, "A", wideRiver: true))
                    Require(primary.Lens.targetTexture != null, "The adaptive controller lost mirror A before first use.");
                int companions = Live("Reflected radiance B");
                using (var mirror = new RiverMirror(lens, "B", wideRiver: true))
                {
                    mirror.Prepare(WaterAt(Vector3.up * ValleyFall.Water));
                    Require(!mirror.Lens.enabled && mirror.Lens.targetTexture == null &&
                        Live("Reflected radiance B") == companions, "An inactive Ridge mirror was bound or allocated.");
                    lens.transform.position = new Vector3(0, 5, -8);
                    lens.transform.LookAt(Vector3.up * ValleyFall.Water);
                    lens.cullingMask &= ViewRig.ViewerMask(true) & ~(1 << 4);
                    lens.enabled = true;
                    mirror.Prepare(WaterAt(Vector3.up * ValleyFall.Water));
                    Require(!mirror.WaterInView && mirror.Lens.targetTexture == null &&
                        Live("Reflected radiance B") == companions, "A dry lens acquired a reflection.");
                    lens.cullingMask |= 1 << 4;
                    mirror.Prepare(WaterAt(Vector3.up * ValleyFall.Water));
                    var target = mirror.Lens.targetTexture ?? throw new InvalidOperationException("No mirror target at first use.");
                    Require(mirror.Lens.enabled && target.IsCreated() && Shader.GetGlobalTexture(view) == target,
                        "First use failed to bind the reflected target.");
                    // A lens looking down the old channel must go dry when
                    // the survey moves. A detached inlet outside that box
                    // must restore the same target without leaking a stale
                    // binding into the public survey in between.
                    var empty = new RiverMirror.Footprint();
                    var offset = new Vector3(360,0,1070);
                    var inlet = WaterAt(offset + Vector3.up * ValleyFall.Water);
                    mirror.Prepare(empty,inlet);
                    Require(!mirror.WaterInView && !mirror.Lens.enabled &&
                        Shader.GetGlobalTexture(view) == null && Shader.GetGlobalVector(eye) == Vector4.zero &&
                        Shader.GetGlobalMatrix(projection) == Matrix4x4.zero, "Dry survey exposed a retired reflection.");
                    var start = lens.transform.position;
                    lens.transform.position = start + offset;
                    mirror.Prepare(empty,inlet,deferBinding:true);
                    Require(mirror.Lens.enabled && mirror.WaterInView && Shader.GetGlobalTexture(view) == null &&
                        Shader.GetGlobalVector(eye) == Vector4.zero, "Probe inherited a viewer reflection.");
                    mirror.Publish();
                    Require(Shader.GetGlobalTexture(view) == target && Shader.GetGlobalVector(eye).w == 1,
                        "Detached surveyed inlet did not restore the mirror.");
                    inlet.Clear();
                    mirror.Prepare(empty,inlet);
                    Require(!mirror.Lens.enabled && !mirror.WaterInView, "Previous survey footprint survived its release.");
                    lens.transform.position = start;
                    mirror.Prepare(WaterAt(Vector3.up * ValleyFall.Water));
                    VerifyReflectedAir(command,lens,mirror);
                    Matrix4x4 published = Shader.GetGlobalMatrix(projection);
                    Matrix4x4 expected = RiverMirror.ProjectedView(mirror.Lens.projectionMatrix, mirror.Lens.worldToCameraMatrix);
                    for (int i = 0; i < 16; ++i)
                        Require(BitConverter.SingleToInt32Bits(published[i]) == BitConverter.SingleToInt32Bits(expected[i]),
                            $"Published river projection differs from the reflected lens at index {i}.");
                    Require(mirror.Lens.GetUniversalAdditionalCameraData().renderShadows &&
                        (mirror.Lens.cullingMask & (1 << RiverMirror.Return)) != 0 &&
                        (mirror.Lens.cullingMask & ((1 << RiverMirror.Landscape) | (1 << 4) | (1 << 5) |
                                                   (1 << RidgePlanting.SurveyLayer))) == 0,
                        "Mirror shadows, terrain or exclusion layers changed.");
                    mirror.Prepare(WaterAt(Vector3.up * ValleyFall.Water));
                    Require(mirror.Lens.targetTexture == target, "The next pass replaced its target.");
                    mirror.Lens.targetTexture = null;
                    target.Release();
                    target.width = 960;
                    target.height = 540;
                    mirror.Prepare(WaterAt(Vector3.up * ValleyFall.Water));
                    Require(mirror.Lens.targetTexture == target && target.IsCreated() && target.mipmapCount == 10 &&
                        Shader.GetGlobalTexture(view) == target, "The resized target was not restored.");
                    lens.enabled = false;
                }
                Require(Shader.GetGlobalTexture(view) == null && Shader.GetGlobalVector(eye) == Vector4.zero &&
                    Shader.GetGlobalMatrix(projection) == Matrix4x4.zero, "A retired reflection remained published.");
                lens.enabled = true;
                using (var replacement = new RiverMirror(lens, "B", wideRiver: true))
                {
                    using (var previous = new RiverMirror(lens, "B", wideRiver: true))
                    {
                        previous.Prepare(WaterAt(Vector3.up * ValleyFall.Water));
                        replacement.Prepare(WaterAt(Vector3.up * ValleyFall.Water));
                    }
                    Require(Shader.GetGlobalTexture(view) == replacement.Lens.targetTexture &&
                        Shader.GetGlobalVector(eye).w == 1, "Late unload invalidated the replacement mirror.");
                }
                lens.enabled = false;

                Require(Live("Reflected radiance B") == companions, "Unloaded mirror storage is still live.");
                int before = Live("Meridian wake ");
                using (var waves = new ValleyWaves(Texture2D.blackTexture, prepare: false))
                {
                    var flat = Shader.GetGlobalTexture(wake);
                    Require(flat && flat.width == 1 && flat.height == 1 && Shader.GetGlobalFloat(active) == 0,
                        "The first frame needs a bound, inactive wake.");
                    waves.Present(-1);
                    Require(Live("Meridian wake ") == before && Shader.GetGlobalTexture(wake) == flat,
                        "An inactive collapse initialized its solver.");
                }
                Require(Shader.GetGlobalTexture(wake) == null && Shader.GetGlobalFloat(active) == 0,
                    "A retired wake remained bound.");
                var retired = new ValleyWaves(Texture2D.blackTexture, prepare: false);
                using (var replacement = new ValleyWaves(Texture2D.blackTexture, prepare: false))
                {
                    var flat = Shader.GetGlobalTexture(wake);
                    retired.Dispose();
                    Require(flat && Shader.GetGlobalTexture(wake) == flat && Live("Meridian wake ") == before,
                        "Late unload invalidated the replacement wake.");
                }
                Debug.Log("PASS deferred river targets, mirror resize, replacement and unload.");
            }
            finally
            {
                Shader.SetGlobalVector(eye, oldEye);
                Shader.SetGlobalTexture(view, oldView);
                Shader.SetGlobalMatrix(projection, oldProjection);
                Shader.SetGlobalTexture(wake, oldWake);
                Shader.SetGlobalFloat(active, oldActive);
                command.targetTexture = lens.targetTexture = null;
                Object.DestroyImmediate(command.gameObject);
                inset.Release();
                Object.DestroyImmediate(inset);
                Object.DestroyImmediate(root);
            }
        }

        // Exercise the reference independently of packed format availability.
#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test, NUnit.Framework.Explicit("Requires offscreen Metal")]
#endif
        public static void VerifyPrecreatedTarget()
        {
            RequireMetal();
            var target = RiverMirror.Target("precreated", false);
            var state = new RiverMirror.TargetState();
            int reports = 0;
            string last = "";
            void Record(string message, string stack, LogType type)
            {
                if (!message.StartsWith("RIVER TARGET Reflected radiance precreated ", StringComparison.Ordinal)) return;
                reports++;
                last = message;
            }
            Application.logMessageReceived += Record;
            try
            {
                foreach (int width in new[] {1280, 960})
                {
                    target.Release();
                    target.width = width;
                    target.height = width * 9 / 16;
                    Require(target.Create(), "Could not precreate the mirror.");
                    Fill(target, _ => new Color(5, 2, 4));
                    int before = reports;
                    state.Ensure(target, false);
                    state.Ensure(target, false);
                    Require(reports == before + 1 && last.Contains($"packed=False format=R16G16B16A16_SFloat size={width}x{width*9/16} "),
                        "Existing mirror was not measured exactly once at its effective size.");
                    Require(Row(target)[0].r == 5, "Checking an existing mirror discarded its contents.");
                }
                // Same object and dimensions, wrong format. A size-only cache would accept it.
                target.Release();
                target.graphicsFormat = GraphicsFormat.R8G8B8A8_UNorm;
                Require(target.Create(), "Could not create the substituted mirror.");
                bool rejected = false;
                try { state.Ensure(target, false); }
                catch (InvalidOperationException) { rejected = true; }
                Require(rejected && reports == 2 && target.IsCreated(), "Substituted mirror passed or was reallocated.");
            }
            finally
            {
                Application.logMessageReceived -= Record;
                target.Release();
                Object.DestroyImmediate(target);
            }
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test, NUnit.Framework.Explicit("Requires offscreen Metal")]
#endif
        public static void Verify()
        {
            RequireMetal();
            var depth = VerifyReferenceTarget();
            if (!CheckPackedCapability())
            {
                Debug.Log("RIVER VERIFY packed rendering unavailable: production target refused admission.");
                return;
            }
            VerifyTarget(true, depth);
            Debug.Log("RIVER VERIFY passed control, packed, mip refresh, recovery and stale-mip rejection.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test, NUnit.Framework.Explicit("Requires offscreen Metal")]
#endif
        public static void VerifyReference()
        {
            RequireMetal();
            VerifyReferenceTarget();
        }

        private static GraphicsFormat VerifyReferenceTarget()
        {
            var depth = VerifyTarget(false, GraphicsFormat.None);
            Debug.Log("RIVER VERIFY reference passed FP16 range, resize, mip refresh and fractional filtering.");
            return depth;
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test, NUnit.Framework.Explicit("Requires offscreen Metal")]
#endif
        public static void VerifyPackedCapability()
        {
            RequireMetal();
            CheckPackedCapability();
        }

        private static bool CheckPackedCapability()
        {
            const GraphicsFormat format = GraphicsFormat.B10G11R11_UFloatPack32;
            const GraphicsFormatUsage required = GraphicsFormatUsage.Render | GraphicsFormatUsage.Sample |
                GraphicsFormatUsage.Linear | GraphicsFormatUsage.Blend;
            var missing = GraphicsFormatUsage.None;
            foreach (var usage in new[] { GraphicsFormatUsage.Render, GraphicsFormatUsage.Sample,
                                           GraphicsFormatUsage.Linear, GraphicsFormatUsage.Blend })
                if (!SystemInfo.IsFormatSupported(format, usage)) missing |= usage;
            bool combined = SystemInfo.IsFormatSupported(format, required);
            bool admitted = missing == GraphicsFormatUsage.None && combined;

            RenderTexture? target = null;
            try
            {
                target = RiverMirror.Target("capability", true);
                Require(admitted && target.graphicsFormat == format && !target.IsCreated(),
                    "Packed capability guard accepted unsupported or substituted storage.");
                Debug.Log("RIVER PACKED CAPABILITY admitted the exact uncreated format.");
                return true;
            }
            catch (NotSupportedException refusal) when (!admitted)
            {
                Require(refusal.Message == $"River comparison disqualified {format}: missing={missing}, combined={combined}.",
                    "Packed capability guard refused for a different reason.");
                Debug.Log($"RIVER PACKED CAPABILITY refused {format}: missing={missing}, combined={combined}.");
                return false;
            }
            finally
            {
                if (target != null) { target.Release(); Object.DestroyImmediate(target); }
            }
        }

        private static GraphicsFormat VerifyTarget(bool packed, GraphicsFormat depth)
        {
            var target = RiverMirror.Target("test", packed);
            var state = new RiverMirror.TargetState();
            try
            {
                Require(target.width == 1280 && target.height == 720 && !target.IsCreated(), "Changed initial size or lifetime.");
                int gain = 1;
                foreach (int width in new[] {1280, 1120, 960, 1280})
                {
                    target.Release();
                    target.width = width;
                    target.height = width * 9 / 16;
                    state.Ensure(target, packed);
                    if (depth == GraphicsFormat.None) depth = target.depthStencilFormat;
                    Require(target.depthStencilFormat == depth && depth != GraphicsFormat.None &&
                        target.antiAliasing == 1 && !target.sRGB && target.wrapMode == TextureWrapMode.Clamp &&
                        target.filterMode == FilterMode.Trilinear && target.useMipMap && target.autoGenerateMips &&
                        target.mipmapCount == (width < 1024 ? 10 : 11) && target.graphicsFormat ==
                        (packed ? GraphicsFormat.B10G11R11_UFloatPack32 : GraphicsFormat.R16G16B16A16_SFloat),
                        "River descriptor changed on resize.");
                    CheckRange(target, packed);
                    CheckMips(target, gain);
                    gain *= 2;
                }
                target.Release();
                target.autoGenerateMips = false;
                try { state.Ensure(target, packed); }
                catch (InvalidOperationException refusal) when (!target.IsCreated() &&
                    refusal.Message.StartsWith("Invalid river target ", StringComparison.Ordinal))
                {
                    return depth;
                }
                throw new InvalidOperationException("River mirror accepted stale mips.");
            }
            finally { target.Release(); Object.DestroyImmediate(target); }
        }
    }
}
