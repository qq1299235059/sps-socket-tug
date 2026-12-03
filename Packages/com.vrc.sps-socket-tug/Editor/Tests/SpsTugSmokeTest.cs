using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using nadena.dev.ndmf;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.Animations;
using VRC.SDK3.Avatars.Components;
using com.vrcfury.api;
using Vrc.SpsSocketTug.Editor.Core;

namespace Vrc.SpsSocketTug.Editor.Tests
{
    /// <summary>
    /// 端到端集成自检：
    ///  · 在内存中搭一个最小 Avatar（网格 + 材质 + VRCFury SPS Socket + 本工具组件）；
    ///  · 真实调用 NDMF 的 AvatarProcessor.ProcessAvatar 走完整构建管线；
    ///  · 断言组件被销毁、形态键与动画曲线正确生成、VRCFury 桥接参数注入存在。
    ///
    /// 该自检不依赖用户的 Avatar / 场景，不会修改任何源资产，可在 Menu、MCP 或 batchmode 中直接调用。
    /// </summary>
    internal static class SpsTugSmokeTest
    {
        private const string AvatarName = "__SpsTug_SmokeTest_Avatar";
        private const string TempFolder = "Assets/SpsSocketTug_SmokeTest";
        private const string ReportPrefix = "[SPS Socket Tug][SmokeTest]";

#if SPS_TUG_DEV_MENU
        [MenuItem("Tools/SPS Socket Tug/开发者测试 (Dev)/Run Integration Smoke Test", priority = 200)]
#endif
        public static void RunFromMenu()
        {
            string report;
            bool ok;
            try
            {
                ok = Run(out report);
            }
            catch (Exception e)
            {
                report = "SMOKE TEST EXCEPTION\n" + e;
                ok = false;
            }

            if (ok)
            {
                Debug.Log(ReportPrefix + " PASS\n" + report);
                EditorUtility.DisplayDialog("SPS Socket Tug", "集成自检通过。详见 Console。", "OK");
            }
            else
            {
                Debug.LogError(ReportPrefix + " FAIL\n" + report);
                EditorUtility.DisplayDialog("SPS Socket Tug", "集成自检失败，详见 Console。", "OK");
            }
        }

        /// <summary>batchmode / MCP 入口：失败时抛出异常以让进程返回非零退出码。</summary>
        public static bool RunStrict()
        {
            if (Run(out var report))
            {
                Debug.Log(ReportPrefix + " PASS\n" + report);
                return true;
            }

            Debug.LogError(ReportPrefix + " FAIL\n" + report);
            throw new InvalidOperationException("SPS Socket Tug integration smoke test failed:\n" + report);
        }

        public static bool Run(out string report)
        {
            var sb = new StringBuilder();
            var failures = new List<string>();
            GameObject avatarRoot = null;
            string maskPath = null;

            try
            {
                CleanupTemps();

                var mask = CreateRadialMask(64, out maskPath);

                avatarRoot = BuildSyntheticAvatar(mask, out var bodySmr, out var socketGo, out var tug, out var originalMesh);

                sb.AppendLine("mesh=" + originalMesh.vertexCount + " verts, " + originalMesh.subMeshCount + " submesh");
                sb.AppendLine("socket=" + socketGo.name + " at " + socketGo.transform.position);

                // ---- 运行 NDMF 全流程 ----
                AvatarProcessor.ProcessAvatar(avatarRoot);

                // ---- 断言 ----
                if (avatarRoot == null) { failures.Add("Avatar 根节点在处理后消失"); }

                var leftovers = avatarRoot != null
                    ? avatarRoot.GetComponentsInChildren<Vrc.SpsSocketTug.SpsSocketTugComponent>(true)
                    : new Vrc.SpsSocketTug.SpsSocketTugComponent[0];
                if (leftovers.Length != 0)
                {
                    failures.Add($"IEditorOnly 组件残留 {leftovers.Length} 个（必须为 0）");
                }

                var mesh = bodySmr.sharedMesh;
                if (mesh == null)
                {
                    failures.Add("处理后 Body 网格为空");
                }
                else
                {
                    var shapeNames = new List<string>();
                    for (var i = 0; i < mesh.blendShapeCount; i++) shapeNames.Add(mesh.GetBlendShapeName(i));

                    var pullShape = shapeNames.FirstOrDefault(n => n.Contains(SpsTugConstants.BlendShapePull));
                    var pushShape = shapeNames.FirstOrDefault(n => n.Contains(SpsTugConstants.BlendShapePushIn));
                    if (pullShape == null) failures.Add("未生成拉出形态键 SPS_Tug_Auto_Pull_*");
                    if (pushShape == null) failures.Add("未生成回弹形态键 SPS_Tug_Auto_PushIn_*");

                    if (ReferenceEquals(mesh, originalMesh))
                    {
                        failures.Add("Body 网格没有被克隆替换（疑似直接修改了源网格）");
                    }

                    if (pullShape != null)
                    {
                        var shapeIndex = mesh.GetBlendShapeIndex(pullShape);
                        var frameCount = mesh.GetBlendShapeFrameCount(shapeIndex);
                        if (frameCount < 4) failures.Add($"{pullShape} 帧数 {frameCount} < 4（应为多阶形态键）");

                        // 采样最后一帧位移：中心应明显移动，边缘应完全为零
                        var lastFrame = frameCount - 1;
                        var deltaV = new Vector3[mesh.vertexCount];
                        var deltaN = new Vector3[mesh.vertexCount];
                        var deltaT = new Vector3[mesh.vertexCount];
                        mesh.GetBlendShapeFrameVertices(shapeIndex, lastFrame, deltaV, deltaN, deltaT);

                        var uvs = mesh.uv;
                        var maxCenter = 0f;
                        var maxRim = 0f;
                        for (var i = 0; i < deltaV.Length && i < uvs.Length; i++)
                        {
                            var d = deltaV[i].magnitude;
                            if (float.IsNaN(d) || float.IsInfinity(d)) { failures.Add("形态键位移出现 NaN/Inf"); break; }

                            var uv = uvs[i];
                            var radial = new Vector2(uv.x - 0.5f, uv.y - 0.5f).magnitude;
                            if (radial < 0.12f) maxCenter = Mathf.Max(maxCenter, d);
                            if (radial > 0.46f) maxRim = Mathf.Max(maxRim, d);
                        }

                        sb.AppendLine($"pull shape '{pullShape}' frames={frameCount} centerDelta={maxCenter:F5} rimDelta={maxRim:F5}");
                        if (maxCenter < 1e-4f) failures.Add("形态键中心区没有产生位移");
                        if (maxRim > 1e-5f) failures.Add($"形态键边缘区位移未收敛为 0（{maxRim:F6}），可能导致裂缝");
                    }
                }

                // VRCFury FullController 桥接
                var bridge = avatarRoot != null ? FindChildByPrefix(avatarRoot.transform, SpsTugConstants.BridgeNamePrefix) : null;
                if (bridge == null)
                {
                    failures.Add("未找到 VRCFury 桥接物体 " + SpsTugConstants.BridgeNamePrefix + "*");
                }
                else
                {
                    var vrcf = bridge.GetComponents<MonoBehaviour>()
                        .FirstOrDefault(c => c != null && c.GetType().FullName == "VF.Model.VRCFury");
                    if (vrcf == null)
                    {
                        failures.Add("桥接物体上没有 VRCFury 组件");
                    }
                    else
                    {
                        var contentField = vrcf.GetType().GetField("content",
                            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                        var content = contentField?.GetValue(vrcf);
                        if (content == null)
                        {
                            failures.Add("VRCFury FullController 内容为空");
                        }
                        else
                        {
                            var type = content.GetType();
                            var controllersField = type.GetField("controllers");
                            var injectField = type.GetField("injectParams");
                            var smoothedField = type.GetField("smoothedPrms");
                            var controllers = controllersField?.GetValue(content) as System.Collections.IList;
                            var injects = injectField?.GetValue(content) as System.Collections.IList;
                            var smoothed = smoothedField?.GetValue(content) as System.Collections.IList;
                            sb.AppendLine($"fullController: controllers={controllers?.Count ?? -1} injectParams={injects?.Count ?? -1} smoothedPrms={smoothed?.Count ?? -1}");
                            if (controllers == null || controllers.Count != 1) failures.Add("FullController 未挂上生成的 FX 控制器");
                            if (injects == null || injects.Count != 3) failures.Add("Inject Parameters 数量不是 3（Depth/Radius/Velocity）");
                            if (smoothed == null || smoothed.Count < 1)
                                failures.Add("velocitySmoothing 没有写进 FullController.smoothedPrms（速度平滑失效）");
                        }
                    }
                }

                // 控制器结构
                if (bodySmr != null)
                {
                    var controller = FindGeneratedController(bodySmr.transform);
                    if (controller == null)
                    {
                        // 控制器挂在桥接物体的 VRCFury 内容里，退回按名称在全场景资源里找
                        controller = Resources.FindObjectsOfTypeAll<AnimatorController>()
                            .FirstOrDefault(c => c != null && c.name.StartsWith("SPS_Tug_"));
                    }

                    if (controller == null)
                    {
                        failures.Add("未找到生成的 AnimatorController");
                    }
                    else
                    {
                        sb.AppendLine($"controller='{controller.name}' layers={controller.layers.Length} params={controller.parameters.Length}");
                        var pullLayer = controller.layers.FirstOrDefault(l => l.name == "Tug/Pull");
                        if (pullLayer == null || pullLayer.stateMachine == null)
                        {
                            failures.Add("控制器缺少 Tug/Pull 层");
                        }
                        else
                        {
                            var states = pullLayer.stateMachine.states.Select(s => s.state).ToArray();
                            var idle = states.FirstOrDefault(s => s.name == "Idle");
                            var latched = states.FirstOrDefault(s => s.name == "Latched");
                            var snap = states.FirstOrDefault(s => s.name == "SnapBounce");
                            if (idle == null) failures.Add("缺少 Idle 状态");
                            if (latched == null) failures.Add("缺少 Latched 状态");
                            if (snap == null) failures.Add("缺少 SnapBounce 状态");

                            var latchedTree = latched?.motion as BlendTree;
                            if (latchedTree == null || latchedTree.blendType != BlendTreeType.Simple1D)
                            {
                                failures.Add("Latched 状态不是 1D BlendTree");
                            }
                            else if (latchedTree.blendParameter != SpsTugConstants.ParamDepth)
                            {
                                failures.Add("Latched BlendTree 参数不是 " + SpsTugConstants.ParamDepth);
                            }
                            else
                            {
                                sb.AppendLine($"latchedTree children={latchedTree.children.Length} param={latchedTree.blendParameter}");
                            }

                            var idleClip = idle?.motion as AnimationClip;
                            if (idleClip != null)
                            {
                                var curves = AnimationUtility.GetCurveBindings(idleClip);
                                var hasBlendShape = curves.Any(c => c.propertyName.StartsWith("blendShape."));
                                if (!hasBlendShape) failures.Add("Idle 动画没有写入 blendShape 曲线");
                                sb.AppendLine($"idleClip curves={curves.Length}");
                            }

                            var transitions = pullLayer.stateMachine.entryTransitions.Length;
                            if (transitions != 0) failures.Add("状态机存在意外的 entry transition");
                        }
                    }
                }
            }
            finally
            {
                if (avatarRoot != null) UnityEngine.Object.DestroyImmediate(avatarRoot);
                CleanupTemps();
            }

            sb.AppendLine(failures.Count == 0 ? "RESULT: PASS" : "RESULT: FAIL (" + failures.Count + ")");
            foreach (var f in failures) sb.AppendLine("  - " + f);
            report = sb.ToString();
            return failures.Count == 0;
        }

        // ------------------------------------------------------------------
        // 构建最小 Avatar
        // ------------------------------------------------------------------
        private static GameObject BuildSyntheticAvatar(
            Texture2D mask,
            out SkinnedMeshRenderer bodySmr,
            out GameObject socketGo,
            out Vrc.SpsSocketTug.SpsSocketTugComponent tug,
            out Mesh originalMesh)
        {
            var root = new GameObject(AvatarName);
            root.AddComponent<VRCAvatarDescriptor>();

            // ---- Body 网格：20×20 的平面（朝 +Z），UV 铺满 [0,1] ----
            bodySmr = CreateBody(root.transform, out originalMesh);

            // ---- SPS Socket：位于 Body 正前方，+Z 指向外侧 ----
            socketGo = new GameObject("SPS Socket");
            socketGo.transform.SetParent(root.transform, false);
            socketGo.transform.localPosition = Vector3.zero;
            socketGo.transform.localRotation = Quaternion.identity;
            FuryComponents.CreateSocket(socketGo);

            // ---- 组件 ----
            var tugGo = new GameObject("SPS Socket Tug");
            tugGo.transform.SetParent(root.transform, false);
            tug = tugGo.AddComponent<Vrc.SpsSocketTug.SpsSocketTugComponent>();
            tug.targetSpsSocket = socketGo;
            tug.targetMesh = bodySmr;
            tug.stretchMask = mask;
            tug.maskChannelMode = Vrc.SpsSocketTug.SpsTugMaskChannelMode.SingleChannelAutoDerive;
            // 本自检断言的是「形态键烘焙」链路，因此显式指定路径 B；
            // Auto 路由与路径 A 由 SpsTugPathATest 单独覆盖。
            tug.backendMode = Vrc.SpsSocketTug.SpsTugBackendMode.BuildTimeSubdivBlendShape;
            tug.tessellation.buildTimeSubdivLevels = 0; // 形态键精度验证与细分解耦，细分另行单测
            tug.geometry.autoDetectAxisPolarity = false;
            tug.geometry.overrideSocketAxis = false;
            tug.geometry.maxPullDistance = 0.02f;

            return root;
        }

        private static SkinnedMeshRenderer CreateBody(Transform parent, out Mesh mesh)
        {
            const int n = 20;
            const float half = 0.05f;

            var go = new GameObject("Body");
            go.transform.SetParent(parent, false);

            var vertices = new Vector3[(n + 1) * (n + 1)];
            var normals = new Vector3[vertices.Length];
            var tangents = new Vector4[vertices.Length];
            var uvs = new Vector2[vertices.Length];
            var colors = new Color[vertices.Length];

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
                    colors[i] = Color.white;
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

            mesh = new Mesh { name = "SmokeBody" };
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetTangents(tangents);
            mesh.SetUVs(0, uvs);
            mesh.SetColors(colors);
            mesh.SetTriangles(triangles, 0);

            var smr = go.AddComponent<SkinnedMeshRenderer>();
            smr.sharedMesh = mesh;
            smr.rootBone = go.transform;
            smr.bones = new Transform[0];
            smr.sharedMaterials = new[] { CreateMaterial() };
            smr.localBounds = new Bounds(Vector3.zero, new Vector3(0.2f, 0.2f, 0.2f));
            return smr;
        }

        private static Material CreateMaterial()
        {
            var shader = Shader.Find("Standard") ?? Shader.Find("Unlit/Texture");
            var mat = new Material(shader) { name = "SmokeBodyMat" };
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", new Color(0.85f, 0.7f, 0.65f, 1f));
            return mat;
        }

        /// <summary>GLSL 语义的 smoothstep(edge0, edge1, x)（注意 Unity 的 Mathf.SmoothStep 是插值语义，不能混用）。</summary>
        private static float SmoothStepRange(float edge0, float edge1, float x)
        {
            var t = Mathf.Clamp01((x - edge0) / Mathf.Max(1e-6f, edge1 - edge0));
            return t * t * (3f - 2f * t);
        }
        private static Texture2D CreateRadialMask(int size, out string assetPath)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false, true) { name = "SmokeRadialMask" };
            var pixels = new Color[size * size];
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var u = (x + 0.5f) / size - 0.5f;
                    var v = (y + 0.5f) / size - 0.5f;
                    var r = Mathf.Sqrt(u * u + v * v) * 2f; // 0 中心 → 1 四角
                    var w = Mathf.Clamp01(1f - SmoothStepRange(0.35f, 0.95f, r));
                    pixels[y * size + x] = new Color(w, w, w, 1f);
                }
            }

            tex.SetPixels(pixels);
            tex.Apply(false, false);

            // 存成真实资产，模拟用户拖入 PNG 的情形
            if (!AssetDatabase.IsValidFolder(TempFolder)) AssetDatabase.CreateFolder("Assets", "SpsSocketTug_SmokeTest");
            var bytes = tex.EncodeToPNG();
            assetPath = TempFolder + "/SmokeRadialMask.png";
            System.IO.File.WriteAllBytes(assetPath, bytes);
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);

            var importer = (TextureImporter)AssetImporter.GetAtPath(assetPath);
            importer.sRGBTexture = false;
            importer.textureCompression = TextureImporterCompression.Uncompressed;
            importer.mipmapEnabled = false;
            importer.wrapMode = TextureWrapMode.Clamp;
            importer.SaveAndReimport();

            return AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
        }

        private static void CleanupTemps()
        {
            if (AssetDatabase.IsValidFolder(TempFolder))
            {
                AssetDatabase.DeleteAsset(TempFolder);
            }
        }

        private static Transform FindChildByPrefix(Transform root, string prefix)
        {
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
            {
                if (t != null && t.name.StartsWith(prefix, StringComparison.Ordinal)) return t;
            }

            return null;
        }

        private static AnimatorController FindGeneratedController(Transform unused)
        {
            return Resources.FindObjectsOfTypeAll<AnimatorController>()
                .FirstOrDefault(c => c != null && c.name.StartsWith("SPS_Tug_") && !AssetDatabase.Contains(c));
        }
    }
}
