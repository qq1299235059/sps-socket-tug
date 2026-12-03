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
using Vrc.SpsSocketTug.Editor.Backends.PathA;

namespace Vrc.SpsSocketTug.Editor.Tests
{
    /// <summary>
    /// lilToon「同源细分」适配器自检：
    /// 用真实 lilToon 材质走一遍路径 A 构建，断言生成的着色器
    ///  · 复用 lilToon 自己的细分 Pass（shader 名带 LilTess_ 前缀）；
    ///  · 在 Unity 里导入后没有任何 Shader 报错；
    ///  · 材质上的形变参数与遮罩贴图都已写入；
    ///  · 生成物落在内容寻址缓存目录，可重复复用。
    /// </summary>
    internal static class SpsTugLilToonAdapterTest
    {
        private const string ReportPrefix = "[SPS Socket Tug][LilToonTessTest]";
        private const string AvatarName = "__SpsTug_LilToon_Avatar";

        private static readonly string[] PreferredShaders =
        {
            "Hidden/lilToon",
            "Hidden/lilToonCutout",
            "Hidden/lilToonOutline",
            "Hidden/lilToonCutoutOutline",
            "Hidden/lilToonTransparent"
        };

#if SPS_TUG_DEV_MENU
        [MenuItem("Tools/SPS Socket Tug/开发者测试 (Dev)/Run lilToon Same-Source Tessellation Test", priority = 205)]
#endif
        public static void RunFromMenu()
        {
            var ok = Run(out var report);
            if (ok) Debug.Log(ReportPrefix + " PASS\n" + report);
            else Debug.LogError(ReportPrefix + " FAIL\n" + report);
            EditorUtility.DisplayDialog("SPS Socket Tug", ok ? "lilToon 同源细分自检通过，详见 Console。" : "lilToon 同源细分自检失败，详见 Console。", "OK");
        }

        public static bool RunStrict()
        {
            if (Run(out var report))
            {
                Debug.Log(ReportPrefix + " PASS\n" + report);
                return true;
            }

            Debug.LogError(ReportPrefix + " FAIL\n" + report);
            throw new InvalidOperationException("lilToon same-source tessellation test failed:\n" + report);
        }

        /// <summary>供 <c>Unity.exe -batchmode -executeMethod</c> 使用。</summary>
        public static void RunBatch()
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
                if (!LilToonTessShaderGenerator.IsAvailable)
                {
                    sb.AppendLine("lilToon tessellation variants = NOT AVAILABLE");
                    failures.Add("当前工程没有可用的 lilToon 细分变体，无法测试同源适配器");
                    report = Finish(sb, failures);
                    return false;
                }

                sb.AppendLine("lilToon version = " + LilToonTessShaderGenerator.LilToonVersion);

                var lilShader = PreferredShaders.Select(Shader.Find).FirstOrDefault(s => s != null);
                if (lilShader == null)
                {
                    failures.Add("在工程里找不到任何 lilToon 着色器（" + string.Join(", ", PreferredShaders) + "）");
                    report = Finish(sb, failures);
                    return false;
                }

                sb.AppendLine("source shader = " + lilShader.name);

                root = new GameObject(AvatarName);
                root.AddComponent<VRCAvatarDescriptor>();

                var bodyGo = new GameObject("Body");
                bodyGo.transform.SetParent(root.transform, false);
                var smr = bodyGo.AddComponent<SkinnedMeshRenderer>();
                smr.sharedMesh = BuildGridMesh(20, 0.05f);
                var sourceMaterial = new Material(lilShader) { name = "LilToonBodyMat" };
                smr.sharedMaterials = new[] { sourceMaterial };
                smr.localBounds = new Bounds(Vector3.zero, new Vector3(0.3f, 0.3f, 0.3f));

                var socketGo = new GameObject("SPS Socket");
                socketGo.transform.SetParent(root.transform, false);
                FuryComponents.CreateSocket(socketGo);

                mask = CreateRadialMask(128, 0.35f);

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
                    failures.Add("没有为切分出的细分 Submesh 追加材质");
                }
                else
                {
                    var derived = smr.sharedMaterials[1];
                    var shaderName = derived != null && derived.shader != null ? derived.shader.name : "<null>";
                    sb.AppendLine("derived shader = " + shaderName);

                    if (!shaderName.StartsWith("Hidden/SpsSocketTug/LilTess_"))
                    {
                        failures.Add("派生材质没有使用 lilToon 同源细分着色器（实际：" + shaderName + "）");
                    }
                    else
                    {
                        var messages = ShaderUtil.GetShaderMessageCount(derived.shader);
                        sb.AppendLine("shader messages = " + messages);
                        if (messages > 0)
                        {
                            var details = ShaderUtil.GetShaderMessages(derived.shader)
                                .Take(6)
                                .Select(m => "    [" + m.severity + "] " + m.message + " @line " + m.line);
                            sb.AppendLine(string.Join("\n", details));
                            failures.Add("生成的 lilToon 细分着色器有 " + messages + " 条编译/导入报错");
                        }

                        if (!derived.HasProperty("_StretchMaskTex")) failures.Add("派生材质缺少 _StretchMaskTex 属性");
                        else if (derived.GetTexture("_StretchMaskTex") == null) failures.Add("_StretchMaskTex 未赋值");

                        // wrapper 的 message count 不含 UsePass 指向的 pass 着色器，这里把缓存里的全部 shader 都查一遍
                        var cachedShaderPaths = AssetDatabase.FindAssets("t:Shader", new[] { LilToonTessShaderGenerator.CacheRoot })
                            .Select(AssetDatabase.GUIDToAssetPath)
                            .Where(p => p.EndsWith(".shader", StringComparison.OrdinalIgnoreCase))
                            .ToList();

                        sb.AppendLine("cached shaders = " + cachedShaderPaths.Count);
                        foreach (var cachedPath in cachedShaderPaths)
                        {
                            var cachedShader = AssetDatabase.LoadAssetAtPath<Shader>(cachedPath);
                            if (cachedShader == null) continue;
                            var messageCount = ShaderUtil.GetShaderMessageCount(cachedShader);
                            if (messageCount <= 0) continue;

                            sb.AppendLine("  shader errors in " + cachedShader.name + " : " + messageCount);
                            foreach (var m in ShaderUtil.GetShaderMessages(cachedShader).Take(4))
                            {
                                sb.AppendLine("    [" + m.severity + "] " + m.message + " @line " + m.line);
                            }

                            failures.Add("生成的着色器「" + cachedShader.name + "」有 " + messageCount + " 条编译报错");
                        }

                        var maxPull = derived.HasProperty("_MaxPullDist") ? derived.GetFloat("_MaxPullDist") : -1f;
                        sb.AppendLine("_MaxPullDist = " + maxPull.ToString("F4"));
                        if (Mathf.Abs(maxPull - 0.02f) > 1e-4f) failures.Add("_MaxPullDist 未同步组件参数");

                        if (derived.HasProperty("_SPSPullLatch") && derived.GetFloat("_SPSPullLatch") > 1e-4f)
                            failures.Add("_SPSPullLatch 初始值不为 0（会造成未插先吸）");
                    }
                }

                // 缓存目录结构检查
                var cacheRoot = Path.Combine(Directory.GetParent(Application.dataPath).FullName,
                    LilToonTessShaderGenerator.CacheRoot.Replace('/', Path.DirectorySeparatorChar));
                if (Directory.Exists(cacheRoot))
                {
                    var dirs = Directory.GetDirectories(cacheRoot);
                    sb.AppendLine("cache dirs = " + dirs.Length);
                    if (dirs.Length > 0)
                    {
                        var includes = Path.Combine(dirs[0], "Includes");
                        var includeCount = Directory.Exists(includes) ? Directory.GetFiles(includes, "*.hlsl").Length : 0;
                        sb.AppendLine("cached includes = " + includeCount);
                        if (includeCount < 20) failures.Add("缓存里的 lilToon include 数量异常（" + includeCount + "）");
                    }
                }
                else
                {
                    failures.Add("没有生成内容寻址缓存目录 " + LilToonTessShaderGenerator.CacheRoot);
                }

                var leftovers = root.GetComponentsInChildren<Vrc.SpsSocketTug.SpsSocketTugComponent>(true);
                if (leftovers.Length != 0) failures.Add("IEditorOnly 组件残留：" + leftovers.Length);

                // ---- 额外覆盖其它 lilToon 渲染模式：直接调用生成器（不跑 NDMF，快且不产生场景对象）----
                var extraVariants = new[]
                {
                    "Hidden/lilToonCutoutOutline",
                    "Hidden/lilToonTransparentOutline"
                };

                foreach (var variantName in extraVariants)
                {
                    var variantShader = Shader.Find(variantName);
                    if (variantShader == null)
                    {
                        sb.AppendLine("variant " + variantName + " = not found, skipped");
                        continue;
                    }

                    var variantMaterial = new Material(variantShader) { name = "LilVariant_" + variantName };
                    var generated = LilToonTessShaderGenerator.GetOrCreate(variantMaterial, out var variantError);
                    if (generated == null)
                    {
                        sb.AppendLine("variant " + variantName + " -> FAILED: " + variantError);
                        failures.Add("lilToon 变体「" + variantName + "」生成失败：" + variantError);
                    }
                    else
                    {
                        var msg = ShaderUtil.GetShaderMessageCount(generated);
                        sb.AppendLine("variant " + variantName + " -> " + generated.name + " messages=" + msg);
                        if (msg > 0) failures.Add("lilToon 变体「" + variantName + "」生成的着色器有 " + msg + " 条报错");
                    }

                    UnityEngine.Object.DestroyImmediate(variantMaterial);
                }

                if (smr.sharedMesh == null || smr.sharedMesh.subMeshCount < 2)
                    failures.Add("网格没有被切分出独立的细分 Submesh");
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

            var mesh = new Mesh { name = "LilToonBody" };
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetTangents(tangents);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(triangles, 0);
            return mesh;
        }

        /// <summary>GLSL 语义的 smoothstep(edge0, edge1, x)（Unity 的 Mathf.SmoothStep 是插值语义，不能混用）。</summary>
        private static float SmoothStepRange(float edge0, float edge1, float x)
        {
            var t = Mathf.Clamp01((x - edge0) / Mathf.Max(1e-6f, edge1 - edge0));
            return t * t * (3f - 2f * t);
        }

        private static Texture2D CreateRadialMask(int size, float innerRadius)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false, true) { name = "LilToonMask" };
            var pixels = new Color[size * size];
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var u = (x + 0.5f) / size - 0.5f;
                    var v = (y + 0.5f) / size - 0.5f;
                    var r = Mathf.Sqrt(u * u + v * v) * 2f;
                    var w = Mathf.Clamp01(1f - SmoothStepRange(innerRadius, innerRadius + 0.25f, r));
                    pixels[y * size + x] = new Color(w, w, w, 1f);
                }
            }

            tex.SetPixels(pixels);
            tex.Apply(false, false);
            return tex;
        }
    }
}
