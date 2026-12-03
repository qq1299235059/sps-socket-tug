using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using nadena.dev.ndmf;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using com.vrcfury.api;
using Vrc.SpsSocketTug.Editor.Backends.PathA;

namespace Vrc.SpsSocketTug.Editor.Tests
{
    /// <summary>
    /// 遮罩持久化自检（路径 A）：
    /// 派生材质引用的 <c>_StretchMaskTex</c> 必须是**已持久化**的内部线性贴图资产，
    /// 否则 NDMF 序列化裁剪/延迟加载时就会变成空贴图 —— 表现是「完全不形变」且没有任何报错。
    /// 同时校验贴图格式（RGBA32 / 线性 / 无 Mipmap），避免 sRGB 与压缩带来的色块。
    /// </summary>
    internal static class SpsTugMaskDurabilityTest
    {
        private const string AvatarName = "__SpsTug_MaskDurability_Avatar";
        private const string ReportPrefix = "[SPS Socket Tug][MaskDurability]";

#if SPS_TUG_DEV_MENU
        [MenuItem("Tools/SPS Socket Tug/开发者测试 (Dev)/Run Mask Durability Test", priority = 207)]
#endif
        public static void RunFromMenu()
        {
            var ok = Run(out var report);
            if (ok) Debug.Log(ReportPrefix + " PASS\n" + report);
            else Debug.LogError(ReportPrefix + " FAIL\n" + report);
            EditorUtility.DisplayDialog("SPS Socket Tug",
                ok ? "遮罩持久化自检通过，详见 Console。" : "遮罩持久化自检失败，详见 Console。", "OK");
        }

        public static bool RunStrict()
        {
            if (Run(out var report))
            {
                Debug.Log(ReportPrefix + " PASS\n" + report);
                return true;
            }

            Debug.LogError(ReportPrefix + " FAIL\n" + report);
            throw new InvalidOperationException("Mask durability test failed:\n" + report);
        }

        public static void RunBatchCli()
        {
            bool ok;
            string report;
            try
            {
                ok = Run(out report);
            }
            catch (Exception e)
            {
                ok = false;
                report = "EXCEPTION: " + e;
            }

            if (ok) Debug.Log(ReportPrefix + " PASS\n" + report);
            else Debug.LogError(ReportPrefix + " FAIL\n" + report);

            EditorApplication.Exit(ok ? 0 : 1);
        }

        public static bool Run(out string report)
        {
            var sb = new StringBuilder();
            var failures = new List<string>();
            GameObject root = null;
            Texture2D mask = null;

            try
            {
                if (Shader.Find("Hidden/SpsSocketTug/Standalone Tessellated") == null)
                {
                    failures.Add("内置细分着色器未导入，路径 A 无法测试");
                    report = Finish(sb, failures);
                    return false;
                }

                root = new GameObject(AvatarName);
                root.AddComponent<VRCAvatarDescriptor>();

                var bodyGo = new GameObject("Body");
                bodyGo.transform.SetParent(root.transform, false);
                var smr = bodyGo.AddComponent<SkinnedMeshRenderer>();
                smr.sharedMesh = BuildGridMesh(16, 0.05f);
                smr.sharedMaterials = new[] { new Material(Shader.Find("Standard")) { name = "BodyMat" } };
                smr.localBounds = new Bounds(Vector3.zero, new Vector3(0.2f, 0.2f, 0.2f));

                var socketGo = new GameObject("SPS Socket");
                socketGo.transform.SetParent(root.transform, false);
                FuryComponents.CreateSocket(socketGo);

                mask = CreateRadialMask(96, 0.35f);

                var tugGo = new GameObject("SPS Socket Tug");
                tugGo.transform.SetParent(root.transform, false);
                var tug = tugGo.AddComponent<Vrc.SpsSocketTug.SpsSocketTugComponent>();
                tug.targetSpsSocket = socketGo;
                tug.targetMesh = smr;
                tug.stretchMask = mask;
                tug.backendMode = Vrc.SpsSocketTug.SpsTugBackendMode.GpuShaderTessellation;
                tug.geometry.autoDetectAxisPolarity = false;
                tug.geometry.maxPullDistance = 0.02f;

                AvatarProcessor.ProcessAvatar(root);

                if (smr.sharedMaterials.Length < 2)
                {
                    failures.Add("没有生成派生的细分材质");
                }
                else
                {
                    var derived = smr.sharedMaterials[1];
                    var tex = derived != null && derived.HasProperty("_StretchMaskTex")
                        ? derived.GetTexture("_StretchMaskTex") as Texture2D
                        : null;

                    if (tex == null)
                    {
                        failures.Add("派生材质的 _StretchMaskTex 为空（届时完全不形变）");
                    }
                    else
                    {
                        var path = AssetDatabase.GetAssetPath(tex);
                        var persistent = !string.IsNullOrEmpty(path) && AssetDatabase.Contains(tex);
                        sb.AppendLine($"maskTex='{tex.name}' path='{path}' persistent={persistent}");
                        sb.AppendLine($"format={tex.format} mipmaps={tex.mipmapCount}");

                        if (!persistent) failures.Add("遮罩贴图没有持久化为资产（NDMF 序列化后可能变成空贴图）");
                        if (tex.format != TextureFormat.RGBA32) failures.Add("遮罩贴图格式不是 RGBA32（可能有压缩伪影）");
                        if (tex.mipmapCount > 1) failures.Add("遮罩贴图带了 Mipmap（采样 mip0 才稳定）");
                    }
                }

                var leftovers = root.GetComponentsInChildren<Vrc.SpsSocketTug.SpsSocketTugComponent>(true);
                if (leftovers.Length != 0) failures.Add("IEditorOnly 组件残留：" + leftovers.Length);
            }
            catch (Exception e)
            {
                failures.Add("异常：" + e.GetType().Name + ": " + e.Message + "\n" + e.StackTrace);
            }
            finally
            {
                if (root != null) UnityEngine.Object.DestroyImmediate(root);
                if (mask != null) UnityEngine.Object.DestroyImmediate(mask);
            }

            report = Finish(sb, failures);
            return failures.Count == 0;
        }

        private static string Finish(StringBuilder sb, List<string> failures)
        {
            sb.AppendLine(failures.Count == 0 ? "RESULT: PASS" : "RESULT: FAIL (" + failures.Count + ")");
            foreach (var f in failures) sb.AppendLine("  - " + f);
            return sb.ToString();
        }

        private static Mesh BuildGridMesh(int n, float half)
        {
            var vertices = new Vector3[(n + 1) * (n + 1)];
            var normals = new Vector3[vertices.Length];
            var tangents = new Vector4[vertices.Length];
            var uvs = new Vector2[vertices.Length];

            for (var y = 0; y <= n; y++)
            {
                for (var x = 0; x <= n; x++)
                {
                    var i = y * (n + 1) + x;
                    var u = (float)x / n;
                    var v = (float)y / n;
                    vertices[i] = new Vector3(Mathf.Lerp(-half, half, u), Mathf.Lerp(-half, half, v), 0f);
                    normals[i] = Vector3.forward;
                    tangents[i] = new Vector4(1f, 0f, 0f, -1f);
                    uvs[i] = new Vector2(u, v);
                }
            }

            var triangles = new List<int>();
            for (var y = 0; y < n; y++)
            {
                for (var x = 0; x < n; x++)
                {
                    var i0 = y * (n + 1) + x;
                    var i1 = i0 + 1;
                    var i2 = i0 + (n + 1);
                    var i3 = i2 + 1;
                    triangles.Add(i0); triangles.Add(i2); triangles.Add(i1);
                    triangles.Add(i1); triangles.Add(i2); triangles.Add(i3);
                }
            }

            var mesh = new Mesh { name = "MaskDurabilityBody" };
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetTangents(tangents);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(triangles, 0);
            return mesh;
        }

        private static Texture2D CreateRadialMask(int size, float innerRadius)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false, true) { name = "DurabilityMask" };
            var pixels = new Color[size * size];
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var u = (x + 0.5f) / size - 0.5f;
                    var v = (y + 0.5f) / size - 0.5f;
                    var r = Mathf.Sqrt(u * u + v * v) * 2f;
                    var t = Mathf.Clamp01((r - innerRadius) / 0.25f);
                    var smooth = t * t * (3f - 2f * t);
                    var w = 1f - smooth;
                    pixels[y * size + x] = new Color(w, w, w, 1f);
                }
            }

            tex.SetPixels(pixels);
            tex.Apply(false, false);
            return tex;
        }
    }
}
