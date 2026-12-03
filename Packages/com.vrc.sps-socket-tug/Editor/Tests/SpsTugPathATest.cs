using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using nadena.dev.ndmf;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using com.vrcfury.api;
using Vrc.SpsSocketTug.Editor.Backends.PathA;
using Vrc.SpsSocketTug.Editor.Core;

namespace Vrc.SpsSocketTug.Editor.Tests
{
    /// <summary>
    /// 路径 A（GPU 硬件曲面细分）集成自检：
    /// 走真实 NDMF 构建，断言原地子网格切分、派生材质绑定到内置细分着色器、
    /// 材质属性动画与 Dynamic 透传层都正确生成。
    /// </summary>
    internal static class SpsTugPathATest
    {
        private const string AvatarName = "__SpsTug_PathA_Avatar";
        private const string ReportPrefix = "[SPS Socket Tug][PathATest]";

#if SPS_TUG_DEV_MENU
        [MenuItem("Tools/SPS Socket Tug/开发者测试 (Dev)/Run Path A Tessellation Test", priority = 204)]
#endif
        public static void RunFromMenu()
        {
            var ok = Run(out var report);
            if (ok) Debug.Log(ReportPrefix + " PASS\n" + report);
            else Debug.LogError(ReportPrefix + " FAIL\n" + report);
            EditorUtility.DisplayDialog("SPS Socket Tug", ok ? "路径 A 自检通过，详见 Console。" : "路径 A 自检失败，详见 Console。", "OK");
        }

        public static bool RunStrict()
        {
            if (Run(out var report))
            {
                Debug.Log(ReportPrefix + " PASS\n" + report);
                return true;
            }

            Debug.LogError(ReportPrefix + " FAIL\n" + report);
            throw new InvalidOperationException("Path A test failed:\n" + report);
        }

        public static bool Run(out string report)
        {
            var sb = new StringBuilder();
            var failures = new List<string>();
            GameObject root = null;
            Texture2D mask = null;

            try
            {
                if (SpsTugShaderLibrary.FindStandaloneShader() == null)
                {
                    failures.Add("内置细分着色器未导入：Hidden/SpsSocketTug/Standalone Tessellated");
                    report = sb.ToString();
                    return false;
                }

                root = new GameObject(AvatarName);
                root.AddComponent<VRCAvatarDescriptor>();

                var bodyGo = new GameObject("Body");
                bodyGo.transform.SetParent(root.transform, false);
                var smr = bodyGo.AddComponent<SkinnedMeshRenderer>();
                var original = BuildGridMesh(20, 0.05f);
                smr.sharedMesh = original;
                var standard = Shader.Find("Standard");
                var mat = new Material(standard) { name = "BodyMat" };
                if (mat.HasProperty("_Color")) mat.SetColor("_Color", new Color(0.8f, 0.6f, 0.55f, 1f));
                smr.sharedMaterials = new[] { mat };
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
                tug.tessellation.maxTessellationFactor = 8f;
                // 关掉阴影 Pass 同步，用于验证「Pass 开关真的被消费」
                tug.tessellation.syncShadowCasterPass = false;
                tug.tessellation.syncOutlinePass = true;

                AvatarProcessor.ProcessAvatar(root);

                var mesh = smr.sharedMesh;
                sb.AppendLine($"subMeshes={mesh.subMeshCount} materials={smr.sharedMaterials.Length} verts={mesh.vertexCount}");
                if (mesh.subMeshCount < 2) failures.Add("没有切分出独立的细分 Submesh");
                if (smr.sharedMaterials.Length < 2) failures.Add("没有追加派生材质");

                if (smr.sharedMaterials.Length >= 2)
                {
                    var derived = smr.sharedMaterials[1];
                    if (derived == null)
                    {
                        failures.Add("派生材质为空");
                    }
                    else
                    {
                        sb.AppendLine($"derivedShader={derived.shader.name}");
                        if (derived.shader.name != SpsTugShaderLibrary.StandaloneShaderName)
                            failures.Add("派生材质没有切换到内置细分着色器");

                        if (!derived.HasProperty("_StretchMaskTex")) failures.Add("派生材质缺少 _StretchMaskTex");
                        else if (derived.GetTexture("_StretchMaskTex") == null) failures.Add("_StretchMaskTex 未赋值");

                        var maxPull = derived.HasProperty("_MaxPullDist") ? derived.GetFloat("_MaxPullDist") : -1f;
                        sb.AppendLine($"_MaxPullDist={maxPull:F4}");
                        if (Mathf.Abs(maxPull - 0.02f) > 1e-4f) failures.Add("_MaxPullDist 未同步组件参数");

                        if (derived.HasProperty("_SPSPullLatch") && derived.GetFloat("_SPSPullLatch") > 1e-4f)
                            failures.Add("_SPSPullLatch 初始值不为 0（会导致未插先吸）");

                        // syncShadowCasterPass = false 时，派生材质的 ShadowCaster Pass 必须被关掉
                        var shadowPassEnabled = derived.GetShaderPassEnabled("ShadowCaster");
                        sb.AppendLine("shadowCasterPassEnabled=" + shadowPassEnabled);
                        if (shadowPassEnabled) failures.Add("syncShadowCasterPass=false 没有关闭 ShadowCaster Pass");

                        var mainTex = derived.HasProperty("_MainTex") ? derived.GetTexture("_MainTex") : null;
                        var baseMap = derived.HasProperty("_BaseMap") ? derived.GetTexture("_BaseMap") : null;
                        sb.AppendLine($"albedoCopied={(mainTex != null || baseMap != null)}");
                    }
                }

                var splitCount = mesh.subMeshCount >= 2 ? mesh.GetTriangles(1).Length / 3 : 0;
                var restCount = mesh.GetTriangles(0).Length / 3;
                sb.AppendLine($"splitTris={splitCount} restTris={restCount}");
                if (splitCount == 0) failures.Add("细分 Submesh 为空");
                if (restCount == 0) failures.Add("原始 Submesh 被清空（会把整块皮肤都换成细分材质）");

                var controller = Resources.FindObjectsOfTypeAll<AnimatorController>()
                    .Where(c => c != null && c.name.StartsWith("SPS_Tug_") && c.name.Contains("PathA_Avatar"))
                    .OrderByDescending(c => c.GetInstanceID())
                    .FirstOrDefault();
                if (controller == null)
                {
                    failures.Add("未找到生成的 AnimatorController");
                }
                else
                {
                    sb.AppendLine($"controller='{controller.name}' layers={controller.layers.Length}");
                    if (controller.layers.Length != 2) failures.Add("路径 A 控制器应有 Pull + Dynamic 两层");
                    var pull = controller.layers.FirstOrDefault(l => l.name == "Tug/Pull");
                    var idle = pull?.stateMachine?.states.Select(s => s.state).FirstOrDefault(s => s.name == "Idle");
                    var idleClip = idle?.motion as AnimationClip;
                    if (idleClip == null) failures.Add("Idle 状态没有动画片段");
                    else
                    {
                        var props = AnimationUtility.GetCurveBindings(idleClip).Select(b => b.propertyName).ToArray();
                        sb.AppendLine("idleProps=" + string.Join(",", props));
                        if (!props.Any(p => p.Contains(SpsTugConstants.PropPullLatch)))
                            failures.Add("Idle 片段没有写入 _SPSPullLatch（无法保证未插先吸防护）");
                        if (!props.Any(p => p.Contains(SpsTugConstants.PropDepth)))
                            failures.Add("Idle 片段没有写入 _SPSDepth");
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

            sb.AppendLine(failures.Count == 0 ? "RESULT: PASS" : "RESULT: FAIL (" + failures.Count + ")");
            foreach (var f in failures) sb.AppendLine("  - " + f);
            report = sb.ToString();
            return failures.Count == 0;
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

            var mesh = new Mesh { name = "PathABody" };
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetTangents(tangents);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(triangles, 0);
            return mesh;
        }

        /// <summary>GLSL 语义的 smoothstep(edge0, edge1, x)（注意 Unity 的 Mathf.SmoothStep 是插值语义，不能混用）。</summary>
        private static float SmoothStepRange(float edge0, float edge1, float x)
        {
            var t = Mathf.Clamp01((x - edge0) / Mathf.Max(1e-6f, edge1 - edge0));
            return t * t * (3f - 2f * t);
        }

        private static Texture2D CreateRadialMask(int size, float innerRadius)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false, true) { name = "PathAMask" };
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
