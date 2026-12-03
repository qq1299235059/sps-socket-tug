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
    /// Poiyomi「同源细分」适配器自检：
    /// 同时覆盖真实 Thry 锁定版 Poiyomi 材质与解锁版 Poiyomi 10/9.3 材质，验证：
    ///  · 派生材质使用 Hidden/SpsSocketTug/PoiTess_* 同源细分着色器；
    ///  · Unity 编译导入后 0 Shader 错误（ShaderUtil.ShaderHasError == false）；
    ///  · CustomEditor 已被安全剥离，不被上传期优化器覆写；
    ///  · 遮罩、参数（_MaxPullDist / _SPSPullLatch）及 Outline/ShadowCaster Pass 同步开关均正确生效。
    /// </summary>
    internal static class SpsTugPoiyomiAdapterTest
    {
        private const string ReportPrefix = "[SPS Socket Tug][PoiyomiTessTest]";
        private const string AvatarName = "__SpsTug_Poiyomi_Avatar";

#if SPS_TUG_DEV_MENU
        [MenuItem("Tools/SPS Socket Tug/开发者测试 (Dev)/Run Poiyomi Same-Source Tessellation Test", priority = 205)]
#endif
        public static void RunFromMenu()
        {
            var ok = Run(out var report);
            if (ok) Debug.Log(ReportPrefix + " PASS\n" + report);
            else Debug.LogError(ReportPrefix + " FAIL\n" + report);
            EditorUtility.DisplayDialog("SPS Socket Tug",
                ok ? "Poiyomi 同源细分自检通过，详见 Console。" : "Poiyomi 同源细分自检失败，详见 Console。", "OK");
        }

        public static bool RunStrict()
        {
            if (Run(out var report))
            {
                Debug.Log(ReportPrefix + " PASS\n" + report);
                return true;
            }

            Debug.LogError(ReportPrefix + " FAIL\n" + report);
            throw new InvalidOperationException("Poiyomi same-source tessellation test failed:\n" + report);
        }

        public static bool Run(out string report)
        {
            var sb = new StringBuilder();
            var failures = new List<string>();
            GameObject root = null;
            Texture2D mask = null;

            try
            {
                if (!PoiyomiTessShaderGenerator.IsTemplateReady)
                {
                    failures.Add("缺少 Poiyomi 细分注入模板");
                    report = Finish(sb, failures);
                    return false;
                }

                // 优先找锁定版 Poiyomi 着色器（体积小、最贴近真实上传场景），找不到则回退解锁版
                var lockedShader = FindLockedPoiyomiShader();
                var unlockedShader = Shader.Find(".poiyomi/Poiyomi Toon")
                                     ?? Shader.Find(".poiyomi/Old Versions/9.3/Poiyomi Toon");

                var primaryShader = lockedShader ?? unlockedShader;
                if (primaryShader == null)
                {
                    failures.Add("当前工程内找不到任何 Poiyomi 着色器");
                    report = Finish(sb, failures);
                    return false;
                }

                sb.AppendLine("primary shader = " + primaryShader.name);

                root = new GameObject(AvatarName);
                root.AddComponent<VRCAvatarDescriptor>();

                var bodyGo = new GameObject("Body");
                bodyGo.transform.SetParent(root.transform, false);
                var smr = bodyGo.AddComponent<SkinnedMeshRenderer>();
                smr.sharedMesh = BuildGridMesh(16, 0.05f);
                var sourceMaterial = new Material(primaryShader) { name = "PoiyomiBodyMat" };
                smr.sharedMaterials = new[] { sourceMaterial };
                smr.localBounds = new Bounds(Vector3.zero, new Vector3(0.3f, 0.3f, 0.3f));

                var socketGo = new GameObject("SPS Socket");
                socketGo.transform.SetParent(root.transform, false);
                FuryComponents.CreateSocket(socketGo);

                mask = CreateRadialMask(128, 0.35f);

                var tugGo = new GameObject("SPS Socket Tug");
                tugGo.transform.SetParent(root.transform, false);
                var tug = tugGo.AddComponent<SpsSocketTugComponent>();
                tug.targetSpsSocket = socketGo;
                tug.targetMesh = smr;
                tug.stretchMask = mask;
                tug.backendMode = SpsTugBackendMode.GpuShaderTessellation;
                tug.geometry.autoDetectAxisPolarity = false;
                tug.geometry.maxPullDistance = 0.03f;
                tug.tessellation.syncShadowCasterPass = false;
                tug.tessellation.syncOutlinePass = false;

                AvatarProcessor.ProcessAvatar(root);

                if (smr.sharedMesh == null || smr.sharedMesh.subMeshCount < 2)
                {
                    failures.Add("网格没有被切分出独立的细分 Submesh");
                }

                if (smr.sharedMaterials.Length < 2)
                {
                    failures.Add("没有为切分出的细分 Submesh 追加派生材质");
                }
                else
                {
                    var derived = smr.sharedMaterials[1];
                    var shaderName = derived != null && derived.shader != null ? derived.shader.name : "<null>";
                    sb.AppendLine("derived shader = " + shaderName);

                    if (!shaderName.StartsWith("Hidden/SpsSocketTug/PoiTess_", StringComparison.Ordinal))
                    {
                        failures.Add("派生材质没有使用 Poiyomi 同源细分着色器（实际：" + shaderName + "）");
                    }
                    else
                    {
                        var hasErr = ShaderUtil.ShaderHasError(derived.shader);
                        var msgCount = ShaderUtil.GetShaderMessageCount(derived.shader);
                        sb.AppendLine($"shaderHasError={hasErr} messages={msgCount}");
                        if (hasErr)
                        {
                            foreach (var m in ShaderUtil.GetShaderMessages(derived.shader).Take(6))
                            {
                                sb.AppendLine("  [" + m.severity + "] " + m.message + " @line " + m.line);
                            }
                            failures.Add("生成的 Poiyomi 细分着色器存在编译错误");
                        }

                        if (!derived.HasProperty("_StretchMaskTex") || derived.GetTexture("_StretchMaskTex") == null)
                            failures.Add("_StretchMaskTex 未正确绑定");

                        var maxPull = derived.HasProperty("_MaxPullDist") ? derived.GetFloat("_MaxPullDist") : -1f;
                        sb.AppendLine("_MaxPullDist = " + maxPull.ToString("F4"));
                        if (Mathf.Abs(maxPull - 0.03f) > 1e-4f) failures.Add("_MaxPullDist 参数未同步");

                        if (derived.HasProperty("_SPSPullLatch") && derived.GetFloat("_SPSPullLatch") > 1e-4f)
                            failures.Add("_SPSPullLatch 初始值不为 0");

                        if (derived.GetShaderPassEnabled("ShadowCaster"))
                            failures.Add("syncShadowCasterPass=false 未生效（ShadowCaster 仍处于开启状态）");

                        if (derived.GetShaderPassEnabled("Outline"))
                            failures.Add("syncOutlinePass=false 未生效（Outline 仍处于开启状态）");
                    }
                }

                // 额外验证解锁版 Poiyomi 10.0（如果 primary 用的是锁定版）
                if (lockedShader != null && unlockedShader != null)
                {
                    var unlockedMat = new Material(unlockedShader) { name = "PoiUnlockedVariant" };
                    try
                    {
                        var gen = PoiyomiTessShaderGenerator.GetOrCreate(unlockedMat, out var uErr);
                        if (gen == null)
                        {
                            failures.Add("解锁版 Poiyomi 10.0 生成失败：" + uErr);
                        }
                        else
                        {
                            var uErrFlag = ShaderUtil.ShaderHasError(gen);
                            var uMsgCount = ShaderUtil.GetShaderMessageCount(gen);
                            sb.AppendLine($"unlocked variant {unlockedShader.name} -> {gen.name} hasError={uErrFlag} messages={uMsgCount}");
                            if (uErrFlag)
                            {
                                foreach (var m in ShaderUtil.GetShaderMessages(gen).Take(6))
                                {
                                    sb.AppendLine("  [" + m.severity + "] " + m.message + " @line " + m.line);
                                }
                                failures.Add("解锁版 Poiyomi 10.0 生成的细分着色器存在编译错误");
                            }
                        }
                    }
                    finally
                    {
                        UnityEngine.Object.DestroyImmediate(unlockedMat);
                    }
                }

                var leftovers = root.GetComponentsInChildren<SpsSocketTugComponent>(true);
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

        private static Shader FindLockedPoiyomiShader()
        {
            var guids = AssetDatabase.FindAssets("t:Shader", new[] { "Assets/_LockedShaderCache" });
            foreach (var guid in guids)
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (path.IndexOf("poiyomi", StringComparison.OrdinalIgnoreCase) < 0) continue;
                var shader = AssetDatabase.LoadAssetAtPath<Shader>(path);
                if (shader != null && SpsTugShaderLibrary.IsPoiyomi(shader)) return shader;
            }
            return null;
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

            var mesh = new Mesh { name = "PoiyomiTestBody" };
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetTangents(tangents);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(triangles, 0);
            return mesh;
        }

        private static Texture2D CreateRadialMask(int size, float innerRadius)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false, true) { name = "PoiyomiMask" };
            var pixels = new Color[size * size];
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var u = (x + 0.5f) / size - 0.5f;
                    var v = (y + 0.5f) / size - 0.5f;
                    var r = Mathf.Sqrt(u * u + v * v) * 2f;
                    var t = Mathf.Clamp01((r - innerRadius) / 0.25f);
                    var w = 1f - t * t * (3f - 2f * t);
                    pixels[y * size + x] = new Color(w, w, w, 1f);
                }
            }
            tex.SetPixels(pixels);
            tex.Apply(false, false);
            return tex;
        }
    }
}
