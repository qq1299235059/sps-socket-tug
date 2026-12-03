using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using nadena.dev.ndmf;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using com.vrcfury.api;

namespace Vrc.SpsSocketTug.Editor.Tests
{
    /// <summary>
    /// 视觉验收：搭一个「带洞的球壳」当作 Socket 周围皮肤，走真实 NDMF 构建（路径 B），
    /// 然后把烘焙出的形态键手动拉到 100%（等于运行时拔到最大），
    /// 用一台固定在场景里的相机渲染 before / after 两张 PNG 到
    /// <c>Assets/SpsSocketTug_Demo/</c>。
    ///
    /// 用途：在没有头显、也不想上传 Avatar 的情况下，用肉眼确认
    ///  · 拉伸是不是平滑的漏斗（而不是几个折面）；
    ///  · 洞口唇缘有没有被收口贴住；
    ///  · 边缘（遮罩外）有没有被误带动、有没有裂缝。
    /// </summary>
    internal static class SpsTugVisualRenderTest
    {
        private const string AvatarName = "__SpsTug_Visual_Avatar";
        private const string OutputFolder = "Assets/SpsSocketTug_Demo";
        private const string ReportPrefix = "[SPS Socket Tug][VisualRender]";
        private const int ImageSize = 768;

#if SPS_TUG_DEV_MENU
        [MenuItem("Tools/SPS Socket Tug/开发者测试 (Dev)/Render Visual Preview (before/after)", priority = 210)]
#endif
        public static void RunFromMenu()
        {
            var ok = Run(out var report);
            if (ok) Debug.Log(ReportPrefix + " PASS\n" + report);
            else Debug.LogError(ReportPrefix + " FAIL\n" + report);
            EditorUtility.DisplayDialog("SPS Socket Tug",
                ok ? "视觉预览已渲染到 Assets/SpsSocketTug_Demo/，详见 Console。" : "视觉预览渲染失败，详见 Console。", "OK");
        }

        public static bool RunStrict()
        {
            if (Run(out var report))
            {
                Debug.Log(ReportPrefix + " PASS\n" + report);
                return true;
            }

            Debug.LogError(ReportPrefix + " FAIL\n" + report);
            throw new InvalidOperationException("Visual render test failed:\n" + report);
        }

        public static bool Run(out string report)
        {
            var sb = new StringBuilder();
            var failures = new List<string>();
            GameObject root = null;
            Texture2D mask = null;
            Light light = null;
            GameObject cameraGo = null;

            try
            {
                EnsureFolder();

                // ---- 1. 合成 Avatar：带洞球壳 + Socket + 组件（路径 B）----
                // 放到离用户场景很远的地方，避免渲染到用户自己的 Avatar/道具
                root = new GameObject(AvatarName);
                root.transform.position = new Vector3(1000f, 0f, 0f);
                root.AddComponent<VRCAvatarDescriptor>();

                var bodyGo = new GameObject("Body");
                bodyGo.transform.SetParent(root.transform, false);
                var smr = bodyGo.AddComponent<SkinnedMeshRenderer>();
                var mesh = BuildHoleSphere(0.06f, 35f, 96, 64, out var rimRadius);
                smr.sharedMesh = mesh;
                smr.sharedMaterials = new[] { new Material(Shader.Find("Standard")) { name = "SkinMat" } };
                smr.localBounds = new Bounds(Vector3.zero, Vector3.one * 0.4f);
                smr.rootBone = bodyGo.transform;
                smr.bones = new Transform[0];

                sb.AppendLine($"mesh verts={mesh.vertexCount} subs={mesh.subMeshCount} rimRadius={rimRadius:F4}");

                var rimY = Mathf.Sqrt(Mathf.Max(0f, 0.06f * 0.06f - rimRadius * rimRadius));
                var socketGo = new GameObject("SPS Socket");
                socketGo.transform.SetParent(root.transform, false);
                socketGo.transform.localPosition = new Vector3(0f, rimY, 0f);
                // 让 Socket 的 +Z（= 拔出外向轴）指向世界 +Y
                socketGo.transform.localRotation = Quaternion.Euler(-90f, 0f, 0f);
                FuryComponents.CreateSocket(socketGo);

                mask = BuildMask(256);

                var tugGo = new GameObject("SPS Socket Tug");
                tugGo.transform.SetParent(root.transform, false);
                var tug = tugGo.AddComponent<Vrc.SpsSocketTug.SpsSocketTugComponent>();
                tug.targetSpsSocket = socketGo;
                tug.targetMesh = smr;
                tug.stretchMask = mask;
                tug.maskChannelMode = Vrc.SpsSocketTug.SpsTugMaskChannelMode.FourChannelRGBA;
                tug.backendMode = Vrc.SpsSocketTug.SpsTugBackendMode.BuildTimeSubdivBlendShape;
                tug.geometry.autoDetectAxisPolarity = false;
                tug.geometry.maxPullDistance = 0.035f;
                tug.geometry.pullStartDepth = -0.010f;
                tug.geometry.rimPinchStrength = 0.9f;
                tug.tessellation.buildTimeSubdivLevels = 0; // 球壳本身足够密，避免把测试时间花在细分上

                AvatarProcessor.ProcessAvatar(root);

                var baked = smr.sharedMesh;
                var shapeNames = new List<string>();
                for (var i = 0; i < baked.blendShapeCount; i++) shapeNames.Add(baked.GetBlendShapeName(i));
                var pullShape = shapeNames.FirstOrDefault(n => n.Contains("SPS_Tug_Auto_Pull"));
                if (pullShape == null)
                {
                    failures.Add("没有烘焙出 SPS_Tug_Auto_Pull 形态键");
                }

                var shapeIndex = pullShape != null ? baked.GetBlendShapeIndex(pullShape) : -1;
                sb.AppendLine($"shape='{pullShape}' index={shapeIndex} frames={(shapeIndex >= 0 ? baked.GetBlendShapeFrameCount(shapeIndex) : 0)}");

                // ---- 2. 布置灯光与相机 ----
                var lightGo = new GameObject("__SpsTug_Light");
                light = lightGo.AddComponent<Light>();
                light.type = LightType.Directional;
                light.intensity = 1.1f;
                light.color = new Color(1f, 0.97f, 0.92f);
                lightGo.transform.rotation = Quaternion.Euler(35f, 140f, 0f);

                cameraGo = new GameObject("__SpsTug_Camera");
                var camera = cameraGo.AddComponent<Camera>();
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(0.09f, 0.10f, 0.12f);
                camera.fieldOfView = 32f;
                camera.nearClipPlane = 0.01f;
                camera.farClipPlane = 2f;
                var origin = root.transform.position;
                cameraGo.transform.position = origin + new Vector3(0.19f, 0.12f, 0.20f);
                cameraGo.transform.LookAt(origin + new Vector3(0f, rimY * 0.75f, 0f));

                // ---- 3. 渲染 before / after ----
                smr.SetBlendShapeWeight(Mathf.Max(0, shapeIndex), 0f);
                var beforePath = Path.Combine(OutputFolder, "visual_before.png");
                RenderTo(camera, beforePath);
                sb.AppendLine("before=" + beforePath);

                if (shapeIndex >= 0)
                {
                    smr.SetBlendShapeWeight(shapeIndex, 100f);
                    var afterPath = Path.Combine(OutputFolder, "visual_after.png");
                    RenderTo(camera, afterPath);
                    sb.AppendLine("after=" + afterPath);

                    if (!File.Exists(afterPath)) failures.Add("after 图没有生成");
                }

                // ---- 4. 断言：形变确实改变了包围盒 ----
                if (shapeIndex >= 0)
                {
                    var boundsBefore = ComputeBounds(baked, shapeIndex, 0f);
                    var boundsAfter = ComputeBounds(baked, shapeIndex, 100f);
                    sb.AppendLine($"boundsY {boundsBefore.max.y:F4} -> {boundsAfter.max.y:F4}");
                    if (boundsAfter.max.y <= boundsBefore.max.y + 1e-4f)
                    {
                        failures.Add("形态键拉满后包围盒没有向上扩张，形变可能没生效");
                    }
                }
            }
            catch (Exception e)
            {
                failures.Add("异常：" + e.GetType().Name + ": " + e.Message + "\n" + e.StackTrace);
            }
            finally
            {
                if (root != null) UnityEngine.Object.DestroyImmediate(root);
                if (mask != null) UnityEngine.Object.DestroyImmediate(mask);
                if (light != null) UnityEngine.Object.DestroyImmediate(light.gameObject);
                if (cameraGo != null) UnityEngine.Object.DestroyImmediate(cameraGo);
                AssetDatabase.Refresh();
            }

            sb.AppendLine(failures.Count == 0 ? "RESULT: PASS" : "RESULT: FAIL (" + failures.Count + ")");
            foreach (var f in failures) sb.AppendLine("  - " + f);
            report = sb.ToString();
            return failures.Count == 0;
        }

        // ------------------------------------------------------------------
        // 渲染
        // ------------------------------------------------------------------
        private static void RenderTo(Camera camera, string assetPath)
        {
            var rt = RenderTexture.GetTemporary(ImageSize, ImageSize, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var previous = camera.targetTexture;
            var previousActive = RenderTexture.active;

            try
            {
                camera.targetTexture = rt;
                camera.Render();

                RenderTexture.active = rt;
                var tex = new Texture2D(ImageSize, ImageSize, TextureFormat.RGB24, false, false);
                tex.ReadPixels(new Rect(0, 0, ImageSize, ImageSize), 0, 0, false);
                tex.Apply(false, false);

                var png = tex.EncodeToPNG();
                var fullPath = Path.Combine(Directory.GetParent(Application.dataPath).FullName,
                    assetPath.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(fullPath));
                File.WriteAllBytes(fullPath, png);

                UnityEngine.Object.DestroyImmediate(tex);
            }
            finally
            {
                camera.targetTexture = previous;
                RenderTexture.active = previousActive;
                RenderTexture.ReleaseTemporary(rt);
            }
        }

        private static void EnsureFolder()
        {
            if (!AssetDatabase.IsValidFolder(OutputFolder))
            {
                AssetDatabase.CreateFolder("Assets", Path.GetFileName(OutputFolder));
            }
        }

        // ------------------------------------------------------------------
        // 几何：带圆洞的球壳（洞在 +Y 极）
        // ------------------------------------------------------------------
        private static Mesh BuildHoleSphere(float radius, float holeAngleDeg, int phiCount, int thetaCount, out float rimRadius)
        {
            var holeAngle = holeAngleDeg * Mathf.Deg2Rad;
            rimRadius = radius * Mathf.Sin(holeAngle);

            var vertices = new List<Vector3>();
            var normals = new List<Vector3>();
            var tangents = new List<Vector4>();
            var uvs = new List<Vector2>();
            var triangles = new List<int>();

            for (var t = 0; t <= thetaCount; t++)
            {
                var theta = Mathf.Lerp(holeAngle, Mathf.PI, (float)t / thetaCount);
                var v = (float)t / thetaCount;
                for (var p = 0; p <= phiCount; p++)
                {
                    var phi = Mathf.PI * 2f * p / phiCount;
                    var u = (float)p / phiCount;

                    var sinTheta = Mathf.Sin(theta);
                    var dir = new Vector3(sinTheta * Mathf.Cos(phi), Mathf.Cos(theta), sinTheta * Mathf.Sin(phi));
                    vertices.Add(dir * radius);
                    normals.Add(dir);

                    var tangentDir = new Vector3(-Mathf.Sin(phi), 0f, Mathf.Cos(phi));
                    tangents.Add(new Vector4(tangentDir.x, tangentDir.y, tangentDir.z, -1f));
                    uvs.Add(new Vector2(u, v));
                }
            }

            var stride = phiCount + 1;
            for (var t = 0; t < thetaCount; t++)
            {
                for (var p = 0; p < phiCount; p++)
                {
                    var i0 = t * stride + p;
                    var i1 = i0 + 1;
                    var i2 = i0 + stride;
                    var i3 = i2 + 1;
                    triangles.Add(i0); triangles.Add(i2); triangles.Add(i1);
                    triangles.Add(i1); triangles.Add(i2); triangles.Add(i3);
                }
            }

            var mesh = new Mesh { name = "HoleSphere" };
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetTangents(tangents);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>
        /// 遮罩：v 轴从洞口（v=0）到球底（v=1）。
        ///  · R（牵引）：洞口为 1，向 v=0.38 平滑衰减到 0
        ///  · G（唇缘收束）：只在 v≈0 的一小圈
        ///  · B（细分）：比 R 略宽
        ///  · A（刚度）：0.5
        /// </summary>
        private static Texture2D BuildMask(int size)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false, true) { name = "VisualMask" };
            var pixels = new Color[size * size];
            for (var y = 0; y < size; y++)
            {
                var v = (y + 0.5f) / size;
                var pull = 1f - SmoothStep(0f, 0.38f, v);
                var pinch = 1f - SmoothStep(0f, 0.13f, v);
                var tess = 1f - SmoothStep(0f, 0.55f, v);
                for (var x = 0; x < size; x++)
                {
                    pixels[y * size + x] = new Color(pull, pinch, tess, 0.5f);
                }
            }

            tex.SetPixels(pixels);
            tex.Apply(false, false);
            return tex;
        }

        private static float SmoothStep(float edge0, float edge1, float x)
        {
            var t = Mathf.Clamp01((x - edge0) / Mathf.Max(1e-6f, edge1 - edge0));
            return t * t * (3f - 2f * t);
        }

        private static Bounds ComputeBounds(Mesh mesh, int shapeIndex, float weight)
        {
            var bounds = new Bounds(mesh.vertices[0], Vector3.zero);
            var vertices = mesh.vertices;
            var frames = mesh.GetBlendShapeFrameCount(shapeIndex);

            var delta = new Vector3[mesh.vertexCount];
            var normals = new Vector3[mesh.vertexCount];
            var tangents = new Vector3[mesh.vertexCount];
            // 取最接近目标权重的帧，用它做近似包围盒
            var frame = Mathf.Clamp(Mathf.RoundToInt(weight / 100f * (frames - 1)), 0, frames - 1);
            if (weight <= 0f)
            {
                for (var i = 0; i < vertices.Length; i++) bounds.Encapsulate(vertices[i]);
                return bounds;
            }

            mesh.GetBlendShapeFrameVertices(shapeIndex, frame, delta, normals, tangents);
            for (var i = 0; i < vertices.Length; i++)
            {
                bounds.Encapsulate(vertices[i] + delta[i]);
            }

            return bounds;
        }
    }
}
